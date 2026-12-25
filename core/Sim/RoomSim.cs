using System.Numerics;
using Bounty.Core.World;

namespace Bounty.Core.Sim;

public interface IRoomHost
{
    void PlayerDied(RoomSim room, PlayerEnt victim, Ent? killer);
    void BossDied(RoomSim room, BossEnt boss);
    void InventoryChanged(PlayerEnt p);
    void Notify(PlayerEnt p, string text);
    bool IsWorldOwner(RoomSim room, PlayerEnt p);
}

/// One room's live state. Rooms only tick while a player is inside.
public sealed partial class RoomSim
{
    public const float Dt = PlayerMove.Dt;
    const float T = TileGrid.Tile;

    public readonly RoomNode Node;
    public readonly TileGrid Grid;
    public readonly CellSim Cells;
    public readonly IReadOnlyList<Gate> Gates;
    public readonly Vector2 Hub;
    public readonly List<Ent> Ents = new();
    public readonly List<Fx> Fx = new();
    public readonly Rng Rng;
    readonly IRoomHost _host;
    readonly List<Ent> _spawned = new();
    readonly Dictionary<int, float> _heat = new();
    const int HealMin = 600, HealMax = 960;
    readonly List<(int Index, int Due)> _wounds = new();
    ushort _nextId = 1;
    int _tick;

    public RoomSim(RoomNode node, RoomLayout layout, IRoomHost host, ulong seed)
    {
        Node = node;
        Grid = layout.Grid;
        Gates = layout.Gates;
        Hub = layout.Hub;
        _host = host;
        Rng = new Rng(seed);
        Cells = new CellSim(Grid, Rng);
        foreach (Spawn s in layout.Spawns) SpawnFrom(s);
        Flush();
    }

    public float WidthPx => Grid.W * T;
    public float HeightPx => Grid.H * T;
    public IEnumerable<PlayerEnt> Players => Ents.OfType<PlayerEnt>();
    public PropEnt? Portal => Ents.OfType<PropEnt>().FirstOrDefault(e => e.Kind == EntKind.Portal);
    public BossEnt? Boss => Ents.OfType<BossEnt>().FirstOrDefault();

    public T_ Add<T_>(T_ e) where T_ : Ent
    {
        for (int i = 0; i < 65535; i++)
        {
            e.Id = _nextId++;
            if (e.Id != 0 && !Ents.Exists(o => o.Id == e.Id)) break;
        }
        _spawned.Add(e);
        return e;
    }

    public void Flush()
    {
        Ents.AddRange(_spawned);
        _spawned.Clear();
        Ents.RemoveAll(e => e.Dead);
    }

    public void Enter(PlayerEnt p)
    {
        p.Dead = false;
        Add(p);
        Flush();
    }

    public void Leave(PlayerEnt p)
    {
        Ents.Remove(p);
        _spawned.Remove(p);
        foreach (Ent e in Ents)
        {
            if (e is CreatureEnt c && c.Target == p) c.Target = null;
            if (e is ShotEnt s && s.Target == p) s.Target = null;
        }
    }

    void SpawnFrom(Spawn s)
    {
        Vector2 At(Vector2 half) => s.Pos - new Vector2(0, half.Y);
        switch (s.Kind)
        {
            case SpawnKind.Creature: SpawnCreature((Species)s.Sub, s.Pos, s.Elite); break;
            case SpawnKind.Flora:
                var fh = new Vector2(5, 6);
                Add(new Ent { Kind = EntKind.Flora, Sub = s.Sub, Half = fh, Pos = At(fh), Hp = 12, MaxHp = 12 });
                break;
            case SpawnKind.Crate:
                var ch = new Vector2(6, 6);
                Add(new Ent { Kind = EntKind.Crate, Half = ch, Pos = At(ch), Hp = 18, MaxHp = 18 });
                break;
            case SpawnKind.Lamp: Add(new Ent { Kind = EntKind.Lamp, Pos = s.Pos - new Vector2(0, 4) }); break;
            case SpawnKind.Terminal:
                var th = new Vector2(6, 9);
                Add(new Ent { Kind = EntKind.Terminal, Half = th, Pos = At(th) });
                break;
            case SpawnKind.Portal:
                Vector2 ph = PortalHalf;
                Add(new PropEnt { Kind = EntKind.Portal, Half = ph, Pos = At(ph) });
                break;
            case SpawnKind.Generator:
                var gh = new Vector2(18, 17);
                Add(new PropEnt { Kind = EntKind.Generator, Half = gh, Pos = At(gh) });
                break;
            case SpawnKind.Weapon: Drop(PickupKind.Weapon, s.Sub, 1, s.Pos - new Vector2(0, 7), true); break;
            case SpawnKind.Ability: Drop(PickupKind.Ability, s.Sub, 1, s.Pos - new Vector2(0, 12), true); break;
            case SpawnKind.Module: Drop(PickupKind.Module, s.Sub, 1, s.Pos - new Vector2(0, 7), true); break;
            case SpawnKind.Medkit: Drop(PickupKind.Medkit, 0, 1, s.Pos - new Vector2(0, 7), true); break;
            case SpawnKind.Boss: SpawnBoss(s.Pos); break;
        }
    }

    public CreatureEnt SpawnCreature(Species sp, Vector2 feet, bool elite = false)
    {
        SpeciesInfo i = SpeciesInfo.Of(sp);
        float scale = 1 + 0.3f * Math.Min(Node.Ring, 3);
        float hp = i.Hp * scale * (elite ? 2.6f : 1);
        var c = new CreatureEnt
        {
            Kind = EntKind.Creature, Sub = (byte)sp, Half = new Vector2(i.HalfW, i.HalfH), Hp = hp, MaxHp = hp, Elite = elite,
            Left = Rng.Chance(0.5f), T = Rng.Range(0f, 2f), Hidden = sp is Species.Burrower or Species.Stalker,
        };
        c.Pos = feet - new Vector2(Rng.Range(-6f, 6f), i.HalfH);
        if (Body.Overlaps(Grid, c.Pos, c.Half)) c.Pos.X = feet.X;
        c.Home = c.Pos;
        return Add(c);
    }

    public PickupEnt Drop(PickupKind k, int item, int count, Vector2 at, bool floating = false, int level = 1)
    {
        var p = new PickupEnt
        {
            Kind = EntKind.Pickup, Sub = (byte)k, Item = (byte)item, Count = count, Level = level, Pos = at, Half = new Vector2(5, 5),
            Floating = floating, Vel = floating ? Vector2.Zero : new Vector2(Rng.Range(-70f, 70f), Rng.Range(-170f, -80f)),
        };
        return Add(p);
    }

    public void Emit(FxKind k, Vector2 a, Vector2 b = default, int p = 0)
    {
        if (Fx.Count < 90) Fx.Add(new Fx(k, a, b, (byte)Math.Clamp(p, 0, 255)));
    }

    public void Tick()
    {
        _tick++;
        if (_tick % 3 == 0) TickCells();
        TickTissue();
        TickWalls();
        foreach (Ent e in Ents)
        {
            if (e.Dead) continue;
            e.Age += Dt;
            Environment(e);
            if (e.Dead) continue;
            switch (e)
            {
                case CreatureEnt c: Think(c); break;
                case ShotEnt s: Fly(s); break;
                case PickupEnt p: TickPickup(p); break;
                case BossEnt b: TickBoss(b); break;
            }
        }
        if (_heat.Count > 0 && _tick % 30 == 0) _heat.Clear();
        Flush();
    }

    /// Living walls close their wounds, and phages converge on whoever is nearest to a fresh one.
    void TickTissue()
    {
        foreach (var (i, was) in Grid.Broken)
        {
            if (was != Mat.Flesh) continue;
            _wounds.Add((i, _tick + Rng.Range(HealMin, HealMax)));
            var at = new Vector2((i % Grid.W + 0.5f) * T, (i / Grid.W + 0.5f) * T);
            Emit(FxKind.Blood, at, new Vector2(0, -1));
            if (Players.Where(p => !p.Dead).MinBy(p => Vector2.DistanceSquared(p.Pos, at)) is not { } culprit) continue;
            foreach (Ent e in Ents)
                if (e is CreatureEnt { Species: Species.Phage } c && Vector2.Distance(c.Pos, at) < 260) Provoke(c, culprit);
        }
        Grid.Broken.Clear();
        for (int k = _wounds.Count - 1; k >= 0; k--)
        {
            var (i, due) = _wounds[k];
            if (_tick < due) continue;
            int x = i % Grid.W, y = i / Grid.W;
            var at = new Vector2((x + 0.5f) * T, (y + 0.5f) * T);
            if (Ents.Exists(e => e.Overlaps(at, new Vector2(12, 12))))
            {
                _wounds[k] = (i, _tick + 60);
                continue;
            }
            _wounds.RemoveAt(k);
            if (Grid.At(x, y).Mat == Mat.Empty) Grid.SetMat(x, y, Mat.Flesh);
        }
    }

    void TickCells()
    {
        Cells.Step();
        foreach (var (ev, x, y) in Cells.Events)
        {
            var at = new Vector2((x + 0.5f) * T, (y + 0.5f) * T);
            if (ev is CellEvent.Steam or CellEvent.Quench or CellEvent.Melt) Emit(FxKind.Steam, at);
        }
        Cells.Events.Clear();
    }

    void TickPickup(PickupEnt p)
    {
        if (p.Floating) return;
        p.Vel.Y = MathF.Min(260, p.Vel.Y + 700 * Dt);
        if (Body.CellAt(Grid, p.Pos).Fluid != Fluid.None) p.Vel.Y = MathF.Min(p.Vel.Y, 30);
        Hit h = Body.Move(Grid, ref p.Pos, ref p.Vel, p.Half, Dt, false, false, GateFilter.Closed);
        if ((h & Hit.Floor) != 0) p.Vel.X *= 0.8f;
        Contain(p);
        if (p.DroppedBy != null && Vector2.Distance(p.DroppedBy.Pos, p.Pos) > 48) p.DroppedBy = null;
        if (p.Age < 0.5f || p.What is PickupKind.Weapon or PickupKind.Ability) return;
        foreach (PlayerEnt pl in Players)
        {
            Vector2 d = pl.Pos - p.Pos;
            if (pl != p.DroppedBy && d.LengthSquared() < 44 * 44 && pl.Bag.HasRoom(p.What, p.Item)) p.Vel += Vector2.Normalize(d) * 40;
        }
    }

    void Contain(Ent e)
    {
        float x = Math.Clamp(e.Pos.X, 8 + e.Half.X, WidthPx - 8 - e.Half.X), y = Math.Clamp(e.Pos.Y, 8, HeightPx - 8 - e.Half.Y);
        if (x != e.Pos.X) { e.Pos.X = x; e.Vel.X = -e.Vel.X * 0.5f; }
        if (y != e.Pos.Y) { e.Pos.Y = y; e.Vel.Y = 0; }
    }

    void Environment(Ent e)
    {
        e.Invuln = MathF.Max(0, e.Invuln - Dt);
        e.Stun = MathF.Max(0, e.Stun - Dt);
        TickCold(e);
        if (e is PlayerEnt diver) TickBreath(diver);
        if (e.Dead) return;
        if (e.Kind is not (EntKind.Player or EntKind.Creature or EntKind.Flora or EntKind.Bank or EntKind.Boss)) return;

        bool lava = false, fire = false, water = false;
        int x0 = (int)((e.Pos.X - e.Half.X) / T), x1 = (int)((e.Pos.X + e.Half.X) / T);
        int y0 = (int)((e.Pos.Y - e.Half.Y) / T), y1 = (int)((e.Pos.Y + e.Half.Y + 1) / T);
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            Cell c = Grid.At(x, y);
            lava |= c.Fluid == Fluid.Lava && c.Level > 1;
            water |= c.Fluid == Fluid.Water && c.Level > 2;
            fire |= c.Fire > 0;
        }
        if (water)
        {
            if (e.Wet <= 0 && e.Vel.Y > 80) Emit(FxKind.Splash, e.Pos + new Vector2(0, e.Half.Y));
            e.Wet = 3;
            e.Burn = 0;
        }
        else e.Wet = MathF.Max(0, e.Wet - Dt);

        bool heatproof = e is PlayerEnt pe ? pe.Has(Ability.ThermalShell) : e is CreatureEnt { Species: Species.Emberback or Species.Burrower };
        if (lava && !heatproof && e.Kind != EntKind.Boss) Hurt(e, 45 * Dt, DamageType.Fire, null, Vector2.Zero);
        if ((fire || lava) && !water && !heatproof && e.Kind != EntKind.Boss) e.Burn = MathF.Max(e.Burn, 2f);
        if (e.Burn > 0)
        {
            e.Burn -= Dt;
            if (!heatproof) Hurt(e, 7 * Dt, DamageType.Fire, null, Vector2.Zero);
        }
        if (e is CreatureEnt { Species: Species.Emberback } && water) Hurt(e, 10 * Dt, DamageType.Cold, null, Vector2.Zero);
    }

    static readonly float[] PlayerResist = { 1, 1, 1, 1, 1, 1, 1 };

    public static float BankWeakness(int bank, DamageType t) => bank switch
    {
        0 => t is DamageType.Kinetic or DamageType.Blast ? 2f : 0.7f,
        1 => t is DamageType.Energy or DamageType.Fire ? 2f : 0.7f,
        _ => t is DamageType.Shock or DamageType.Blade ? 2f : 0.7f,
    };

    public float Hurt(Ent e, float amount, DamageType type, Ent? source, Vector2 knock)
    {
        if (e.Dead || e.Invuln > 0 || amount <= 0) return 0;
        float mul = 1;
        switch (e)
        {
            case PlayerEnt p:
                if (p.M.Dashing) return 0;
                mul = PlayerResist[(int)type] * MathF.Pow(0.92f, p.Modules[(int)Module.Plating]);
                if (type == DamageType.Fire && p.Has(Ability.ThermalShell)) return 0;
                if (source != null) p.LastHitBy = source;
                break;
            case CreatureEnt c:
                mul = c.Info.Resist[(int)type];
                if (c.Species == Species.Bulwark && c.Stun <= 0 && knock.X != 0 && type is not (DamageType.Blast or DamageType.Shock or DamageType.Fire) &&
                    c.Left == knock.X > 0)
                {
                    mul *= 0.15f;
                    Emit(FxKind.Deflect, c.Pos + new Vector2(c.Left ? -10 : 10, 0));
                }
                if (c.Species == Species.Burrower && c.Hidden)
                {
                    if (type != DamageType.Blast) return 0;
                    c.Hidden = false;
                    c.Stun = 2;
                }
                if (c.Species == Species.Stalker && type == DamageType.Shock) c.Reveal = 5;
                if (c.Species == Species.VoltJelly && type == DamageType.Shock)
                {
                    c.Hp = MathF.Min(c.MaxHp, c.Hp + amount);
                    c.State = AiState.Windup;
                    c.T = 0.2f;
                    return 0;
                }
                if (source != null && source != c) Provoke(c, source);
                break;
            case BossEnt b:
                if (!b.Open || b.Move == BossMove.Dormant) { Emit(FxKind.Deflect, b.Pos); return 0; }
                break;
            default:
                if (e.Kind == EntKind.Bank)
                {
                    if (Boss is not { Move: not BossMove.Dormant }) return 0;
                    mul = BankWeakness(e.Sub, type);
                }
                else if (e.Kind is not (EntKind.Flora or EntKind.Crate)) return 0;
                break;
        }
        mul *= BreakIce(e, amount, type);
        if (type == DamageType.Cold && source != null) Chill(e, amount * 0.04f);
        if (type == DamageType.Shock && e.Wet > 0) mul *= 1.6f;
        if (type == DamageType.Fire && e.Wet > 0) mul *= 0.3f;
        float dealt = amount * mul;
        e.Hp -= dealt;
        if (dealt >= 1) Emit(FxKind.Number, e.Pos - new Vector2(0, e.Half.Y), new Vector2(mul > 1.3f ? 1 : mul < 0.75f ? 2 : 0, 0), (int)MathF.Ceiling(dealt));
        if (e is PlayerEnt pk) pk.M.Vel += knock;
        else if (e is CreatureEnt ck && ck.Species != Species.Bulwark) ck.Vel += knock * (e.Elite ? 0.4f : 1f);
        if (e.Hp <= 0) Kill(e, source);
        return dealt;
    }

    void Provoke(CreatureEnt c, Ent source)
    {
        if (source is ShotEnt s) source = s.Owner!;
        if (source is null or { Dead: true }) return;
        c.Provoked = 14;
        c.Target = source;
        if (c.Species != Species.Mosshorn) return;
        foreach (Ent e in Ents)
            if (e is CreatureEnt { Species: Species.Mosshorn } m && m != c && Vector2.Distance(m.Pos, c.Pos) < 220)
            {
                m.Provoked = 14;
                m.Target = source;
            }
    }

    void Kill(Ent e, Ent? source)
    {
        e.Dead = true;
        Emit(FxKind.Death, e.Pos, e.Half, (int)e.Kind * 16 + e.Sub);
        switch (e)
        {
            case PlayerEnt p:
                Ent? killer = source ?? p.LastHitBy;
                if (killer is ShotEnt s) killer = s.Owner;
                ScatterLoot(p, killer as PlayerEnt);
                _host.PlayerDied(this, p, killer);
                break;
            case CreatureEnt c:
                int n = Rng.Range(1, c.Info.DropMax + 1) + (c.Elite ? 3 : 0);
                for (int i = 0; i < n; i++) Drop(PickupKind.Ingredient, (int)c.Info.Drop, 1, c.Pos);
                if (Rng.Chance(c.Elite ? 1 : 0.1f)) Drop(PickupKind.Medkit, 0, 1, c.Pos);
                if (c.Elite) Drop(PickupKind.Module, Rng.Range(0, (int)Module.Count), 1, c.Pos);
                if (c.Species == Species.Emberback)
                {
                    Explode(c.Pos, 34, 26, c, fiery: c.Wet <= 0);
                }
                break;
            case BossEnt b: _host.BossDied(this, b); break;
            default:
                if (e.Kind == EntKind.Flora) BurstFlora(e, source);
                if (e.Kind == EntKind.Crate)
                {
                    Drop(PickupKind.Ingredient, Rng.Chance(0.6f) ? (int)Ingredient.Circuit : Rng.Range(0, (int)Ingredient.Count), 1, e.Pos);
                    if (Rng.Chance(0.35f)) Drop(PickupKind.Medkit, 0, 1, e.Pos);
                }
                if (e.Kind == EntKind.Bank) Explode(e.Pos, 26, 0, e);
                break;
        }
    }

    void BurstFlora(Ent e, Ent? source)
    {
        switch ((Flora)e.Sub)
        {
            case Flora.GlowCap:
                Drop(PickupKind.Ingredient, (int)Ingredient.Biomass, 1, e.Pos);
                foreach (PlayerEnt p in Players)
                    if (Vector2.Distance(p.Pos, e.Pos) < 34 && p.Hp < p.MaxHp)
                    {
                        p.Hp = MathF.Min(p.MaxHp, p.Hp + 6);
                        Emit(FxKind.Heal, p.Pos);
                    }
                break;
            case Flora.FireBulb:
                Drop(PickupKind.Ingredient, (int)Ingredient.Volatile, 1, e.Pos);
                Explode(e.Pos, 26, 18, source ?? e, fiery: true);
                break;
            case Flora.FrostLily:
                Drop(PickupKind.Ingredient, (int)Ingredient.Crystal, 1, e.Pos);
                Freeze(e.Pos, 30, 14, source ?? e);
                break;
            case Flora.Bladder:
                Drop(PickupKind.Ingredient, (int)Ingredient.Biomass, 1, e.Pos);
                Emit(FxKind.Pulse, e.Pos, new Vector2(46, 0), 3);
                foreach (Ent o in Ents)
                {
                    Vector2 d = o.Pos - e.Pos - new Vector2(0, 8);
                    if (o.Dead || d.Length() > 46) continue;
                    Vector2 push = Vector2.Normalize(d + new Vector2(0.01f, 0)) * 330;
                    if (o is PlayerEnt pl) pl.M.Vel = push;
                    else if (o is CreatureEnt or ShotEnt { Stuck: false }) o.Vel = push;
                }
                break;
            case Flora.ShardBloom:
                Drop(PickupKind.Ingredient, (int)Ingredient.Crystal, 1, e.Pos);
                for (int i = 0; i < 6; i++)
                    Shoot(source ?? e, ShotKind.IceShard, e.Pos, new Vector2(MathF.Cos(i * 0.6f + 3.3f), MathF.Sin(i * 0.6f + 3.3f)) * 200, 8, DamageType.Kinetic, 0.6f);
                break;
        }
    }

    public void Freeze(Vector2 at, float radius, float damage, Ent source)
    {
        Emit(FxKind.Pulse, at, new Vector2(radius, 0), 1);
        ForTiles(at, radius, (x, y) =>
        {
            Cell c = Grid.At(x, y);
            Grid.SetFire(x, y, 0);
            if (c.Fluid == Fluid.Water && c.Level > 4) Grid.SetMat(x, y, Mat.Ice);
            else if (c.Fluid == Fluid.Lava) Grid.SetMat(x, y, Mat.Obsidian);
        });
        foreach (Ent e in Ents.ToArray())
            if (e != source && e.Kind is EntKind.Player or EntKind.Creature && Vector2.Distance(e.Pos, at) < radius + e.Half.X)
                Hurt(e, damage, DamageType.Cold, source, Vector2.Zero);
    }

    void ForTiles(Vector2 at, float radius, Action<int, int> f)
    {
        int r = (int)(radius / T) + 1, cx = (int)(at.X / T), cy = (int)(at.Y / T);
        for (int y = cy - r; y <= cy + r; y++)
        for (int x = cx - r; x <= cx + r; x++)
            if (Grid.In(x, y) && Vector2.Distance(new Vector2((x + 0.5f) * T, (y + 0.5f) * T), at) <= radius) f(x, y);
    }

    /// Everything but the sidearm and abilities falls out. A player's kill also pays out the victim's bounty.
    void ScatterLoot(PlayerEnt p, PlayerEnt? killer)
    {
        foreach (Item i in p.Bag.Items)
            if (!ItemInfo.IsBound(i.Kind, i.Sub)) Drop(i.Kind, i.Sub, i.Count, p.Pos, false, i.Level).Condition = i.Weapon?.Condition ?? 1;
        if (killer != null && killer != p)
        {
            for (int i = 0; i < 3 + p.Bounty; i++) Drop(PickupKind.Ingredient, Rng.Range(0, (int)Ingredient.Count), 2, p.Pos);
            Drop(PickupKind.Module, Rng.Range(0, (int)Module.Count), 1, p.Pos);
            Drop(PickupKind.Weapon, (int)WeaponLoot.Roll(Rng, 2), 1, p.Pos);
            for (int i = 0; i < 2; i++) Drop(PickupKind.Medkit, 0, 1, p.Pos);
            killer.Kills++;
        }
        p.Bag.Items.RemoveAll(i => !ItemInfo.IsBound(i.Kind, i.Sub));
        p.Refresh();
    }
}

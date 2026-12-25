using System.Numerics;
using System.Runtime.InteropServices;
using FieldInfo = System.Reflection.FieldInfo;
using BindingFlags = System.Reflection.BindingFlags;
using Bounty.Core;
using Bounty.Core.Native;
using Bounty.Core.Sim;
using Bounty.Core.World;
using GdUnit4;
using static GdUnit4.Assertions;

namespace Bounty.Tests;

/// Plays the C# rooms and the Zig rooms side by side with the same input and compares everything in them after every
/// tick. Whoever changes the rules on one side has to change them on the other.
[TestSuite]
public class RoomParityTest
{
    /// Matches entity.Notice.Kind_ in sim/src/entity.zig.
    enum Told { NoRoom, TookAbility, TookIdleGear, Took, TookToPack, NoRoomForLayout, NoOtherLayout, NearlyBroken, Broke, BossAwake, BossOpen, BossEnraged }

    sealed class Host : IRoomHost
    {
        public readonly List<(int Kind, int Who, Ent? Killer)> Events = new();
        public readonly List<(int Player, Told What)> Notices = new();
        public readonly HashSet<int> Home = new();

        public void PlayerDied(RoomSim room, PlayerEnt victim, Ent? killer) => Events.Add((0, victim.Sub, killer));
        public void BossDied(RoomSim room, BossEnt boss) => Events.Add((1, boss.Sub, null));
        public void InventoryChanged(PlayerEnt p) { }
        public bool IsWorldOwner(RoomSim room, PlayerEnt p) => Home.Contains(p.Session);

        public void Notify(PlayerEnt p, string text) => Notices.Add((p.Session, text switch
        {
            "NO ROOM IN YOUR PACK" => Told.NoRoom,
            "NO ROOM IN YOUR PACK TO SWITCH LAYOUT" => Told.NoRoomForLayout,
            "NO OTHER LAYOUT. SET ONE UP IN THE INVENTORY" => Told.NoOtherLayout,
            "THE LEDGER IS AWAKE" => Told.BossAwake,
            "SHUTTER DOWN: HIT THE CORE" => Told.BossOpen,
            "LEDGER: OVERDRAWN" => Told.BossEnraged,
            _ when text.EndsWith("WEAR IT TO USE IT") => Told.TookIdleGear,
            _ when text.EndsWith("PRESS 1 TO SWAP") => Told.TookToPack,
            _ when text.EndsWith("IS NEARLY BROKEN. REPAIR IT") => Told.NearlyBroken,
            _ when text.EndsWith(" BROKE") => Told.Broke,
            _ when text.Contains(": ") => Told.TookAbility,
            _ => Told.Took,
        }));
    }

    /// Writes a C# room in the order of sim/src/dump.zig, remembering what each word is.
    sealed class Dump
    {
        public readonly List<uint> Words = new(4096);
        /// What each word is. Only filled in once there is something to explain.
        public readonly List<string> Names = new();
        public bool Naming;
        string _in = "";

        static readonly FieldInfo Tick = Field("_tick"), Wounds = Field("_wounds"), Walls = Field("_walls");
        static FieldInfo Field(string name) => typeof(RoomSim).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;

        void I(string name, params int[] v) { foreach (int i in v) Add(name, (uint)i); }
        void F(string name, params float[] v) { foreach (float f in v) Add(name, BitConverter.SingleToUInt32Bits(f)); }
        void V(string name, params Vector2[] v) { foreach (Vector2 p in v) F(name, p.X, p.Y); }
        void B(string name, params bool[] v) { foreach (bool b in v) Add(name, b ? 1u : 0); }
        void Add(string name, uint v)
        {
            Words.Add(v);
            if (Naming) Names.Add($"{_in} {name}");
        }

        void Source(string name, Ent? e) => I(name, e == null ? 255 : (int)e.Kind, e?.Sub ?? 0);
        void Present(string name, RoomSim r, Ent? e) => I(name, e != null && r.Ents.Contains(e) ? e.Id : 0);

        public void Write(RoomSim r, Host host)
        {
            Words.Clear();
            Names.Clear();
            _in = "room";
            I("tick", (int)Tick.GetValue(r)!);
            I("rng", (int)r.Rng.State, (int)(r.Rng.State >> 32));
            I("fx", r.Fx.Count);
            foreach (Fx f in r.Fx) { I("fx", (int)f.Kind, f.P); V("fx", f.A, f.B); }
            I("events", host.Events.Count);
            foreach (var (kind, who, killer) in host.Events) { I("event", kind, who); Source("killer", killer); }
            I("notices", host.Notices.Count);
            foreach (var (player, what) in host.Notices) I("notice", player, (int)what);
            var wounds = (List<(int Index, int Due)>)Wounds.GetValue(r)!;
            I("wounds", wounds.Count);
            foreach (var (i, due) in wounds) I("wound", i, due);
            var walls = (List<(int Index, int Due, Ent Owner)>)Walls.GetValue(r)!;
            I("walls", walls.Count);
            foreach (var (i, due, owner) in walls) { I("wall", i, due); Source("wall owner", owner); }
            I("ents", r.Ents.Count);
            foreach (Ent e in r.Ents) Write(r, e);
        }

        void Write(RoomSim r, Ent e)
        {
            if (Naming) _in = $"{e.Kind} {(e is CreatureEnt c0 ? c0.Species : e is ShotEnt s0 ? s0.Shot : e.Sub)} #{e.Id}";
            I("id", e.Id, (int)e.Kind, e.Sub);
            V("pos", e.Pos); V("vel", e.Vel); V("half", e.Half);
            F("hp", e.Hp); F("max hp", e.MaxHp); F("angle", e.Angle);
            F("burn", e.Burn); F("wet", e.Wet); F("stun", e.Stun); F("invuln", e.Invuln); F("age", e.Age);
            F("chill", e.Chill); F("frozen", e.Frozen); F("chill proof", e.ChillProof);
            B("left", e.Left); B("elite", e.Elite); B("ground", e.Ground);
            switch (e)
            {
                case PlayerEnt p: Write(p); break;
                case CreatureEnt c:
                    I("state", (int)c.State);
                    F("t", c.T); F("hit cool", c.HitCool); F("provoked", c.Provoked); F("reveal", c.Reveal);
                    V("home", c.Home); B("hidden", c.Hidden); I("shots", c.Shots);
                    Present("target", r, c.Target);
                    break;
                case ShotEnt s:
                    F("damage", s.Damage); F("life", s.Life); F("gravity", s.Gravity); F("fuse", s.Fuse);
                    I("bounces", s.Bounces, (int)s.Type); B("stuck/alt", s.Stuck, s.Alt);
                    Source("owner", s.Owner);
                    Present("target", r, s.Target);
                    break;
                case PickupEnt k:
                    I("item", k.Item, k.Count, k.Level); F("condition", k.Condition); B("floating", k.Floating);
                    Present("dropped by", r, k.DroppedBy);
                    break;
                case PropEnt q: I("tally", q.Tally); break;
                case BossEnt b: I("move", (int)b.Move); I("phase", b.Phase); I("step", b.Step); F("t", b.T); B("open", b.Open); break;
            }
        }

        void Write(PlayerEnt p)
        {
            MoveState m = p.M;
            V("m.pos", m.Pos); V("m.vel", m.Vel); V("m.dash", m.DashDir);
            F("m.timers", m.Coyote, m.Buffer, m.DashTime, m.DashCool, m.DropTime);
            I("m.sides", m.Face, m.Wall, m.Kicked, m.AirJumps); B("m.ground/climb", m.Ground, m.Climb); I("m.prev", (int)m.Prev);
            I("abilities", p.Abilities); I("kills", p.Kills); B("scoped", p.Scoped); F("breath", p.Breath); F("fire anim", p.FireAnim);
            Source("last hit", p.LastHitBy);
            I("modules", p.Modules);
            I("items", p.Bag.Items.Count);
            foreach (Item i in p.Bag.Items)
            {
                string name = Naming ? $"bag {ItemInfo.Name(i.Kind, i.Sub)}" : "";
                I(name, i.Id, (int)i.Kind, i.Sub, i.Count, (int)i.Zone, i.X, i.Y, i.Rot);
                if (i.Weapon is not { } w) continue;
                I(name, w.Level, w.Mag);
                F(name, w.Condition, w.Reload, w.Cooldown, w.Heat, w.Hold, w.Spin, w.Focus);
                I(name, w.FocusId); B(name, w.Overheated, w.Held);
            }
            I("layout", p.Bag.Layout);
            for (int l = 0; l < Inventory.Layouts; l++) I("layout hands", p.Bag.InLayout(l, 0)?.Id ?? 0, p.Bag.InLayout(l, 1)?.Id ?? 0);
        }
    }

    /// One room on both sides.
    sealed class Twin : IDisposable
    {
        public readonly Host Host = new();
        public readonly RoomSim Cs;
        public readonly ZigRoom Zig;
        public readonly Vector2 Hub;
        readonly string _name;
        readonly Dump _dump = new();
        readonly List<PlayerEnt> _joined = new();
        readonly uint[] _theirs = new uint[200_000];
        public int Ticks;
        int _lives;

        public Twin(string name, RoomNode node, RoomLayout layout, ulong seed)
        {
            _name = name;
            Hub = layout.Hub;
            Zig = new ZigRoom(layout.Grid, layout.Gates, layout.Spawns, node.Ring, seed);
            Cs = new RoomSim(node, layout, Host, seed);
            Compare();
        }

        public void Dispose() => Zig.Dispose();

        public PlayerEnt Join(int sub, Vector2 at, bool home, bool power)
        {
            // Every life is someone new, as on the server.
            int id = ++_lives;
            var p = new PlayerEnt { Kind = EntKind.Player, Sub = (byte)sub, Session = id, Half = PlayerMove.Half, Hp = 100, MaxHp = 100, CorePower = power };
            p.Give(PickupKind.Weapon, (int)WeaponType.Sidearm);
            p.M = new MoveState { Pos = at, Face = 1 };
            p.Pos = at;
            if (home) Host.Home.Add(id); else Host.Home.Remove(id);
            Cs.Enter(p);
            _joined.Add(p);
            if (!Zig.Enter(id, sub, at, home, power)) throw new InvalidOperationException("no seat");
            return p;
        }

        /// Whether a player has died and the room has let go of them.
        public bool IsGone(PlayerEnt p) => !_joined.Contains(p);

        /// The room's part of GameServer.Step.
        public void Step(PlayerEnt p, InputFrame f)
        {
            EntKind? used = null, theirs = Zig.Step(p.Session, f);
            if (!p.Dead)
            {
                Btn prev = p.M.Prev;
                if (p.Stun > 0) f.Buttons = Btn.None;
                PlayerMove.Step(ref p.M, f, Cs.Grid, Cs.Gates, p.Abilities);
                (p.Pos, p.Vel, p.Ground, p.Angle, p.Left) = (p.M.Pos, p.M.Vel, p.M.Ground, f.AimAngle, f.AimDir.X < 0);
                Cs.UsePlayer(p, f, prev);
                Cs.AutoPickup(p);
                if ((f.Buttons & ~prev & Btn.Interact) != 0)
                {
                    Ent? e = RoomSim.Usable(Cs.Ents, p);
                    if (e is PickupEnt k) Cs.Take(p, k); else used = e?.Kind;
                }
            }
            if (used != theirs) throw new InvalidOperationException($"{_name}: C# used {used}, Zig {theirs}");
        }

        /// The arrival's part of GameServer.Place.
        public void Send(PlayerEnt p, Twin to)
        {
            Vector2 at = to.Hub - new Vector2(0, PlayerMove.Half.Y);
            Cs.Leave(p);
            _joined.Remove(p);
            p.Pos = p.M.Pos = at;
            to.Cs.Enter(p);
            to._joined.Add(p);
            to.Host.Home.Add(p.Session);
            to._lives = _lives = Math.Max(_lives, to._lives);
            if (!Zig.Transfer(to.Zig, p.Session, at)) throw new InvalidOperationException("no seat");
        }

        public void Conjure(PlayerEnt p, PickupKind kind, int sub)
        {
            Cs.Conjure(p, kind, sub);
            Zig.Conjure(p.Session, kind, sub);
        }

        public void Toggle(PlayerEnt p, Item i)
        {
            Zig.Command(p.Session, ZigRoom.Ask.Use, i.Id);
            Cs.UseItem(p, i);
        }

        /// A random rearrangement, use, craft or drop.
        public void Fiddle(PlayerEnt p, Rng rng)
        {
            Inventory bag = p.Bag;
            var ask = (ZigRoom.Ask)rng.Range(0, 6);
            byte a = 0, z = 0, x = 0, y = 0, rot = 0;
            Item? item = bag.Items.Count > 0 ? rng.Pick(bag.Items) : null;
            switch (ask)
            {
                case ZigRoom.Ask.Move:
                    (a, z, x, y, rot) = (item?.Id ?? 0, (byte)rng.Range(0, 3), (byte)rng.Range(0, 9), (byte)rng.Range(0, 9), (byte)rng.Range(0, 4));
                    if (item == null) break;
                    bag.Move(item, (Zone)z, x, y, rot);
                    p.Refresh();
                    break;
                case ZigRoom.Ask.Use: a = item?.Id ?? 0; Cs.UseItem(p, item); break;
                case ZigRoom.Ask.SelectLayout: a = (byte)rng.Range(0, Inventory.Layouts); Cs.SelectLayout(p, a); break;
                case ZigRoom.Ask.ScrollLayout: a = (byte)rng.Range(0, 2); Cs.ScrollLayout(p, a == 1 ? 1 : -1); break;
                case ZigRoom.Ask.Craft: a = (byte)rng.Range(0, Recipe.All.Length); Cs.Craft(p, Recipe.All[a]); break;
                case ZigRoom.Ask.Discard: a = item?.Id ?? 0; if (item != null && rng.Chance(0.3f)) Cs.PutDown(p, item); else a = 0; break;
            }
            Zig.Command(p.Session, ask, a, z, x, y, rot);
        }

        public void Tick()
        {
            Cs.Tick();
            foreach (PlayerEnt p in _joined.Where(p => p.Dead).ToList())
            {
                Cs.Leave(p);
                _joined.Remove(p);
            }
            Zig.Tick();
            Ticks++;
        }

        public void Compare()
        {
            _dump.Write(Cs, Host);
            int n = Zig.Dump(_theirs);
            ReadOnlySpan<uint> ours = CollectionsMarshal.AsSpan(_dump.Words), theirs = _theirs.AsSpan(0, Math.Min(n, _theirs.Length));
            int at = ours.CommonPrefixLength(theirs);
            if (at < Math.Max(ours.Length, n))
            {
                _dump.Naming = true;
                _dump.Write(Cs, Host);
                var differ = Enumerable.Range(at, Math.Min(_dump.Words.Count, n) - at).Where(i => _dump.Words[i] != _theirs[i]).Take(14)
                    .Select(i => $"{_dump.Names[i]}: C# {Show(_dump.Words[i])} Zig {Show(_theirs[i])}");
                throw new InvalidOperationException($"{_name}, tick {Ticks}: word {at} of {_dump.Words.Count} and {n} differs\n  {string.Join("\n  ", differ)}\n  C# fx {string.Join(", ", Cs.Fx.Select(f => f.Kind))}\n  Zig fx {string.Join(", ", Enumerable.Range(0, (int)_theirs[3]).Select(i => (FxKind)_theirs[4 + i * 6]))}\n{Around()}");
            }
            ReadOnlySpan<uint> cells = MemoryMarshal.Cast<Cell, uint>(Cs.Grid.Cells), zig = MemoryMarshal.Cast<Cell, uint>(Zig.Cells);
            int cell = cells.CommonPrefixLength(zig);
            if (cell < cells.Length)
                throw new InvalidOperationException($"{_name}, tick {Ticks}: tile ({cell % Cs.Grid.W}, {cell / Cs.Grid.W}) is {cells[cell]:x} in C#, {zig[cell]:x} in Zig");
            foreach (Fx f in Cs.Fx) Seen.Add(f.Kind == FxKind.Combo ? (Combo)f.P : f.Kind);
            foreach (var (_, what) in Host.Notices) Seen.Add(what);
            Cs.Fx.Clear();
            Host.Events.Clear();
            Host.Notices.Clear();
            Zig.Clear();
        }

        string Around() => string.Join("\n", Cs.Ents.Where(e => e is CreatureEnt or PlayerEnt || IsOrdnance(e)).Select(e => $"    {e.Kind} {e.Sub} #{e.Id} {e.Pos} hp {e.Hp} age {e.Age}" + e switch
        {
            CreatureEnt c => $" target {c.Target?.Kind} {c.Target?.Sub} #{c.Target?.Id} {c.Target?.Pos} dead {c.Target?.Dead} here {c.Target != null && Cs.Ents.Contains(c.Target)}",
            ShotEnt s => $" owner {s.Owner?.Kind} #{s.Owner?.Id} dead {s.Owner?.Dead}",
            _ => "",
        }));
        static bool IsOrdnance(Ent e) => e is ShotEnt { Shot: ShotKind.Bomb or ShotKind.Mine or ShotKind.Grenade };

        public readonly HashSet<object> Seen = new();
        static string Show(uint w) => $"{w:x8} ({BitConverter.UInt32BitsToSingle(w)} / {(int)w})";
    }

    /// Someone who hunts whatever is near, badly.
    sealed class Bot
    {
        public PlayerEnt P;
        public Func<Ent, bool> Prey = e => e.Kind is EntKind.Creature or EntKind.Player or EntKind.Boss or EntKind.Bank or EntKind.Flora or EntKind.Crate;
        /// Holds a frost pistol in the left hand, and saves the right for whatever is frozen.
        public bool FreezesFirst;
        readonly Rng _rng;
        Btn _held;
        float _aim;
        uint _seq;

        public Bot(PlayerEnt p, Rng rng) => (P, _rng) = (p, rng);

        public InputFrame Next(RoomSim room)
        {
            if (_rng.Chance(0.08f))
            {
                _held = (Btn)(_rng.Next() & 63);
                if (_rng.Chance(0.5f)) _held |= Btn.FireL;
                if (_rng.Chance(0.4f)) _held |= Btn.FireR;
            }
            Btn tap = _rng.Chance(0.04f) ? (Btn)(1 << _rng.Range(8, 13)) : 0;
            if (_seq % 9 == 0)
            {
                Ent? prey = room.Ents.Where(e => e != P && Prey(e))
                    .MinBy(e => Vector2.Distance(e.Pos, P.Pos));
                _aim = prey == null || _rng.Chance(0.15f) ? _rng.Range(0f, MathF.Tau) : SimMath.Atan2(prey.Pos.Y - P.Pos.Y, prey.Pos.X - P.Pos.X) + _rng.Range(-0.1f, 0.1f);
            }
            if (FreezesFirst)
            {
                bool frozen = room.Ents.Exists(e => e is CreatureEnt { Frozen: > 0 });
                _held = _held & ~(Btn.FireL | Btn.FireR) | (frozen ? Btn.FireR : Btn.FireL);
            }
            return new InputFrame { Seq = ++_seq, Buttons = _held | tap, Aim = InputFrame.PackAngle(_aim) };
        }
    }

    static void Equip(Twin t, PlayerEnt p, Rng rng, int weapons)
    {
        for (int i = 0; i < weapons; i++) t.Conjure(p, PickupKind.Weapon, rng.Range(1, (int)WeaponType.Count));
        for (int i = 0; i < 3; i++) t.Conjure(p, PickupKind.Module, rng.Range(0, (int)Module.Count));
        for (int i = 0; i < 2; i++) t.Conjure(p, PickupKind.Ability, rng.Range(1, (int)Ability.WhiteKey + 1));
        t.Conjure(p, PickupKind.Medkit, 0);
        t.Conjure(p, PickupKind.Ingredient, rng.Range(0, (int)Ingredient.Count));
        t.Compare();
    }

    static void Play(Twin t, List<Bot> bots, Rng rng, int ticks, bool home, bool revive = true)
    {
        for (int i = 0; i < ticks; i++)
        {
            foreach (Bot b in bots)
            {
                if (t.IsGone(b.P))
                {
                    if (!revive) continue;
                    b.P = t.Join(b.P.Sub, t.Hub - new Vector2(0, PlayerMove.Half.Y), home, false);
                    Equip(t, b.P, rng, 4);
                }
                t.Step(b.P, b.Next(t.Cs));
                if (!b.P.Dead && rng.Chance(0.02f)) t.Fiddle(b.P, rng);
            }
            t.Tick();
            t.Compare();
        }
    }

    /// Plays every scene at once and lists the ones that came apart.
    static HashSet<object> PlayAll<T>(IEnumerable<T> scenes, Action<T, HashSet<object>> play)
    {
        var seen = new HashSet<object>();
        var broken = new List<string>();
        Parallel.ForEach(scenes, scene =>
        {
            var here = new HashSet<object>();
            string? why = null;
            try { play(scene, here); }
            catch (Exception e) { why = e.Message; }
            lock (seen)
            {
                seen.UnionWith(here);
                if (why != null) broken.Add(why);
            }
        });
        AssertThat(broken.Count).OverrideFailureMessage($"{broken.Count} rooms came apart\n{string.Join("\n", broken.Order().Take(6))}").IsEqual(0);
        return seen;
    }

    static Twin Room(WorldMap map, RoomNode node) =>
        new($"seed {map.Seed} room {node.Id} ({node.Kind}, {node.Theme})", node, RoomBuilder.Build(map, node), Rng.Hash(map.Seed, node.Id, 77));

    static void ExpectAll<T>(HashSet<object> seen, params T[] except) where T : struct, Enum
    {
        var missing = Enum.GetValues<T>().Except(except).Where(v => !seen.Contains(v)).ToList();
        AssertThat(missing.Count).OverrideFailureMessage($"never happened: {string.Join(", ", missing)}").IsEqual(0);
    }

    [TestCase(1)]
    [TestCase(2)]
    public void GeneratedWorlds(int seed)
    {
        var map = new WorldMap((ulong)seed);
        PlayAll(map.Rooms, (node, seen) =>
        {
            var rng = new Rng(Rng.Hash(map.Seed, node.Id));
            using Twin t = Room(map, node);
            var bots = new List<Bot>();
            for (int sub = 1; sub <= 1 + node.Id % 3; sub++)
            {
                PlayerEnt p = t.Join(sub, t.Hub - new Vector2(rng.Range(-20f, 20f), PlayerMove.Half.Y), true, sub == 1);
                Equip(t, p, rng, 5);
                bots.Add(new Bot(p, new Rng(rng.Next())));
            }
            Play(t, bots, rng, 700, true);
            seen.UnionWith(t.Seen);
        });
    }

    const int W = 64, H = 36, FloorRow = 27;

    /// A hall with a pool, a lava pit and a stretch of everything that reacts to something.
    static RoomLayout Hall(Species s, bool elite)
    {
        var g = new TileGrid(W, H);
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
        {
            if (x == 0 || x == W - 1 || y == 0 || y >= H - 2) g.SetMat(x, y, Mat.Bedrock);
            else if (y >= FloorRow)
            {
                bool pool = x is >= 14 and < 24, lava = x is >= 52 and < 56;
                if ((pool || lava) && y < FloorRow + 3) g.SetFluid(x, y, pool ? Fluid.Water : Fluid.Lava, 8);
                else g.SetMat(x, y, x < 10 ? Mat.Moss : x < 28 ? Mat.Rock : x < 36 ? Mat.Hull : x < 44 ? Mat.Flesh : x < 48 ? Mat.Ice : Mat.Dirt);
            }
            else if (y == 18 && x is >= 24 and < 34) g.SetMat(x, y, Mat.Platform);
            else if (x == 4 && y > 12) g.SetMat(x, y, Mat.Crystal);
        }
        var l = new RoomLayout { Grid = g, Hub = new Vector2(30 * 8, FloorRow * 8) };
        float floor = FloorRow * 8;
        for (int i = 0; i < 4; i++) l.Spawns.Add(new Spawn(SpawnKind.Creature, (byte)s, new Vector2(s == Species.Eel ? 130 + i * 12 : 180 + i * 50, s == Species.Eel ? floor + 16 : floor), elite && i == 0));
        for (int i = 0; i < 5; i++) l.Spawns.Add(new Spawn(SpawnKind.Flora, (byte)i, new Vector2(200 + i * 40, floor)));
        l.Spawns.Add(new Spawn(SpawnKind.Crate, 0, new Vector2(270, floor)));
        l.Spawns.Add(new Spawn(SpawnKind.Terminal, 0, new Vector2(300, floor)));
        return l;
    }

    [TestCase]
    public void EverySpeciesAgainstEveryWeapon()
    {
        var scenes = from s in Enum.GetValues<Species>() where s != Species.Count
            from w in Enumerable.Range(1, (int)WeaponType.Count - 1) select (s, w);
        var seen = PlayAll(scenes, (scene, seen) =>
        {
            var (s, w) = scene;
            var node = new RoomNode { Id = 0, X = 5, Y = 0, CW = 1, CH = 1, Ring = w % 3, Kind = RoomKind.Normal };
            var rng = new Rng(Rng.Hash(9, (int)s, w));
            using var t = new Twin($"{s} against {(WeaponType)w}", node, Hall(s, w % 4 == 0), rng.Next());
            PlayerEnt p = t.Join(1, t.Hub - new Vector2(0, PlayerMove.Half.Y), true, false);
            if (WeaponInfo.Of((WeaponType)w).Hands == 1)
            {
                t.Toggle(p, p.Bag.Items[0]);
                t.Conjure(p, PickupKind.Weapon, (int)WeaponType.FrostPistol);
            }
            t.Conjure(p, PickupKind.Weapon, w);
            Equip(t, p, rng, 2);
            Play(t, new List<Bot> { new(p, new Rng(rng.Next())) { FreezesFirst = WeaponInfo.Of((WeaponType)w).Hands == 1 } }, rng, 500, true);
            seen.UnionWith(t.Seen);
        });
        ExpectAll(seen, FxKind.Combo, FxKind.Warn);
        ExpectAll(seen, Combo.Count);
    }

    [TestCase]
    public void FullPacksAndWornOutWeapons()
    {
        var node = new RoomNode { Id = 0, X = 5, Y = 0, CW = 1, CH = 1, Ring = 0, Kind = RoomKind.Normal };
        var seen = PlayAll(Enumerable.Range(0, 16), (i, seen) =>
        {
            var rng = new Rng(Rng.Hash(6, i));
            RoomLayout l = Hall(Species.Mosshorn, false);
            l.Spawns.RemoveAll(s => s.Kind != SpawnKind.Terminal);
            for (int k = 0; k < 6; k++)
            {
                var at = new Vector2(210 + k * 12, FloorRow * 8);
                l.Spawns.Add(k < 3 ? new Spawn(SpawnKind.Ability, (byte)(1 + (i + k) % (int)Ability.WhiteKey), at) : new Spawn(SpawnKind.Weapon, (byte)rng.Range(1, (int)WeaponType.Count), at));
            }
            using var t = new Twin($"pack {i}", node, l, rng.Next());
            PlayerEnt p = t.Join(1, l.Hub - new Vector2(0, PlayerMove.Half.Y), true, false);
            if (i < 4)
            {
                // Fire until it falls apart.
                t.Conjure(p, PickupKind.Module, (int)Module.Loader);
                t.Toggle(p, p.Bag.Items[0]);
                t.Conjure(p, PickupKind.Weapon, (int)(i % 2 == 0 ? WeaponType.MachineGun : WeaponType.FlameThrower));
                for (uint n = 1; n < 7000 && !t.Seen.Contains(Told.Broke); n++)
                {
                    t.Step(p, new InputFrame { Seq = n, Buttons = Btn.FireL, Aim = 49152 });
                    t.Tick();
                    t.Compare();
                }
            }
            else
            {
                // Wear all that fits, then reach for the ability underfoot.
                for (int k = 0; k < 40 && p.Bag.Items[^1].Zone != Zone.Pack; k++) t.Conjure(p, PickupKind.Module, (int)Module.Overclock);
                t.Step(p, new InputFrame { Seq = 1, Buttons = Btn.Interact });
                t.Compare();
                var bots = new List<Bot> { new(p, new Rng(rng.Next())) };
                for (int round = 0; round < 20; round++)
                {
                    for (int k = 0; k < 3; k++)
                    {
                        var (kind, sub) = ItemInfo.All[rng.Range(0, ItemInfo.All.Length)];
                        if (rng.Chance(0.3f)) (kind, sub) = (PickupKind.Module, rng.Range(0, (int)Module.Count));
                        t.Conjure(bots[0].P, kind, sub);
                    }
                    for (int k = 0; k < 12; k++)
                    {
                        t.Fiddle(bots[0].P, rng);
                        t.Compare();
                    }
                    Play(t, bots, rng, 20, true);
                }
            }
            seen.UnionWith(t.Seen);
        });
        ExpectAll(seen, Told.BossAwake, Told.BossOpen, Told.BossEnraged);
    }

    [TestCase]
    public void BossFights()
    {
        var maps = Enumerable.Range(1, 12).Select(i => new WorldMap((ulong)i));
        var seen = PlayAll(maps, (map, seen) =>
        {
            var rng = new Rng(map.Seed);
            using Twin t = Room(map, map.Rooms.Single(n => n.Kind == RoomKind.Core));
            var bots = new List<Bot>();
            WeaponType[] arms = { WeaponType.Missiles, WeaponType.Sniper, WeaponType.Lightning, WeaponType.Laser, WeaponType.MachineGun };
            for (int sub = 1; sub <= 3; sub++)
            {
                PlayerEnt p = t.Join(sub, t.Hub - new Vector2(sub * 14 - 28, PlayerMove.Half.Y), sub < 3, true);
                foreach (WeaponType w in arms) t.Conjure(p, PickupKind.Weapon, (int)w);
                bots.Add(new Bot(p, new Rng(rng.Next())) { Prey = e => e.Kind is EntKind.Bank or EntKind.Boss });
            }
            Play(t, bots, rng, 1500, true);
            seen.UnionWith(t.Seen);
        });
        foreach (object what in new object[] { Told.BossAwake, Told.BossOpen, Told.BossEnraged, FxKind.Warn })
            AssertThat(seen.Contains(what)).OverrideFailureMessage($"never happened: {what}").IsTrue();
    }

    [TestCase]
    public void PlayersCarryEverythingFromRoomToRoom()
    {
        var map = new WorldMap(3);
        PlayAll(Enumerable.Range(0, map.Rooms.Count / 2), (i, _) =>
        {
            var rng = new Rng(Rng.Hash(5, i));
            using Twin a = Room(map, map.Rooms[i * 2]), b = Room(map, map.Rooms[i * 2 + 1]);
            var bots = new List<Bot>();
            for (int sub = 1; sub <= 2; sub++)
            {
                PlayerEnt p = a.Join(sub, a.Hub - new Vector2(0, PlayerMove.Half.Y), true, false);
                Equip(a, p, rng, 4);
                bots.Add(new Bot(p, new Rng(rng.Next())));
            }
            var (here, there) = (a, b);
            for (int trip = 0; trip < 5; trip++)
            {
                Play(here, bots, rng, 120, true, revive: false);
                foreach (Bot bot in bots.Where(x => !here.IsGone(x.P))) here.Send(bot.P, there);
                a.Compare();
                b.Compare();
                (here, there) = (there, here);
            }
        });
    }

    [TestCase]
    public void TablesAgree()
    {
        for (int i = 0; i < (int)WeaponType.Count; i++)
        {
            WeaponInfo w = WeaponInfo.Of((WeaponType)i);
            AssertThat(SimLib.Weapon(i)).IsEqual(new SimLib.WeaponRow((byte)w.Hands, w.Type, w.Base, w.Damage, w.Cooldown, w.Mag, w.Reload, w.Life));
        }
        for (int i = 0; i < (int)Species.Count; i++)
        {
            SpeciesInfo s = SpeciesInfo.Of((Species)i);
            SimLib.SpeciesRow z = SimLib.Creature(i);
            AssertThat((z.Hostile, z.Flies, z.Drop, (int)z.DropMax)).IsEqual((s.Temper == Temper.Hostile, s.Flies, s.Drop, s.DropMax));
            AssertThat((z.Hp, z.HalfW, z.HalfH, z.Speed, z.Damage, z.Sight)).IsEqual((s.Hp, s.HalfW, s.HalfH, s.Speed, s.Damage, s.Sight));
            for (int k = 0; k < s.Resist.Length; k++) AssertThat(z.Resist((DamageType)k)).IsEqual(s.Resist[k]);
        }
        AssertThat((SimLib.WeaponCount, SimLib.SpeciesCount)).IsEqual(((int)WeaponType.Count, (int)Species.Count));
    }
}

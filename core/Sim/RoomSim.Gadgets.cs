using System.Numerics;
using Bounty.Core.World;

namespace Bounty.Core.Sim;

public enum Combo : byte { Shatter, ThermalShock, CookOff, Overcharge, Carom, LiveWall, Count }

/// Weapons that set each other up: cold, position swaps, energy walls, mines and discs that bank off everything.
public sealed partial class RoomSim
{
    public const float WallSeconds = 7, FuseSeconds = 0.5f, BreathSeconds = 12, BreathRefill = 1.2f;
    const int WallHeight = 7, MaxBounces = 10, MaxMines = 5;

    readonly List<(int Index, int Due, Ent Owner)> _walls = new();

    void Announce(Combo c, Vector2 at) => Emit(FxKind.Combo, at - new Vector2(0, 14), default, (int)c);

    static bool Ordnance(Ent e) => e is ShotEnt { Shot: ShotKind.Bomb or ShotKind.Mine or ShotKind.Grenade };

    void Chill(Ent e, float amount)
    {
        if (e.Kind is not (EntKind.Player or EntKind.Creature) || e.Frozen > 0 || e.ChillProof > 0 || e.Dead) return;
        if (e.Wet > 0) amount *= 2;
        if (e.Elite || e is CreatureEnt { Species: Species.Bulwark }) amount *= 0.5f;
        e.Chill += amount;
        if (e.Chill < 1) return;
        e.Chill = 0;
        e.Burn = 0;
        e.Frozen = e is PlayerEnt ? 1.3f : 3;
        e.Stun = MathF.Max(e.Stun, e.Frozen);
        if (e is PlayerEnt p) p.M.Vel.X = 0;
        else e.Vel.X = 0;
        Emit(FxKind.Pulse, e.Pos, new Vector2(20, 0), 1);
    }

    void TickCold(Ent e)
    {
        e.Chill = MathF.Max(0, e.Chill - 0.25f * Dt);
        e.ChillProof = MathF.Max(0, e.ChillProof - Dt);
        if (e.Frozen <= 0) return;
        e.Frozen -= Dt;
        if (e.Frozen <= 0) e.ChillProof = 2.5f;
    }

    /// Blades and blasts break frozen bodies apart; sudden heat cracks them. Either way they are free afterwards.
    float BreakIce(Ent e, float amount, DamageType type)
    {
        bool heat = type == DamageType.Fire && amount >= 3, blow = type is DamageType.Blade or DamageType.Blast && amount >= 5;
        if (e.Frozen <= 0 || !(heat || blow)) return 1;
        e.Frozen = 0;
        e.Stun = 0;
        e.ChillProof = 2.5f;
        Emit(FxKind.Shatter, e.Pos, default, (int)Mat.Ice);
        Announce(heat ? Combo.ThermalShock : Combo.Shatter, e.Pos);
        return heat ? 3 : 2.5f;
    }

    void TickBreath(PlayerEnt p)
    {
        Cell head = Body.CellAt(Grid, p.Pos - new Vector2(0, 6));
        if (head.Fluid != Fluid.Water || head.Level < 3)
        {
            p.Breath = MathF.Min(1, p.Breath + Dt / BreathRefill);
            return;
        }
        p.Breath = MathF.Max(0, p.Breath - Dt / BreathSeconds);
        if (p.Breath > 0 || _tick % 30 != 0) return;
        Emit(FxKind.Splash, p.Pos - new Vector2(0, 8));
        Hurt(p, 7, DamageType.Kinetic, null, Vector2.Zero);
    }

    void UseFreeze(PlayerEnt p, Weapon w, Vector2 from, Vector2 aim)
    {
        if (!HeatUp(w, from)) return;
        Wear(p, w, Dt);
        TraceHit h = Trace(from, aim, w.Big ? 190 : 130, e => Shootable(e, p));
        for (float d = 0; d <= h.Dist + 3; d += T * 0.5f)
        {
            Vector2 q = from + aim * d;
            int x = (int)(q.X / T), y = (int)(q.Y / T);
            Cell c = Grid.At(x, y);
            if (c.Fire > 0) Grid.SetFire(x, y, 0);
            if (c.Fluid == Fluid.None || !Rng.Chance(0.3f)) continue;
            Grid.SetMat(x, y, c.Fluid == Fluid.Water ? Mat.Ice : Mat.Obsidian);
            h.Pos = q;
            h.Ent = null;
            break;
        }
        Emit(FxKind.Frost, from, h.Pos);
        if (h.Ent == null) return;
        h.Ent.Burn = 0;
        Hurt(h.Ent, Power(p, w) * Dt, DamageType.Cold, p, Vector2.Zero);
        Chill(h.Ent, (w.Big ? 1.1f : 0.75f) * Dt);
    }

    static bool HeatUp(Weapon w)
    {
        if (w.Overheated) return false;
        w.Heat += Dt * (w.Big ? 0.72f : 1.1f);
        w.Overheated = w.Heat >= 1;
        return !w.Overheated;
    }

    bool HeatUp(Weapon w, Vector2 at)
    {
        bool was = w.Overheated, ok = HeatUp(w);
        if (!ok && !was) Emit(FxKind.Steam, at);
        return ok;
    }

    Vector2? FitAt(Vector2 at, Vector2 half)
    {
        for (int r = 0; r <= 4; r++)
        for (int k = 0; k < 8; k++)
        {
            Vector2 p = at + new Vector2((k % 3 - 1) * r * 4, (k / 3 - 2) * r * 4);
            if (r == 0) p = at;
            if (p.X < 8 + half.X || p.X > WidthPx - 8 - half.X || p.Y < 8 + half.Y || p.Y > HeightPx - 8 - half.Y) continue;
            if (!Body.Overlaps(Grid, p, half) && !Gates.Any(g => GateFilter.Overlaps(g, p, half))) return p;
        }
        return null;
    }

    static void Put(Ent e, Vector2 at)
    {
        e.Pos = at;
        if (e is PlayerEnt p)
        {
            p.M.Pos = at;
            p.M.Climb = false;
        }
    }

    /// Trades places, feet to feet. Works on people, animals, crates and anything about to explode.
    public bool SwapPlaces(PlayerEnt p, Ent o, float daze = 0.35f)
    {
        if (p.Dead || o.Dead || o.Kind is EntKind.Boss or EntKind.Bank or EntKind.Flora) return false;
        Vector2? mine = FitAt(new Vector2(o.Pos.X, o.Pos.Y + o.Half.Y - p.Half.Y), p.Half);
        Vector2? theirs = FitAt(new Vector2(p.Pos.X, p.Pos.Y + p.Half.Y - o.Half.Y), o.Half);
        if (mine is not { } a || theirs is not { } b)
        {
            Emit(FxKind.Deflect, o.Pos);
            return false;
        }
        Emit(FxKind.Teleport, p.Pos);
        Emit(FxKind.Teleport, o.Pos);
        Put(p, a);
        Put(o, b);
        if (o is ShotEnt s) (s.Stuck, s.Owner, s.Vel) = (false, p, Vector2.Zero);
        else o.Stun = MathF.Max(o.Stun, daze);
        return true;
    }

    /// Stands a wall of light on the nearest floor below, or in mid-air if there is none.
    void RaiseWall(ShotEnt s, Vector2 at, Vector2 normal)
    {
        int x = Math.Clamp((int)MathF.Floor(at.X / T) + (int)MathF.Round(normal.X), 2, Grid.W - 3), y = (int)MathF.Floor(at.Y / T);
        if (Grid.Solid(x, y)) y--;
        int foot = y;
        for (int k = 0; k < 14 && Grid.Open(x, foot + 1) && !Grid.Rests(x, foot + 1); k++) foot++;
        if (foot - y >= 14) foot = y + WallHeight / 2;
        Ent owner = s.Owner ?? s;
        int height = s.Alt ? WallHeight + 5 : WallHeight;
        float seconds = s.Alt ? WallSeconds * 1.6f : WallSeconds;
        for (int k = 0; k < height; k++)
        {
            int cy = foot - k;
            if (cy < 1 || Grid.At(x, cy).Mat is not (Mat.Empty or Mat.Energy)) break;
            var c = new Vector2((x + 0.5f) * T, (cy + 0.5f) * T);
            if (Ents.Exists(e => !e.Dead && e.Kind is EntKind.Player or EntKind.Creature or EntKind.Boss or EntKind.Bank && e.Overlaps(c, new Vector2(T / 2 + 1)))) continue;
            Grid.SetMat(x, cy, Mat.Energy);
            _walls.RemoveAll(w => w.Index == Grid.Idx(x, cy));
            _walls.Add((Grid.Idx(x, cy), _tick + (int)(seconds * 60), owner));
        }
        Emit(FxKind.Pulse, at, new Vector2(24, 0));
    }

    void TickWalls()
    {
        for (int k = _walls.Count - 1; k >= 0; k--)
        {
            var (i, due, owner) = _walls[k];
            int x = i % Grid.W, y = i / Grid.W;
            if (Grid.At(x, y).Mat != Mat.Energy) _walls.RemoveAt(k);
            else if (_tick >= due)
            {
                Grid.SetMat(x, y, Mat.Empty);
                Emit(FxKind.Deflect, new Vector2((x + 0.5f) * T, (y + 0.5f) * T));
                _walls.RemoveAt(k);
            }
        }
        if (_walls.Count == 0 || _tick % 15 != 0) return;
        foreach (Ent e in Ents.ToArray())
        {
            if (e.Dead || e.Kind is not (EntKind.Player or EntKind.Creature)) continue;
            foreach (var (i, _, owner) in _walls)
            {
                var c = new Vector2((i % Grid.W + 0.5f) * T, (i / Grid.W + 0.5f) * T);
                if (e == owner || !e.Overlaps(c, new Vector2(T / 2 + 2))) continue;
                Hurt(e, 4, DamageType.Energy, owner, new Vector2(MathF.Sign(e.Pos.X - c.X) * 90, 0));
                break;
            }
        }
    }

    bool MineTripped(ShotEnt s) => s.Shot == ShotKind.Mine && s.Age > 0.7f &&
        Ents.Exists(e => !e.Dead && e != s.Owner && e.Kind is EntKind.Player or EntKind.Creature && Vector2.Distance(e.Pos, s.Pos) < 20 + e.Half.X && Sees(s.Pos, e.Pos));

    void LayMine(PlayerEnt p, Vector2 at, Vector2 vel, float dmg, int most)
    {
        var laid = Ents.OfType<ShotEnt>().Where(s => s.Shot == ShotKind.Mine && s.Owner == p && !s.Dead).Concat(_spawned.OfType<ShotEnt>().Where(s => s.Shot == ShotKind.Mine && s.Owner == p)).ToList();
        if (laid.Count >= most) laid.MaxBy(s => s.Age)!.Dead = true;
        Shoot(p, ShotKind.Mine, at, vel, dmg, DamageType.Blast, 90, 620);
    }

    /// Each bounce adds damage, and the disc leans toward anything it can see on the way out.
    void BounceDisc(ShotEnt s, TraceHit hit)
    {
        if (++s.Bounces > MaxBounces)
        {
            s.Dead = true;
            Emit(FxKind.Spark, s.Pos);
            return;
        }
        bool wall = Grid.At(hit.X, hit.Y).Mat == Mat.Energy;
        ChipTile(hit.X, hit.Y, wall ? 0 : s.Damage * 0.4f, s.Type);
        float speed = MathF.Min(560, s.Vel.Length() * (wall ? 1.25f : 1.03f));
        Vector2 dir = Vector2.Normalize(Vector2.Reflect(s.Vel, hit.Normal));
        s.Damage *= wall ? 1.5f : 1.2f;
        s.Pos = hit.Pos + hit.Normal;
        Ent? mark = null;
        float best = 170;
        foreach (Ent e in Ents)
        {
            if (!Shootable(e, s.Owner) || e.Kind is EntKind.Flora or EntKind.Crate) continue;
            Vector2 d = e.Pos - s.Pos;
            float len = d.Length();
            if (len >= best || len < 1 || Vector2.Dot(d / len, dir) < 0.8f || !Sees(s.Pos, e.Pos)) continue;
            best = len;
            mark = e;
        }
        if (mark != null) dir = Vector2.Normalize(mark.Pos - s.Pos);
        s.Vel = dir * speed;
        Emit(FxKind.Spark, s.Pos);
    }

    void BounceGrenade(ShotEnt s, TraceHit hit, Vector2 dir)
    {
        if (hit.Ent is { Burn: > 0 })
        {
            Detonate(s, false, true);
            return;
        }
        if (hit.Ent != null)
        {
            s.Alt = true;
            s.Vel = new Vector2(-dir.X * 45, -60);
            return;
        }
        s.Pos = hit.Pos + hit.Normal * 1.5f;
        s.Vel = Vector2.Reflect(s.Vel, hit.Normal) * 0.45f;
        if (hit.Normal.Y < -0.5f && s.Fuse < 0) s.Fuse = FuseSeconds;
    }
}

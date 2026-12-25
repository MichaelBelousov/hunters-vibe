using System.Numerics;
using Bounty.Core.World;

namespace Bounty.Core.Sim;

[Flags]
public enum Btn : ushort
{
    None = 0, Left = 1, Right = 2, Up = 4, Down = 8, Jump = 16, Dash = 32, FireL = 64, FireR = 128,
    Interact = 256, Detonate = 512, SwapL = 1024, SwapR = 2048, Heal = 4096,
}

public struct InputFrame
{
    public uint Seq;
    public Btn Buttons;
    public ushort Aim;

    public readonly float AimAngle => Aim * (MathF.Tau / 65536f);
    public readonly Vector2 AimDir => new(MathF.Cos(AimAngle), MathF.Sin(AimAngle));
    public static ushort PackAngle(float a) => (ushort)(int)MathF.Round((a / MathF.Tau - MathF.Floor(a / MathF.Tau)) * 65536f);
}

[Flags]
public enum Hit { None = 0, Floor = 1, Ceiling = 2, Left = 4, Right = 8, Wall = Left | Right }

public readonly struct GateFilter
{
    public readonly IReadOnlyList<Gate> Gates;
    readonly int _abilities;
    readonly bool _dashing;

    public GateFilter(IReadOnlyList<Gate> gates, int abilities, bool dashing)
    {
        Gates = gates;
        _abilities = abilities;
        _dashing = dashing;
    }

    public static readonly GateFilter Closed = new(Array.Empty<Gate>(), 0, false);

    bool Open(Gate g) => (_abilities & (1 << (int)g.Ability)) != 0 && (g.Ability != Ability.PhaseDash || _dashing);

    public static bool Overlaps(Gate g, Vector2 p, Vector2 half) =>
        p.X + half.X > g.X0 && p.X - half.X < g.X1 && p.Y + half.Y > g.Y0 && p.Y - half.Y < g.Y1;

    public bool Blocks(Vector2 from, Vector2 to, Vector2 half) => Blocks(from, to, half, out _);

    public bool Blocks(Vector2 from, Vector2 to, Vector2 half, out Gate by)
    {
        foreach (Gate g in Gates)
        {
            by = g;
            if (!Open(g) && Overlaps(g, to, half) && !Overlaps(g, from, half)) return true;
        }
        by = default;
        return false;
    }
}

public static class Body
{
    const float T = TileGrid.Tile, Eps = 0.01f;

    static int Floor(float v) => (int)MathF.Floor(v / T);

    public static bool Overlaps(TileGrid g, Vector2 p, Vector2 h)
    {
        int x0 = Floor(p.X - h.X), x1 = Floor(p.X + h.X - Eps), y0 = Floor(p.Y - h.Y), y1 = Floor(p.Y + h.Y - Eps);
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
            if (Mats.Has(g.MatClamped(x, y), MatFlags.Solid)) return true;
        return false;
    }

    /// Moves an axis-aligned box, stepping over single-tile ledges and following single-tile drops while grounded.
    public static Hit Move(TileGrid g, ref Vector2 pos, ref Vector2 vel, Vector2 half, float dt, bool grounded, bool drop, in GateFilter gates)
    {
        Hit hit = Hit.None;
        float dx = Math.Clamp(vel.X * dt, -T + 1, T - 1), dy = Math.Clamp(vel.Y * dt, -T + 1, T - 1);
        var next = new Vector2(pos.X + dx, pos.Y);
        if (dx != 0)
        {
            bool gate = gates.Blocks(pos, next, half);
            if (!gate && !Overlaps(g, next, half)) pos = next;
            else
            {
                float feet = pos.Y + half.Y;
                float up = (MathF.Ceiling(feet / T) - 1) * T;
                var stepped = new Vector2(next.X, up - half.Y);
                if (!gate && grounded && !Overlaps(g, stepped, half)) pos = stepped;
                else
                {
                    if (!gate)
                    {
                        float edge = dx > 0 ? Floor(next.X + half.X - Eps) * T - half.X : (Floor(next.X - half.X) + 1) * T + half.X;
                        if (MathF.Abs(edge - pos.X) <= MathF.Abs(dx) + Eps) pos.X = edge;
                    }
                    hit |= dx > 0 ? Hit.Right : Hit.Left;
                    vel.X = 0;
                }
            }
        }

        if (grounded && vel.Y >= 0 && !drop && !Lands(g, pos, half, T * 0.5f, out _) && Lands(g, pos, half, T + 1, out float low))
        {
            pos.Y = low - half.Y;
            vel.Y = 0;
            return hit | Hit.Floor;
        }

        if (gates.Blocks(pos, new Vector2(pos.X, pos.Y + dy), half, out Gate shut))
        {
            pos.Y = dy > 0 ? shut.Y0 - half.Y : shut.Y1 + half.Y;
            vel.Y = 0;
            return hit | (dy > 0 ? Hit.Floor : Hit.Ceiling);
        }
        if (dy >= 0)
        {
            if (!drop && Lands(g, pos, half, dy + Eps, out float top) || drop && LandsSolid(g, pos, half, dy + Eps, out top))
            {
                pos.Y = top - half.Y;
                vel.Y = 0;
                hit |= Hit.Floor;
            }
            else pos.Y += dy;
        }
        else
        {
            next = new Vector2(pos.X, pos.Y + dy);
            if (Overlaps(g, next, half))
            {
                pos.Y = (Floor(next.Y - half.Y) + 1) * T + half.Y;
                vel.Y = 0;
                hit |= Hit.Ceiling;
            }
            else pos = next;
        }
        return hit;
    }

    static bool LandsSolid(TileGrid g, Vector2 p, Vector2 h, float reach, out float top) => Scan(g, p, h, reach, false, out top);
    static bool Lands(TileGrid g, Vector2 p, Vector2 h, float reach, out float top) => Scan(g, p, h, reach, true, out top);

    static bool Scan(TileGrid g, Vector2 p, Vector2 h, float reach, bool rest, out float top)
    {
        float feet = p.Y + h.Y;
        int x0 = Floor(p.X - h.X), x1 = Floor(p.X + h.X - Eps);
        for (int y = (int)MathF.Ceiling((feet - Eps * 2) / T); y * T <= feet + reach; y++)
        for (int x = x0; x <= x1; x++)
        {
            if (!Mats.Has(g.MatClamped(x, y), MatFlags.Solid) && !(rest && g.Rests(x, y))) continue;
            top = y * T;
            return true;
        }
        top = 0;
        return false;
    }

    public static Cell CellAt(TileGrid g, Vector2 p) => g.At(Floor(p.X), Floor(p.Y));
}

public struct MoveState
{
    public Vector2 Pos, Vel, DashDir;
    public float Coyote, Buffer, DashTime, DashCool, DropTime;
    public sbyte Face, Wall, Kicked;
    public byte AirJumps;
    public bool Ground, Climb;
    public Btn Prev;

    public readonly bool Dashing => DashTime > 0;
}

/// Player locomotion. Kicking off a wall carries you away from it, and the same wall cannot be kicked twice before
/// touching the ground or another one, so only narrow shafts can be climbed that way. Runs identically on the server and
/// in client prediction, so it may only depend on its arguments.
public static class PlayerMove
{
    public static readonly Vector2 Half = new(5, 10);
    public const float Dt = 1f / 60f, Speed = 112, JumpVel = 290, Gravity = 900, MaxFall = 340, DashSpeed = 400, DashLength = 0.17f, ClimbUp = 100, ClimbDown = 135;

    public static bool Has(int abilities, Ability a) => (abilities & (1 << (int)a)) != 0;

    public static void Step(ref MoveState s, in InputFrame input, TileGrid g, IReadOnlyList<Gate> gates, int abilities)
    {
        Btn b = input.Buttons, pressed = b & ~s.Prev;
        s.Prev = b;
        float dir = ((b & Btn.Right) != 0 ? 1 : 0) - ((b & Btn.Left) != 0 ? 1 : 0);
        if (dir != 0) s.Face = (sbyte)dir;

        Cell mid = Body.CellAt(g, s.Pos);
        bool wet = mid.Fluid != Fluid.None && mid.Level >= 3;
        bool ice = s.Ground && Mats.Has(Body.CellAt(g, s.Pos + new Vector2(0, Half.Y + 3)).Mat, MatFlags.Slippery);

        s.Coyote = s.Ground ? 0.09f : MathF.Max(0, s.Coyote - Dt);
        s.Buffer = (pressed & Btn.Jump) != 0 ? 0.12f : MathF.Max(0, s.Buffer - Dt);
        s.DashCool = MathF.Max(0, s.DashCool - Dt);
        s.DropTime = MathF.Max(0, s.DropTime - Dt);
        if (s.Ground || s.Climb || wet) s.Kicked = 0;
        if (s.Ground && Has(abilities, Ability.GravBoots)) s.AirJumps = 1;

        if ((pressed & Btn.Dash) != 0 && s.DashCool <= 0 && Has(abilities, Ability.PhaseDash))
        {
            float vy = ((b & Btn.Down) != 0 ? 1 : 0) - ((b & Btn.Up) != 0 ? 1 : 0);
            var d = new Vector2(dir, vy);
            s.DashDir = d == Vector2.Zero ? new Vector2(s.Face == 0 ? 1 : s.Face, 0) : Vector2.Normalize(d);
            s.DashTime = DashLength;
            s.DashCool = 0.55f;
        }

        if (s.DashTime > 0) s.Climb = false;
        else if (Climb(ref s, b, pressed, dir, g, gates, abilities)) return;

        if (s.DashTime > 0)
        {
            s.DashTime -= Dt;
            s.Vel = s.DashDir * DashSpeed;
            if (s.DashTime <= 0) s.Vel *= 0.4f;
        }
        else
        {
            float target = dir * Speed * (wet ? 0.7f : 1f);
            bool fast = MathF.Abs(s.Vel.X) > Speed * 1.05f && MathF.Sign(s.Vel.X) == MathF.Sign(target == 0 ? s.Vel.X : target);
            float accel = ice ? 160 : s.Ground ? 1300 : fast ? 260 : 850;
            s.Vel.X = Approach(s.Vel.X, target, accel * Dt);

            if ((b & Btn.Down) != 0 && (pressed & Btn.Jump) != 0)
            {
                s.DropTime = 0.16f;
                s.Buffer = 0;
            }
            else if (s.Buffer > 0)
            {
                if (s.Coyote > 0)
                {
                    s.Vel.Y = -JumpVel;
                    s.Buffer = s.Coyote = 0;
                }
                else if (s.Wall != 0 && s.Wall != s.Kicked)
                {
                    s.Vel = new Vector2(-s.Wall * 210, -JumpVel * 0.6f);
                    s.Kicked = s.Wall;
                    s.Buffer = 0;
                }
                else if (s.AirJumps > 0 && !wet)
                {
                    s.AirJumps--;
                    s.Vel.Y = -JumpVel;
                    s.Buffer = 0;
                }
            }

            if (wet)
            {
                if ((b & (Btn.Jump | Btn.Down)) == Btn.Jump) s.Vel.Y = Approach(s.Vel.Y, -135, 900 * Dt);
                else s.Vel.Y = Approach(s.Vel.Y, (b & Btn.Down) != 0 ? 110 : 45, 500 * Dt);
            }
            else
            {
                float grav = s.Vel.Y < 0 && (b & Btn.Jump) == 0 ? Gravity * 1.9f : Gravity;
                s.Vel.Y = MathF.Min(MaxFall, s.Vel.Y + grav * Dt);
                if (s.Wall != 0 && dir == s.Wall && s.Vel.Y > 60) s.Vel.Y = 60;
            }
        }

        bool rising = s.Vel.Y < 0;
        Hit hit = Body.Move(g, ref s.Pos, ref s.Vel, Half, Dt, s.Ground && !rising, s.DropTime > 0 || (wet && (b & Btn.Down) != 0),
            new GateFilter(gates, abilities, s.DashTime > 0));
        s.Ground = (hit & Hit.Floor) != 0;
        s.Wall = 0;
        if (!s.Ground)
        {
            if (Body.Overlaps(g, s.Pos + new Vector2(1.5f, 0), Half)) s.Wall = 1;
            else if (Body.Overlaps(g, s.Pos - new Vector2(1.5f, 0), Half)) s.Wall = -1;
        }
    }

    static bool Rung(TileGrid g, Vector2 p) => g.MatClamped((int)MathF.Floor(p.X / TileGrid.Tile), (int)MathF.Floor(p.Y / TileGrid.Tile)) == Mat.Ladder;

    /// Up or down takes hold of a ladder, jump lets go of it. Returns true if the ladder handled this step.
    static bool Climb(ref MoveState s, Btn b, Btn pressed, float dir, TileGrid g, IReadOnlyList<Gate> gates, int abilities)
    {
        bool up = (b & Btn.Up) != 0, down = (b & Btn.Down) != 0;
        Vector2 feet = s.Pos + new Vector2(0, Half.Y - 1), under = s.Pos + new Vector2(0, Half.Y + 2);
        bool on = Rung(g, s.Pos) || Rung(g, feet), below = Rung(g, under);
        if (s.Climb) s.Climb = on || (down && below);
        else s.Climb = s.DropTime <= 0 && ((up && on) || (down && below)) && (pressed & Btn.Jump) == 0;
        if (!s.Climb) return false;

        s.Coyote = s.Buffer = 0;
        s.Wall = 0;
        if (Has(abilities, Ability.GravBoots)) s.AirJumps = 1;
        if ((pressed & Btn.Jump) != 0)
        {
            s.Climb = false;
            s.DropTime = 0.2f;
            s.Vel = new Vector2(dir * Speed, down ? 60 : -JumpVel);
            return false;
        }

        const int T = TileGrid.Tile;
        Vector2 hold = Rung(g, s.Pos) ? s.Pos : Rung(g, feet) ? feet : under;
        float middle = MathF.Floor(hold.X / T) * T + (Rung(g, hold - new Vector2(T, 0)) ? 0 : T);
        s.Vel.X = dir != 0 && up == down ? dir * 60 : Math.Clamp((middle - s.Pos.X) / Dt, -90, 90);
        s.Vel.Y = up == down ? 0 : up ? -ClimbUp : ClimbDown;
        Hit hit = Body.Move(g, ref s.Pos, ref s.Vel, Half, Dt, false, true, new GateFilter(gates, abilities, false));
        s.Ground = (hit & Hit.Floor) != 0;
        if (s.Ground || !(Rung(g, s.Pos) || Rung(g, s.Pos + new Vector2(0, Half.Y - 1)))) s.Climb = false;
        return true;
    }

    public static float Approach(float v, float target, float step) =>
        v < target ? MathF.Min(target, v + step) : MathF.Max(target, v - step);
}

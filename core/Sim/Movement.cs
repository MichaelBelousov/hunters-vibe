using System.Numerics;
using Bounty.Core.Native;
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

/// Moves boxes through the tile grid. Implemented in sim/src/body.zig.
public static class Body
{
    static int Floor(float v) => (int)MathF.Floor(v / TileGrid.Tile);

    public static bool Overlaps(TileGrid g, Vector2 p, Vector2 h) => SimLib.Overlaps(g, p, h);

    /// Moves an axis-aligned box, stepping over single-tile ledges and following single-tile drops while grounded.
    public static Hit Move(TileGrid g, ref Vector2 pos, ref Vector2 vel, Vector2 half, float dt, bool grounded, bool drop) =>
        SimLib.Move(g, ref pos, ref vel, half, dt, grounded, drop);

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

/// Player locomotion, on the server and in client prediction. Implemented in sim/src/player.zig.
public static class PlayerMove
{
    public static readonly Vector2 Half = new(5, 10);
    public const float Dt = 1f / 60f;

    public static bool Has(int abilities, Ability a) => (abilities & (1 << (int)a)) != 0;

    public static void Step(ref MoveState s, in InputFrame input, TileGrid g, IReadOnlyList<Gate> gates, int abilities) =>
        SimLib.PlayerStep(ref s, input, g, gates, abilities);

    public static float Approach(float v, float target, float step) =>
        v < target ? MathF.Min(target, v + step) : MathF.Max(target, v - step);
}

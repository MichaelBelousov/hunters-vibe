using System.Numerics;
using Bounty.Core.Native;
using Bounty.Core.World;

namespace Bounty.Core.Sim;

[Flags]
public enum Btn : ushort
{
    None = 0, Left = 1, Right = 2, Up = 4, Down = 8, Jump = 16, Dash = 32, FireL = 64, FireR = 128,
    Interact = 256, Detonate = 512, Heal = 4096,
}

public struct InputFrame
{
    public uint Seq;
    public Btn Buttons;
    public ushort Aim;

    public static ushort PackAngle(float a) => (ushort)(int)MathF.Round((a / MathF.Tau - MathF.Floor(a / MathF.Tau)) * 65536f);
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

/// Player locomotion for client prediction. Implemented in sim/src/player.zig.
public static class PlayerMove
{
    public const float Dt = 1f / 60f;

    public static bool Has(int abilities, Ability a) => (abilities & (1 << (int)a)) != 0;

    public static void Step(ref MoveState s, in InputFrame input, TileGrid g, IReadOnlyList<Gate> gates, int abilities) =>
        SimLib.PlayerStep(ref s, input, g, gates, abilities);
}

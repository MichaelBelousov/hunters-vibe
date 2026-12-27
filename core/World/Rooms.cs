using System.Numerics;

namespace Bounty.Core.World;

/// Everything that opens a door: worn abilities, one keycard per ring, the world's generator, and clearance, which everyone has
/// but those shut in by a lockdown.
public enum Ability : byte { None, PhaseDash, RocketJump, PowerJump, Jetpack, ThermalShell, RedKey, GreenKey, WhiteKey, CorePower, Clearance }
public enum RoomKind : byte { Normal, Portal, Vault, Cache, Core, Generator, Security, Gate }
public enum Theme : byte { Cavern, Fungal, Flooded, Ice, Magma, Base, UnoxVein }
public enum Side : byte { Left, Right, Up, Down }

public readonly record struct Gate(Ability Ability, float X0, float Y0, float X1, float Y1)
{
    public bool Overlaps(Vector2 p, Vector2 half) => p.X + half.X > X0 && p.X - half.X < X1 && p.Y + half.Y > Y0 && p.Y - half.Y < Y1;
}

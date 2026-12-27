using System.Numerics;

namespace Bounty.Core.Sim;

public enum EntKind : byte { Player, Creature, Shot, Pickup, Flora, Crate, Lamp, Terminal, Portal, Boss, Bank, Generator, Lock }
/// A spent one was used not long ago, but the world on the other side is gone.
public enum PortalState : byte { Off, Searching, Open, Used, Spent }
public enum ShotKind : byte { Bullet, Pellet, Missile, Bomb, Napalm, IceShard, Bolt, Orb, Ember, Seeker, Flame, Grenade, Swap, Disc, WallSeed, Mine, Shard }
public enum PickupKind : byte { Weapon, Ability, Ingredient, Module, Medkit, Part }

[Flags]
public enum EntFlags : ushort { None = 0, Left = 1, Burning = 2, Wet = 4, Stunned = 8, Hidden = 16, Elite = 32, Ground = 64, Act = 128, Frozen = 256, Fed = 512, Jet = 1024 }

public enum AiState : byte { Idle, Chase, Windup, Attack, Recover }

public sealed record Weapon(WeaponType Type, int Level, float Condition)
{
    public WeaponInfo Info => WeaponInfo.Of(Type);
    public bool Big => Info.Hands == 2;
}

public enum BossMove : byte { Dormant, Idle, Fan, Floor, Beam, Seekers, Drones }

public enum FxKind : byte
{
    Muzzle, Tracer, Arc, Beam, Slash, Explosion, Fireball, Spark, Blood, Death, Steam, Pulse, Splash, Shatter, Number, Warn, Teleport, Dust, Deflect, Heal, Frost, Combo, Thrust, Scan
}

public readonly record struct Fx(FxKind Kind, Vector2 A, Vector2 B, byte P);

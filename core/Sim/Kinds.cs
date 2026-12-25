using System.Numerics;

namespace Bounty.Core.Sim;

public enum EntKind : byte { Player, Creature, Shot, Pickup, Flora, Crate, Lamp, Terminal, Portal, Boss, Bank, Generator }
public enum PortalState : byte { Off, Searching, Open }
public enum ShotKind : byte { Bullet, Pellet, Missile, Bomb, Napalm, IceShard, Bolt, Orb, Ember, Seeker, Flame, Grenade, Swap, Disc, WallSeed, Mine }
public enum PickupKind : byte { Weapon, Ability, Ingredient, Module, Medkit }

[Flags]
public enum EntFlags : ushort { None = 0, Left = 1, Burning = 2, Wet = 4, Stunned = 8, Hidden = 16, Elite = 32, Ground = 64, Act = 128, Frozen = 256 }

public enum AiState : byte { Idle, Chase, Windup, Attack, Recover }

public sealed class Weapon
{
    public WeaponType Type;
    public int Level = 1;
    public int Mag;
    /// 1 is new, 0 is broken.
    public float Condition = 1;
    public float Reload, Cooldown, Heat, Hold, Spin, Focus;
    public bool Overheated, Held;
    public ushort FocusId;

    public WeaponInfo Info => WeaponInfo.Of(Type);
    public WeaponType Kind => WeaponInfo.Kind(Type);
    public bool Big => Info.Hands == 2;
    public Weapon(WeaponType t, int level = 1) { Type = t; Level = level; Mag = Info.Mag; }
}

public enum BossMove : byte { Dormant, Idle, Fan, Floor, Beam, Seekers, Drones }

public enum FxKind : byte
{
    Muzzle, Tracer, Arc, Beam, Slash, Explosion, Fireball, Spark, Blood, Death, Steam, Pulse, Splash, Shatter, Number, Warn, Teleport, Dust, Deflect, Heal, Frost, Combo
}

public readonly record struct Fx(FxKind Kind, Vector2 A, Vector2 B, byte P);

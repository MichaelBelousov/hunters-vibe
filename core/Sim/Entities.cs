using System.Numerics;
using Bounty.Core.World;

namespace Bounty.Core.Sim;

public enum EntKind : byte { Player, Creature, Shot, Pickup, Flora, Crate, Lamp, Terminal, Portal, Boss, Bank }
public enum ShotKind : byte { Bullet, Pellet, Missile, Bomb, Napalm, IceShard, Bolt, Orb, Ember, Seeker }
public enum PickupKind : byte { Weapon, Ability, Ingredient, Module, Medkit }

[Flags]
public enum EntFlags : byte { None = 0, Left = 1, Burning = 2, Wet = 4, Stunned = 8, Hidden = 16, Elite = 32, Ground = 64, Act = 128 }

public enum AiState : byte { Idle, Chase, Windup, Attack, Recover }

public class Ent
{
    public ushort Id;
    public EntKind Kind;
    public byte Sub;
    public Vector2 Pos, Vel, Half = new(4, 4);
    public float Hp = 1, MaxHp = 1, Angle;
    public bool Dead, Left, Elite, Ground;
    public float Burn, Wet, Stun, Invuln, Age;

    public bool Overlaps(Vector2 p, Vector2 h) =>
        MathF.Abs(p.X - Pos.X) < h.X + Half.X && MathF.Abs(p.Y - Pos.Y) < h.Y + Half.Y;

    public virtual byte Anim => 0;
    public virtual byte A => 0;
    public virtual byte B => 0;

    public virtual EntFlags Flags =>
        (Left ? EntFlags.Left : 0) | (Burn > 0 ? EntFlags.Burning : 0) | (Wet > 0 ? EntFlags.Wet : 0) |
        (Stun > 0 ? EntFlags.Stunned : 0) | (Elite ? EntFlags.Elite : 0) | (Ground ? EntFlags.Ground : 0);
}

public sealed class Weapon
{
    public WeaponType Type;
    public int Level = 1;
    public int Mag;
    public float Reload, Cooldown, Heat, Hold, Spin, Focus;
    public bool Overheated, Held;
    public ushort FocusId;

    public WeaponInfo Info => WeaponInfo.Of(Type);
    public Weapon(WeaponType t, int level = 1) { Type = t; Level = level; Mag = Info.Mag; }
}

public sealed class PlayerEnt : Ent
{
    public MoveState M;
    public int Session;
    public int Abilities;
    public readonly List<Weapon> Weapons = new();
    public int L, R = -1;
    public readonly int[] Ingredients = new int[(int)Ingredient.Count];
    public readonly int[] Modules = new int[(int)Module.Count];
    public int Kills;
    public bool Scoped;
    public float FireAnim, LoadFactor = 1;
    public Ent? LastHitBy;

    public Weapon? Left_ => L >= 0 && L < Weapons.Count ? Weapons[L] : null;
    public Weapon? Right_ => R >= 0 && R < Weapons.Count ? Weapons[R] : null;
    public int Bounty => 1 + Kills * 2 + System.Numerics.BitOperations.PopCount((uint)Abilities);
    public bool Has(Ability a) => PlayerMove.Has(Abilities, a);

    public override byte Anim => (byte)(M.Dashing ? 3 : !Ground ? (M.Wall != 0 ? 4 : 2) : MathF.Abs(Vel.X) > 12 ? 1 : 0);
    public override byte A => (byte)(Left_?.Type ?? WeaponType.None);
    public override byte B => (byte)(Right_?.Type ?? WeaponType.None);
    public override EntFlags Flags => base.Flags | (FireAnim > 0 ? EntFlags.Act : 0);
}

public sealed class CreatureEnt : Ent
{
    public AiState State;
    public float T, HitCool, Provoked, Reveal;
    public Ent? Target;
    public Vector2 Home;
    public bool Hidden, Jumped;
    public int Shots;

    public Species Species => (Species)Sub;
    public SpeciesInfo Info => SpeciesInfo.Of(Species);
    public override byte Anim => (byte)State;
    public override EntFlags Flags => base.Flags | (Hidden ? EntFlags.Hidden : 0);
}

public sealed class ShotEnt : Ent
{
    public Ent? Owner;
    public float Damage, Life = 2, Gravity;
    public DamageType Type;
    public bool Stuck, Alt;
    public Ent? Target;
    public ShotKind Shot => (ShotKind)Sub;
    public override byte Anim => (byte)(Stuck ? 1 : 0);
}

public sealed class PickupEnt : Ent
{
    public PickupKind What => (PickupKind)Sub;
    public byte Item;
    public int Count = 1, Level = 1;
    public bool Floating;
    public override byte A => Item;
    public override byte B => (byte)Math.Min(255, What == PickupKind.Weapon ? Level : Count);
}

public sealed class PropEnt : Ent
{
    public int Tally;
    public override byte A => (byte)(Tally & 255);
    public override byte B => (byte)(Tally >> 8);
}

public enum BossMove : byte { Dormant, Idle, Fan, Floor, Beam, Seekers, Drones }

public sealed class BossEnt : Ent
{
    public BossMove Move;
    public int Phase = 1, Step;
    public float T;
    public bool Open;
    public override byte Anim => (byte)Move;
    public override byte A => (byte)Phase;
    public override byte B => (byte)((Open ? 1 : 0) | (Step & 1) << 1 | (T < 1f ? 4 : 0));
}

public enum FxKind : byte
{
    Muzzle, Tracer, Arc, Beam, Slash, Explosion, Fireball, Spark, Blood, Death, Steam, Pulse, Splash, Shatter, Number, Warn, Teleport, Dust, Deflect, Heal
}

public readonly record struct Fx(FxKind Kind, Vector2 A, Vector2 B, byte P);

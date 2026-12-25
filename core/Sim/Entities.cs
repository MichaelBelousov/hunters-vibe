using System.Numerics;
using Bounty.Core.World;

namespace Bounty.Core.Sim;

public enum EntKind : byte { Player, Creature, Shot, Pickup, Flora, Crate, Lamp, Terminal, Portal, Boss, Bank, Generator }
public enum PortalState : byte { Off, Searching, Open }
public enum ShotKind : byte { Bullet, Pellet, Missile, Bomb, Napalm, IceShard, Bolt, Orb, Ember, Seeker, Flame, Grenade, Swap, Disc, WallSeed, Mine }
public enum PickupKind : byte { Weapon, Ability, Ingredient, Module, Medkit }

[Flags]
public enum EntFlags : ushort { None = 0, Left = 1, Burning = 2, Wet = 4, Stunned = 8, Hidden = 16, Elite = 32, Ground = 64, Act = 128, Frozen = 256 }

public enum AiState : byte { Idle, Chase, Windup, Attack, Recover }

public class Ent
{
    public ushort Id;
    public EntKind Kind;
    public byte Sub;
    public Vector2 Pos, Vel, Half = new(4, 4);
    public float Hp = 1, MaxHp = 1, Angle;
    public bool Dead, Left, Elite, Ground;
    public float Burn, Wet, Stun, Invuln, Age, Chill, Frozen, ChillProof;

    public bool Overlaps(Vector2 p, Vector2 h) =>
        MathF.Abs(p.X - Pos.X) < h.X + Half.X && MathF.Abs(p.Y - Pos.Y) < h.Y + Half.Y;

    public virtual byte Anim => 0;
    public virtual byte A => 0;
    public virtual byte B => 0;

    public virtual EntFlags Flags =>
        (Left ? EntFlags.Left : 0) | (Burn > 0 ? EntFlags.Burning : 0) | (Wet > 0 ? EntFlags.Wet : 0) |
        (Stun > 0 ? EntFlags.Stunned : 0) | (Elite ? EntFlags.Elite : 0) | (Ground ? EntFlags.Ground : 0) |
        (Frozen > 0 ? EntFlags.Frozen : 0);
}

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

public sealed class PlayerEnt : Ent
{
    public MoveState M;
    public int Session;
    public readonly Inventory Bag = new();

    /// Derived from the bag by Refresh: open-door bits, worn module counts and weapons in the order they were found.
    public int Abilities;
    public readonly int[] Modules = new int[(int)Module.Count];
    public readonly List<Weapon> Weapons = new();
    /// Whether the generator of the world this player is in runs.
    public bool CorePower;
    public int Kills;
    public bool Scoped;
    public float Breath = 1;
    public float FireAnim, LoadFactor = 1;
    public Ent? LastHitBy;

    public Weapon? Left_ => Bag.Hand(0);
    public Weapon? Right_ => Bag.Hand(1);
    public int Bounty => 1 + Kills * 2 + System.Numerics.BitOperations.PopCount((uint)Abilities & 0b1110);
    public bool Has(Ability a) => PlayerMove.Has(Abilities, a);

    public void Refresh()
    {
        Abilities = CorePower ? 1 << (int)Ability.CorePower : 0;
        for (int a = 1; a <= (int)Ability.WhiteKey; a++)
            if (a >= (int)Ability.RedKey ? Bag.Carries(PickupKind.Ability, a) : Bag.Worn(PickupKind.Ability, a) > 0) Abilities |= 1 << a;
        for (int m = 0; m < Modules.Length; m++) Modules[m] = Bag.Worn(PickupKind.Module, m);
        Weapons.Clear();
        Weapons.AddRange(Bag.Items.Where(i => i.Weapon != null).Select(i => i.Weapon!));
        MaxHp = 100 + 20 * Modules[(int)Module.Vital];
        Hp = MathF.Min(Hp, MaxHp);
    }

    public int Give(PickupKind kind, int sub, int count = 1, int level = 1, float condition = 1)
    {
        int left = Bag.Add(kind, sub, count, level, condition);
        Refresh();
        return left;
    }

    public override byte Anim => (byte)(M.Dashing ? 3 : M.Climb ? 5 : !Ground ? (M.Wall != 0 ? 4 : 2) : MathF.Abs(Vel.X) > 12 ? 1 : 0);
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
    /// Seconds left once lit, negative while unlit.
    public float Fuse = -1;
    public int Bounces;
    public Ent? Target;
    public ShotKind Shot => (ShotKind)Sub;
    public override byte Anim => (byte)(Stuck || Fuse >= 0 ? 1 : 0);
}

public sealed class PickupEnt : Ent
{
    public PickupKind What => (PickupKind)Sub;
    public byte Item;
    public int Count = 1, Level = 1;
    public bool Floating;
    /// Whoever put this down has to step away before it is collected again.
    public Ent? DroppedBy;
    public float Condition = 1;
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
    Muzzle, Tracer, Arc, Beam, Slash, Explosion, Fireball, Spark, Blood, Death, Steam, Pulse, Splash, Shatter, Number, Warn, Teleport, Dust, Deflect, Heal, Frost, Combo
}

public readonly record struct Fx(FxKind Kind, Vector2 A, Vector2 B, byte P);

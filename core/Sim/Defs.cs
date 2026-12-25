using Bounty.Core.Native;
using Bounty.Core.World;

namespace Bounty.Core.Sim;

public enum DamageType : byte { Kinetic, Blade, Energy, Shock, Fire, Blast, Cold, Count }

public enum WeaponType : byte
{
    None, Sidearm, MachineGun, Shotgun, Sniper, Laser, Lightning, Saber, Halberd, Nunchuks, Missiles, Bombs, Napalm,
    FreezeRay, FlameThrower, Grenades, Swapper, Ricochet, WallGun, Mines,
    Smg, SawnOff, HandCannon, LaserPistol, ShockPistol, MicroSeekers, NapalmPistol, FrostPistol, Torch, GrenadePistol,
    SwapCannon, DiscCannon, Rampart, MineLauncher, BombLauncher, Radar, Count
}

public enum Module : byte { Vital, Overclock, Capacitor, Plating, Servo, Loader, Count }
public enum Ingredient : byte { Biomass, Chitin, Volatile, Crystal, Circuit, Count }
public enum Flora : byte { GlowCap, FireBulb, FrostLily, ShardBloom, Bladder, Count }

/// Words for a weapon, and its numbers from sim/src/defs.zig. Mag 0 means it runs on heat or needs no ammo. A Life of 0 never
/// wears out.
public sealed record WeaponInfo(string Name, string Hint, int Hands, int Mag, float Life, WeaponType Base)
{
    static readonly (string Name, string Hint)[] Words =
    {
        ("EMPTY", ""),
        ("SIDEARM", "reliable, never lost"),
        ("MACHINE GUN", "chews through glass and bombs"),
        ("SHOTGUN", "recoil pushes you around"),
        ("SNIPER", "pierces everything / alt: scope"),
        ("LASER", "burns hotter over time, melts ice, bounces off crystal"),
        ("LIGHTNING GUN", "chains, electrifies water and metal"),
        ("ENERGY SABER", "deflects shots"),
        ("ENERGY HALBERD", "wide sweep / alt: lunge"),
        ("ARC NUNCHUKS", "spin up, stuns, deflects shots"),
        ("SEEKERS", "home in on heat"),
        ("REMOTE BOMBS", "tap: throw, hold: detonate"),
        ("NAPALM LAUNCHER", "sets the room on fire / alt: airburst"),
        ("FREEZE RAY", "freezes bodies and water. blades, blasts and flame break the ice for huge damage"),
        ("FLAMETHROWER", "sets everything alight, cooks off explosives, cracks frozen targets"),
        ("GRENADE LOBBER", "bounces, then blows half a second after touching the ground"),
        ("SWAP GUN", "trade places with whatever it hits, even a live grenade"),
        ("RICOCHET", "bounces around the room and hits harder every time"),
        ("WALL PROJECTOR", "raises a wall that blocks, burns, reflects beams and carries lightning"),
        ("MINE LAYER", "sticks anywhere and waits for company / F: detonate"),
        ("SMG", "a small machine gun, less punch"),
        ("SAWN-OFF", "two wide blasts, then a long reload"),
        ("HAND CANNON", "pierces everything, no scope"),
        ("LASER PISTOL", "a short-lived beam that overheats fast"),
        ("SHOCK PISTOL", "jumps once. sets off mines, bombs, water and energy walls"),
        ("MICRO SEEKERS", "home in on heat"),
        ("FLARE PISTOL", "one small splash of napalm"),
        ("FROST PISTOL", "freezes slowly at short range. pair it with a blade"),
        ("HAND TORCH", "a short flame. lights fuses, cracks ice"),
        ("GRENADE PISTOL", "bounces, then blows half a second after touching the ground"),
        ("SWAP CANNON", "swaps from across the room and leaves them stunned"),
        ("DISC CANNON", "three bouncing discs at once"),
        ("RAMPART", "taller walls that last longer"),
        ("MINE LAUNCHER", "throws three mines at a time / F: detonate"),
        ("BOMB LAUNCHER", "tap: launch far, hold: detonate"),
        ("RADAR", "while held, the map shows hunters and the unoxcyte up to 2 rooms away"),
    };

    static readonly WeaponInfo[] Table = Words.Select((w, i) =>
    {
        SimLib.WeaponRow n = SimLib.Weapon(i);
        return new WeaponInfo(w.Name, w.Hint, n.Hands, n.Mag, n.Life, n.Base);
    }).ToArray();

    /// Weapons limited by heat instead of ammunition.
    public static bool Heats(WeaponType t) => Kind(t) is WeaponType.Laser or WeaponType.FreezeRay;
    /// The weapon whose behaviour this one shares.
    public static WeaponType Kind(WeaponType t) => Of(t).Base is var b && b != WeaponType.None ? b : t;
    public static WeaponInfo Of(WeaponType t) => Table[(int)t];
}

public enum Species : byte
{
    Skitter, Bulwark, VoltJelly, Burrower, Emberback, Rimewing, Stalker, Sentry, Mosshorn, Eel, Phage, Unoxcyte, Count
}

public sealed record SpeciesInfo(string Name, bool Flies, float HalfW, float HalfH)
{
    static readonly string[] Names = { "SKITTER", "BULWARK", "VOLTJELLY", "BURROWER", "EMBERBACK", "RIMEWING", "STALKER", "SENTRY", "MOSSHORN", "SHOAL EEL", "PHAGE", "UNOXCYTE" };

    static readonly SpeciesInfo[] Table = Names.Select((name, i) =>
    {
        SimLib.SpeciesRow n = SimLib.Creature(i);
        return new SpeciesInfo(name, n.Flies, n.HalfW, n.HalfH);
    }).ToArray();

    public static SpeciesInfo Of(Species s) => Table[(int)s];
}

/// In the order of the recipes in sim/src/defs.zig.
public sealed record Recipe(string Name, (Ingredient Item, int Count)[] Cost)
{
    static readonly string[] Names = { "MEDKIT", "REPAIR HELD WEAPON", "UPGRADE LEFT", "UPGRADE RIGHT", "CHEST PLATE", "OVERCLOCK COIL", "CAPACITOR PACK" };

    public static readonly Recipe[] All = Names.Select((name, i) =>
    {
        SimLib.RecipeRow n = SimLib.Recipe(i);
        return new Recipe(name, new[] { (n.Item0, (int)n.Count0), (n.Item1, (int)n.Count1) });
    }).ToArray();
}

public static class AbilityInfo
{
    public static string Name(Ability a) => a switch
    {
        Ability.PhaseDash => "PHASE DASH",
        Ability.RocketJump => "ROCKET JUMP",
        Ability.PowerJump => "POWER JUMP",
        Ability.Jetpack => "JETPACK",
        Ability.ThermalShell => "THERMAL SHELL",
        Ability.RedKey => "RED KEYCARD",
        Ability.GreenKey => "GREEN KEYCARD",
        Ability.WhiteKey => "WHITE KEYCARD",
        Ability.CorePower => "GENERATOR POWER",
        _ => "",
    };

    public static string Hint(Ability a) => a switch
    {
        Ability.PhaseDash => "SHIFT to dash through shots and enemies. Better ones dash more often.",
        Ability.RocketJump => "Jump again in mid-air. Better ones do it more times.",
        Ability.PowerJump => "Every jump hits enemies around your feet.",
        Ability.Jetpack => "Press jump again in mid-air and hold it to fly for a moment.",
        Ability.ThermalShell => "Immune to fire and lava.",
        _ => "Opens doors of its color, in any world.",
    };
}

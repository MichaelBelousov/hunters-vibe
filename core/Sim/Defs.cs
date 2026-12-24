using Bounty.Core.World;

namespace Bounty.Core.Sim;

public enum DamageType : byte { Kinetic, Blade, Energy, Shock, Fire, Blast, Cold, Count }

public enum WeaponType : byte
{
    None, Sidearm, MachineGun, Shotgun, Sniper, Laser, Lightning, Saber, Halberd, Nunchuks, Missiles, Bombs, Napalm, Count
}

public enum Module : byte { Vital, Overclock, Capacitor, Plating, Servo, Loader, Count }
public enum Ingredient : byte { Biomass, Chitin, Volatile, Crystal, Circuit, Count }
public enum Flora : byte { GlowCap, FireBulb, FrostLily, ShardBloom, Count }

/// Cooldown is seconds between shots or swings. Mag 0 means the weapon runs on heat or needs no ammo.
public sealed record WeaponInfo(string Name, int Hands, DamageType Type, float Damage, float Cooldown, int Mag, float Reload, string Hint)
{
    static readonly WeaponInfo[] Table =
    {
        new("EMPTY", 1, DamageType.Kinetic, 0, 1, 0, 0, ""),
        new("SIDEARM", 1, DamageType.Kinetic, 10, 0.2f, 12, 0.9f, "reliable, never lost"),
        new("MACHINE GUN", 1, DamageType.Kinetic, 6, 0.075f, 40, 1.6f, "chews through glass and bombs"),
        new("SHOTGUN", 1, DamageType.Kinetic, 8, 0.65f, 5, 1.7f, "recoil pushes you around"),
        new("SNIPER", 2, DamageType.Kinetic, 90, 0.3f, 1, 2.2f, "pierces everything / alt: scope"),
        new("LASER", 1, DamageType.Energy, 14, 0, 0, 0, "burns hotter over time, melts ice, bounces off crystal"),
        new("LIGHTNING GUN", 1, DamageType.Shock, 13, 0.24f, 14, 1.4f, "chains, electrifies water and metal"),
        new("ENERGY SABER", 1, DamageType.Blade, 24, 0.36f, 0, 0, "deflects shots"),
        new("ENERGY HALBERD", 2, DamageType.Blade, 44, 0.62f, 0, 0, "wide sweep / alt: lunge"),
        new("ARC NUNCHUKS", 1, DamageType.Shock, 9, 0.12f, 0, 0, "spin up, stuns, deflects shots"),
        new("SEEKERS", 1, DamageType.Blast, 30, 0.4f, 4, 2.4f, "home in on heat"),
        new("REMOTE BOMBS", 1, DamageType.Blast, 70, 0.35f, 4, 2.6f, "tap: throw, hold: detonate"),
        new("NAPALM LAUNCHER", 2, DamageType.Fire, 14, 0.7f, 3, 2.0f, "sets the room on fire / alt: airburst"),
    };

    public static WeaponInfo Of(WeaponType t) => Table[(int)t];
}

public static class WeaponLoot
{
    static readonly WeaponType[] Early =
        { WeaponType.MachineGun, WeaponType.Shotgun, WeaponType.Saber, WeaponType.Bombs, WeaponType.Nunchuks, WeaponType.Laser };
    static readonly WeaponType[] Late =
        { WeaponType.Sniper, WeaponType.Lightning, WeaponType.Halberd, WeaponType.Missiles, WeaponType.Napalm };

    public static WeaponType Starter(Rng rng) => rng.Pick(new[] { WeaponType.Shotgun, WeaponType.Saber, WeaponType.MachineGun });
    public static WeaponType Roll(Rng rng, int ring) => rng.Pick(rng.Chance(0.35f + 0.2f * ring) ? Late : Early);
}

public enum Species : byte
{
    Skitter, Bulwark, VoltJelly, Burrower, Emberback, Rimewing, Stalker, Sentry, Mosshorn, Eel, Count
}

public enum Temper : byte { Hostile, Neutral }

public sealed record SpeciesInfo(
    string Name, Temper Temper, float Hp, float HalfW, float HalfH, float Speed, float Damage, float Sight,
    bool Flies, int PackMin, int PackMax, Ingredient Drop, int DropMax, float[] Resist)
{
    /// Resist holds damage multipliers in DamageType order: Kinetic, Blade, Energy, Shock, Fire, Blast, Cold.
    static readonly SpeciesInfo[] Table =
    {
        new("SKITTER", Temper.Hostile, 22, 6, 4, 72, 8, 150, false, 2, 4, Ingredient.Chitin, 1, new[] { 1f, 1.2f, 1f, 1f, 2f, 1f, 1f }),
        new("BULWARK", Temper.Neutral, 130, 12, 9, 34, 22, 130, false, 1, 1, Ingredient.Chitin, 4, new[] { 0.9f, 0.8f, 1f, 1f, 0.7f, 1.7f, 1f }),
        new("VOLTJELLY", Temper.Neutral, 40, 8, 9, 26, 14, 120, true, 1, 3, Ingredient.Crystal, 2, new[] { 1.5f, 0.7f, 1f, 0f, 1f, 1f, 1f }),
        new("BURROWER", Temper.Hostile, 60, 8, 7, 66, 17, 150, false, 1, 2, Ingredient.Biomass, 3, new[] { 1f, 1.3f, 1.2f, 1f, 1f, 1.6f, 1f }),
        new("EMBERBACK", Temper.Neutral, 75, 10, 8, 24, 10, 150, false, 1, 3, Ingredient.Volatile, 3, new[] { 1f, 1f, 0.4f, 1f, 0f, 0.8f, 2.2f }),
        new("RIMEWING", Temper.Hostile, 34, 8, 6, 92, 11, 170, true, 1, 3, Ingredient.Crystal, 2, new[] { 0.6f, 1f, 1.3f, 1f, 2.2f, 1f, 0f }),
        new("STALKER", Temper.Hostile, 80, 11, 7, 98, 20, 170, false, 1, 1, Ingredient.Chitin, 3, new[] { 1f, 1.2f, 0f, 1.6f, 1.2f, 1f, 1f }),
        new("SENTRY", Temper.Hostile, 48, 8, 7, 58, 8, 190, true, 1, 2, Ingredient.Circuit, 3, new[] { 1f, 0.9f, 1f, 2.2f, 0.3f, 1.2f, 1f }),
        new("MOSSHORN", Temper.Neutral, 50, 10, 8, 48, 12, 130, false, 3, 5, Ingredient.Biomass, 3, new[] { 1f, 1f, 1f, 1f, 1.8f, 1f, 1.2f }),
        new("SHOAL EEL", Temper.Hostile, 30, 9, 4, 150, 13, 170, true, 1, 2, Ingredient.Biomass, 2, new[] { 1f, 1f, 0.7f, 1.8f, 0.5f, 1.5f, 1f }),
    };

    public static SpeciesInfo Of(Species s) => Table[(int)s];
}

public enum RecipeOut : byte { Heal, UpgradeLeft, UpgradeRight, Module }

public sealed record Recipe(string Name, RecipeOut Out, Module Module, params (Ingredient Item, int Count)[] Cost)
{
    public static readonly Recipe[] All =
    {
        new("FIELD MEDKIT", RecipeOut.Heal, 0, (Ingredient.Biomass, 2), (Ingredient.Chitin, 1)),
        new("UPGRADE LEFT", RecipeOut.UpgradeLeft, 0, (Ingredient.Circuit, 2), (Ingredient.Crystal, 2)),
        new("UPGRADE RIGHT", RecipeOut.UpgradeRight, 0, (Ingredient.Circuit, 2), (Ingredient.Crystal, 2)),
        new("PLATING", RecipeOut.Module, Module.Plating, (Ingredient.Chitin, 4), (Ingredient.Circuit, 1)),
        new("OVERCLOCK", RecipeOut.Module, Module.Overclock, (Ingredient.Circuit, 3), (Ingredient.Volatile, 2)),
        new("CAPACITOR", RecipeOut.Module, Module.Capacitor, (Ingredient.Crystal, 4), (Ingredient.Volatile, 1)),
    };
}

public static class AbilityInfo
{
    public static string Name(Ability a) => a switch
    {
        Ability.PhaseDash => "PHASE DASH",
        Ability.GravBoots => "GRAV BOOTS",
        Ability.ThermalShell => "THERMAL SHELL",
        _ => "",
    };

    public static string Hint(Ability a) => a switch
    {
        Ability.PhaseDash => "SHIFT to dash. Dashing passes phase gates.",
        Ability.GravBoots => "Jump again in mid-air. Opens grav gates.",
        Ability.ThermalShell => "Immune to fire and lava. Opens thermal gates.",
        _ => "",
    };
}

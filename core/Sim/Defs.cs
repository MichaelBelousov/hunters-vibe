using Bounty.Core.World;

namespace Bounty.Core.Sim;

public enum DamageType : byte { Kinetic, Blade, Energy, Shock, Fire, Blast, Cold, Count }

public enum WeaponType : byte
{
    None, Sidearm, MachineGun, Shotgun, Sniper, Laser, Lightning, Saber, Halberd, Nunchuks, Missiles, Bombs, Napalm,
    FreezeRay, FlameThrower, Grenades, Swapper, Ricochet, WallGun, Mines,
    Smg, SawnOff, HandCannon, LaserPistol, ShockPistol, MicroSeekers, NapalmPistol, FrostPistol, Torch, GrenadePistol,
    SwapCannon, DiscCannon, Rampart, MineLauncher, BombLauncher, Count
}

public enum Module : byte { Vital, Overclock, Capacitor, Plating, Servo, Loader, Count }
public enum Ingredient : byte { Biomass, Chitin, Volatile, Crystal, Circuit, Count }
public enum Flora : byte { GlowCap, FireBulb, FrostLily, ShardBloom, Bladder, Count }

/// Cooldown is seconds between shots or swings. Mag 0 means the weapon runs on heat or needs no ammo. Life is how many
/// shots, swings or beam seconds a weapon lasts before it breaks; 0 never wears. A weapon with a Base is that weapon in
/// the other size: it behaves the same, scaled by its own numbers and by how many hands it takes.
public sealed record WeaponInfo(string Name, int Hands, DamageType Type, float Damage, float Cooldown, int Mag, float Reload, string Hint, float Life = 0, WeaponType Base = WeaponType.None)
{
    static readonly WeaponInfo[] Table =
    {
        new("EMPTY", 1, DamageType.Kinetic, 0, 1, 0, 0, ""),
        new("SIDEARM", 1, DamageType.Kinetic, 10, 0.2f, 12, 0.9f, "reliable, never lost"),
        new("MACHINE GUN", 2, DamageType.Kinetic, 8, 0.075f, 40, 1.6f, "chews through glass and bombs", 700),
        new("SHOTGUN", 2, DamageType.Kinetic, 10, 0.65f, 5, 1.7f, "recoil pushes you around", 120),
        new("SNIPER", 2, DamageType.Kinetic, 90, 0.3f, 1, 2.2f, "pierces everything / alt: scope", 70),
        new("LASER", 2, DamageType.Energy, 19, 0, 0, 0, "burns hotter over time, melts ice, bounces off crystal", 80),
        new("LIGHTNING GUN", 2, DamageType.Shock, 17, 0.24f, 14, 1.4f, "chains, electrifies water and metal", 300),
        new("ENERGY SABER", 1, DamageType.Blade, 24, 0.36f, 0, 0, "deflects shots"),
        new("ENERGY HALBERD", 2, DamageType.Blade, 44, 0.62f, 0, 0, "wide sweep / alt: lunge", 200),
        new("ARC NUNCHUKS", 1, DamageType.Shock, 9, 0.12f, 0, 0, "spin up, stuns, deflects shots"),
        new("SEEKERS", 2, DamageType.Blast, 40, 0.4f, 4, 2.4f, "home in on heat", 80),
        new("REMOTE BOMBS", 1, DamageType.Blast, 70, 0.35f, 4, 2.6f, "tap: throw, hold: detonate"),
        new("NAPALM LAUNCHER", 2, DamageType.Fire, 14, 0.7f, 3, 2.0f, "sets the room on fire / alt: airburst", 70),
        new("FREEZE RAY", 2, DamageType.Cold, 9, 0, 0, 0, "freezes bodies and water. blades, blasts and flame break the ice for huge damage", 80),
        new("FLAMETHROWER", 2, DamageType.Fire, 4, 0.05f, 70, 2.1f, "sets everything alight, cooks off explosives, cracks frozen targets", 1100),
        new("GRENADE LOBBER", 2, DamageType.Blast, 58, 0.55f, 4, 2.1f, "bounces, then blows half a second after touching the ground", 90),
        new("SWAP GUN", 1, DamageType.Energy, 8, 0.7f, 3, 2.2f, "trade places with whatever it hits, even a live grenade"),
        new("RICOCHET", 1, DamageType.Kinetic, 11, 0.3f, 9, 1.4f, "bounces around the room and hits harder every time"),
        new("WALL PROJECTOR", 1, DamageType.Energy, 0, 0.5f, 2, 4f, "raises a wall that blocks, burns, reflects beams and carries lightning"),
        new("MINE LAYER", 1, DamageType.Blast, 62, 0.45f, 3, 2.6f, "sticks anywhere and waits for company / F: detonate"),
        new("SMG", 1, DamageType.Kinetic, 6, 0.085f, 22, 1.8f, "a small machine gun, less punch", 0, WeaponType.MachineGun),
        new("SAWN-OFF", 1, DamageType.Kinetic, 9, 0.5f, 2, 2f, "two wide blasts, then a long reload", 0, WeaponType.Shotgun),
        new("HAND CANNON", 1, DamageType.Kinetic, 42, 0.45f, 2, 2.6f, "pierces everything, no scope", 0, WeaponType.Sniper),
        new("LASER PISTOL", 1, DamageType.Energy, 11, 0, 0, 0, "a short-lived beam that overheats fast", 0, WeaponType.Laser),
        new("SHOCK PISTOL", 1, DamageType.Shock, 12, 0.32f, 7, 1.7f, "jumps once. sets off mines, bombs, water and energy walls", 0, WeaponType.Lightning),
        new("MICRO SEEKERS", 1, DamageType.Blast, 24, 0.45f, 2, 2.8f, "home in on heat", 0, WeaponType.Missiles),
        new("FLARE PISTOL", 1, DamageType.Fire, 9, 0.7f, 1, 2.3f, "one small splash of napalm", 0, WeaponType.Napalm),
        new("FROST PISTOL", 1, DamageType.Cold, 6, 0, 0, 0, "freezes slowly at short range. pair it with a blade", 0, WeaponType.FreezeRay),
        new("HAND TORCH", 1, DamageType.Fire, 3, 0.06f, 34, 2.4f, "a short flame. lights fuses, cracks ice", 0, WeaponType.FlameThrower),
        new("GRENADE PISTOL", 1, DamageType.Blast, 42, 0.6f, 2, 2.5f, "bounces, then blows half a second after touching the ground", 0, WeaponType.Grenades),
        new("SWAP CANNON", 2, DamageType.Energy, 24, 0.6f, 6, 1.6f, "swaps from across the room and leaves them stunned", 110, WeaponType.Swapper),
        new("DISC CANNON", 2, DamageType.Kinetic, 13, 0.42f, 14, 1.2f, "three bouncing discs at once", 150, WeaponType.Ricochet),
        new("RAMPART", 2, DamageType.Energy, 0, 0.6f, 4, 2.8f, "taller walls that last longer", 60, WeaponType.WallGun),
        new("MINE LAUNCHER", 2, DamageType.Blast, 66, 0.7f, 5, 2f, "throws three mines at a time / F: detonate", 60, WeaponType.Mines),
        new("BOMB LAUNCHER", 2, DamageType.Blast, 92, 0.4f, 7, 2f, "tap: launch far, hold: detonate", 100, WeaponType.Bombs),
    };

    /// Weapons limited by heat instead of ammunition.
    public static bool Heats(WeaponType t) => Kind(t) is WeaponType.Laser or WeaponType.FreezeRay;
    /// The weapon whose behaviour this one shares.
    public static WeaponType Kind(WeaponType t) => Of(t).Base is var b && b != WeaponType.None ? b : t;
    /// The same weapon in the other size, or None.
    public static WeaponType Twin(WeaponType t) =>
        Of(t).Base is var b && b != WeaponType.None ? b : (WeaponType)Math.Max(0, Array.FindIndex(Table, i => i.Base == t && t != WeaponType.None));
    public static WeaponInfo Of(WeaponType t) => Table[(int)t];
}

public static class WeaponLoot
{
    static readonly WeaponType[] Early =
        { WeaponType.MachineGun, WeaponType.Shotgun, WeaponType.Saber, WeaponType.Bombs, WeaponType.Nunchuks, WeaponType.Laser,
            WeaponType.Ricochet, WeaponType.Mines, WeaponType.FlameThrower, WeaponType.Swapper };
    static readonly WeaponType[] Late =
        { WeaponType.Sniper, WeaponType.Lightning, WeaponType.Halberd, WeaponType.Missiles, WeaponType.Napalm,
            WeaponType.FreezeRay, WeaponType.Grenades, WeaponType.WallGun, WeaponType.Swapper };

    /// Half of all finds come in the other size.
    static WeaponType Size(Rng rng, WeaponType t) => rng.Chance(0.5f) && WeaponInfo.Twin(t) is var o && o != WeaponType.None ? o : t;
    public static WeaponType Starter(Rng rng) => Size(rng, rng.Pick(new[] { WeaponType.Shotgun, WeaponType.Saber, WeaponType.MachineGun, WeaponType.Ricochet, WeaponType.FlameThrower }));
    public static WeaponType Roll(Rng rng, int ring) => Size(rng, rng.Pick(rng.Chance(0.35f + 0.2f * ring) ? Late : Early));
}

public enum Species : byte
{
    Skitter, Bulwark, VoltJelly, Burrower, Emberback, Rimewing, Stalker, Sentry, Mosshorn, Eel, Phage, Count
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
        new("PHAGE", Temper.Neutral, 26, 7, 7, 88, 7, 170, true, 2, 4, Ingredient.Biomass, 2, new[] { 1f, 1.3f, 1f, 0.5f, 1.9f, 1f, 1.5f }),
    };

    public static SpeciesInfo Of(Species s) => Table[(int)s];
}

public enum RecipeOut : byte { Heal, Repair, UpgradeLeft, UpgradeRight, Module }

public sealed record Recipe(string Name, RecipeOut Out, Module Module, params (Ingredient Item, int Count)[] Cost)
{
    public static readonly Recipe[] All =
    {
        new("MEDKIT", RecipeOut.Heal, 0, (Ingredient.Biomass, 2), (Ingredient.Chitin, 1)),
        new("REPAIR HELD WEAPON", RecipeOut.Repair, 0, (Ingredient.Chitin, 1), (Ingredient.Circuit, 1)),
        new("UPGRADE LEFT", RecipeOut.UpgradeLeft, 0, (Ingredient.Circuit, 2), (Ingredient.Crystal, 2)),
        new("UPGRADE RIGHT", RecipeOut.UpgradeRight, 0, (Ingredient.Circuit, 2), (Ingredient.Crystal, 2)),
        new("CHEST PLATE", RecipeOut.Module, Module.Plating, (Ingredient.Chitin, 4), (Ingredient.Circuit, 1)),
        new("OVERCLOCK COIL", RecipeOut.Module, Module.Overclock, (Ingredient.Circuit, 3), (Ingredient.Volatile, 2)),
        new("CAPACITOR PACK", RecipeOut.Module, Module.Capacitor, (Ingredient.Crystal, 4), (Ingredient.Volatile, 1)),
    };
}

public static class AbilityInfo
{
    public static string Name(Ability a) => a switch
    {
        Ability.PhaseDash => "PHASE DASH",
        Ability.GravBoots => "GRAV BOOTS",
        Ability.ThermalShell => "THERMAL SHELL",
        Ability.RedKey => "RED KEYCARD",
        Ability.GreenKey => "GREEN KEYCARD",
        Ability.WhiteKey => "WHITE KEYCARD",
        Ability.CorePower => "GENERATOR POWER",
        _ => "",
    };

    public static string Hint(Ability a) => a switch
    {
        Ability.PhaseDash => "SHIFT to dash. Dashing passes phase gates.",
        Ability.GravBoots => "Jump again in mid-air. Opens grav gates.",
        Ability.ThermalShell => "Immune to fire and lava. Opens thermal gates.",
        _ => "Opens doors of its color, in any world.",
    };
}

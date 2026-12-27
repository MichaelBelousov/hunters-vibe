using Bounty.Core.Sim;

namespace Bounty.Core.Net;

/// Something that was scanned. Things that only differ in their state are one entry.
public readonly record struct LogEntry(EntKind Kind, int Sub, int Item)
{
    public static LogEntry Of(EntKind kind, int sub, int item) => kind switch
    {
        EntKind.Creature or EntKind.Flora or EntKind.Bank or EntKind.Shot => new(kind, sub, 0),
        // The pieces of one keycard are alike.
        EntKind.Pickup when (PickupKind)sub == PickupKind.Part => new(kind, sub, item / 3 * 3),
        EntKind.Pickup => new(kind, sub, item),
        _ => new(kind, 0, 0),
    };

    public bool Unreadable => Kind == EntKind.Creature && (Species)Sub == Species.Unoxcyte;

    public string Name => Kind switch
    {
        EntKind.Creature => Unreadable ? "NO MATCH" : SpeciesInfo.Of((Species)Sub).Name,
        EntKind.Pickup => ItemInfo.Name((PickupKind)Sub, Item),
        EntKind.Flora => (Flora)Sub switch
        {
            Flora.GlowCap => "GLOW CAP", Flora.FireBulb => "FIRE BULB", Flora.FrostLily => "FROST LILY", Flora.ShardBloom => "SHARD BLOOM", _ => "BLADDER",
        },
        EntKind.Shot => (ShotKind)Sub == ShotKind.Mine ? "MINE" : "REMOTE BOMB",
        EntKind.Player => "HUNTER",
        EntKind.Boss => "THE LEDGER",
        EntKind.Bank => "CABINET",
        EntKind.Lock => "SECURITY TERMINAL",
        _ => Kind.ToString().ToUpperInvariant(),
    };

    /// What the scanner reads. Creatures come with a hint at how to fight them, which has to match the rules and never be spelled out.
    public string Text => Kind switch
    {
        EntKind.Creature => (Species)Sub switch
        {
            Species.Skitter => "Six legs. Two hearts. The shell is dry as paper, and it will not cross a flame.",
            Species.Bulwark => "Plate over plate over plate, all of it in front. Old fractures from walls it did not see coming. Shock waves pass right through.",
            Species.VoltJelly => "No bones. Soft enough for a plain bullet. It drinks current, and the water around it remembers.",
            Species.Burrower => "Soil in the lungs. Soil in the blood. Ground tremors bring it up. It has never learned to dig metal.",
            Species.Emberback => "Internal temperature exceeds the range of this device. Cools badly. Pressure rising. Best not to be near it, dry, at the end.",
            Species.Rimewing => "Hollow bones, full of frost. Melting point: low.",
            Species.Stalker => "Outline uncertain. Light slides off it. Static does not. It prefers your back.",
            Species.Sentry => "Serial number filed off. Last order: hold. Fireproof casing, unshielded wiring.",
            Species.Mosshorn => "The moss is older than the animal, and drier. The others are watching you scan this one.",
            Species.Eel => "One heartbeat per minute. Conducts well. Its lungs are for show.",
            Species.Phage => "Cell count: one. It answers to the walls, not to you. Heat ruptures the membrane.",
            Species.Shardback => "Growth rings in the crystal. Several thousand. Light scatters in it, a hard knock splits it. Underneath, it is soft.",
            Species.Unoxcyte => "Burns. Cuts. Closes again.",
            _ => "...",
        },
        EntKind.Flora => (Flora)Sub switch
        {
            Flora.GlowCap => "Leans toward the scanner.",
            Flora.FireBulb => "Sap under pressure.",
            Flora.FrostLily => "Colder at the root than at the petal.",
            Flora.ShardBloom => "Not a plant. Not entirely.",
            _ => "Inflates when watched.",
        },
        EntKind.Pickup => (PickupKind)Sub switch
        {
            PickupKind.Weapon when (WeaponType)Item == WeaponType.Scanner => "It has scanned itself before.",
            PickupKind.Weapon when (WeaponType)Item == WeaponType.Radar => "Still warm from the last hand.",
            PickupKind.Weapon => "Prints on the grip. None on file.",
            PickupKind.Ability when ItemInfo.IsKey(PickupKind.Ability, Item) => "Issued to: [ILLEGIBLE].",
            PickupKind.Part => "Clean break. Someone did this on purpose.",
            PickupKind.Ability => "Not of this make. Fits anyway.",
            PickupKind.Module => "Worn on the inside.",
            PickupKind.Medkit => "Expired. By how long, it does not say.",
            _ => (Ingredient)Item switch
            {
                Ingredient.Biomass => "Still dividing.",
                Ingredient.Chitin => "Shed, not lost.",
                Ingredient.Volatile => "Please hold the scanner steady.",
                Ingredient.Crystal => "The echo comes back early.",
                _ => "Trace current. No source.",
            },
        },
        EntKind.Player => "Same suit. Same employer.",
        EntKind.Shot => (ShotKind)Sub == ShotKind.Mine ? "It heard that." : "Listening for one voice.",
        EntKind.Crate => "Contents not declared.",
        EntKind.Lamp => "Nobody has replaced this in a long time. It has been replaced.",
        EntKind.Terminal => "Last login: tomorrow.",
        EntKind.Lock => "It is reading you too.",
        EntKind.Portal => "Depth: none. Depth: none. Depth:",
        EntKind.Generator => "Built around something.",
        EntKind.Boss => "It is counting.",
        EntKind.Bank => "Sealed from the inside.",
        _ => "...",
    };
}

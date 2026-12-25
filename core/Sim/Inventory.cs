using Bounty.Core.Native;
using Bounty.Core.World;

namespace Bounty.Core.Sim;

public enum Zone : byte { Hands, Body, Pack }

/// Wording of everything that can be carried, and what sim/src/Bag.zig says about it. Items are identified by pickup kind and sub id.
public static class ItemInfo
{
    /// Pieces of all keycards.
    public const int Parts = 9;

    /// The keycard that a piece belongs to.
    public static Ability KeyOf(int part) => (Ability)SimLib.KeyOfPart(part);

    /// Everything that can be carried, weapons first.
    public static readonly (PickupKind Kind, int Sub)[] All =
        Enumerable.Range(1, (int)WeaponType.Count - 1).Select(i => (PickupKind.Weapon, i))
            .Concat(Enumerable.Range(1, (int)Ability.WhiteKey).Select(i => (PickupKind.Ability, i)))
            .Concat(Enumerable.Range(0, (int)Module.Count).Select(i => (PickupKind.Module, i)))
            .Append((PickupKind.Medkit, 0))
            .Concat(Enumerable.Range(0, Parts).Select(i => (PickupKind.Part, i)))
            .Concat(Enumerable.Range(0, (int)Ingredient.Count).Select(i => (PickupKind.Ingredient, i))).ToArray();

    static bool Is(PickupKind kind, int sub, ItemTraits t) => (SimLib.Traits(kind, sub) & t) != 0;
    public static bool IsKey(PickupKind kind, int sub) => Is(kind, sub, ItemTraits.Key);
    public static bool IsGear(PickupKind kind, int sub) => Is(kind, sub, ItemTraits.Gear);
    /// Never dropped, by choice or by death.
    public static bool IsBound(PickupKind kind, int sub) => Is(kind, sub, ItemTraits.Bound);

    public static string Name(PickupKind kind, int sub) => kind switch
    {
        PickupKind.Weapon => WeaponInfo.Of((WeaponType)sub).Name,
        PickupKind.Ability => AbilityInfo.Name((Ability)sub),
        PickupKind.Ingredient => ((Ingredient)sub).ToString().ToUpperInvariant(),
        PickupKind.Medkit => "MEDKIT",
        PickupKind.Part => AbilityInfo.Name(KeyOf(sub)) + " PIECE",
        _ => (Module)sub switch
        {
            Module.Vital => "VITAL HARNESS", Module.Overclock => "OVERCLOCK COIL", Module.Capacitor => "CAPACITOR PACK",
            Module.Plating => "CHEST PLATE", Module.Servo => "SERVO ARM", _ => "AUTOLOADER",
        },
    };

    public static string Hint(PickupKind kind, int sub) => kind switch
    {
        PickupKind.Weapon => WeaponInfo.Of((WeaponType)sub).Hint,
        PickupKind.Ability => AbilityInfo.Hint((Ability)sub),
        PickupKind.Ingredient => (Ingredient)sub switch
        {
            Ingredient.Biomass => "for crafting. drop it to calm most beasts",
            Ingredient.Chitin => "for crafting. skitters, burrowers and eels eat it",
            Ingredient.Volatile => "for crafting. emberbacks eat it",
            Ingredient.Crystal => "for crafting. rimewings eat it",
            _ => "for crafting. volt jellies eat it",
        },
        PickupKind.Medkit => "heals 45. press H or right click",
        PickupKind.Part => "three different ones make the card",
        _ => (Module)sub switch
        {
            Module.Vital => "+20 health while worn", Module.Overclock => "fire 10% faster while worn",
            Module.Capacitor => "shock and energy weapons hit 20% harder while worn", Module.Plating => "take 8% less damage while worn",
            Module.Servo => "melee hits 20% harder while worn", _ => "reload 15% faster while worn",
        },
    };
}

public sealed class Item
{
    public byte Id;
    public PickupKind Kind;
    public byte Sub;
    public int Count = 1;
    public Weapon? Weapon;
    public Zone Zone;
    public int X, Y, Rot;

    public bool Is(PickupKind kind, int sub) => Kind == kind && Sub == sub;
    public int Level => Weapon?.Level ?? 1;

    /// Occupied cells relative to the top left corner after quarter turns clockwise.
    public Outline Shape(int rot) => SimLib.Shape(Kind, Sub, rot);
}

/// The client's copy of what the server says the player carries. The rules for it are in sim/src/Bag.zig.
public sealed class Inventory
{
    static readonly Outline[] Zones = Enum.GetValues<Zone>().Select(SimLib.Shape).ToArray();

    public readonly List<Item> Items = new();

    /// How many pairs of hands the row of weapons has. Only one is in use at a time.
    public static int Layouts => Zones[(int)Zone.Hands].W / 2;
    /// The layout in use.
    public int Layout;

    public static Outline Grid(Zone z) => Zones[(int)z];

    public Item? InLayout(int layout, int hand) => At(Zone.Hands, layout * 2 + hand, 0);
    public bool IsEmpty(int layout) => InLayout(layout, 0) == null && InLayout(layout, 1) == null;
    public Weapon? Hand(int x) => InLayout(Layout, x)?.Weapon;

    public Item? At(Zone z, int x, int y) => Items.Find(i => i.Zone == z && i.Shape(i.Rot).Has(x - i.X, y - i.Y));
    public Item? Find(int id) => Items.Find(i => i.Id == id);
    public bool Carries(PickupKind kind, int sub) => Items.Exists(i => i.Is(kind, sub));
    public int Count(PickupKind kind, int sub) => Items.Where(i => i.Is(kind, sub)).Sum(i => i.Count);

    public bool WouldMove(Item item, Zone z, int x, int y, int rot) => SimLib.WouldMove(this, item, z, x, y, rot);
    /// Whether another one of these would be of any use.
    public bool Wants(PickupKind kind, int sub) => SimLib.Wants(this, kind, sub);
    public bool CanCraft(int recipe) => SimLib.CanCraft(this, recipe);
}

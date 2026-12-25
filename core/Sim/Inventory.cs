using Bounty.Core.World;

namespace Bounty.Core.Sim;

public enum Zone : byte { Hands, Body, Pack }

/// Shape, stacking and wording of everything that can be carried. Items are identified by pickup kind and sub id.
public static class ItemInfo
{
    static readonly string[] One = { "X" };

    /// Everything that can be carried, weapons first.
    public static readonly (PickupKind Kind, int Sub)[] All =
        Enumerable.Range(1, (int)WeaponType.Count - 1).Select(i => (PickupKind.Weapon, i))
            .Concat(Enumerable.Range(1, (int)Ability.WhiteKey).Select(i => (PickupKind.Ability, i)))
            .Concat(Enumerable.Range(0, (int)Module.Count).Select(i => (PickupKind.Module, i)))
            .Append((PickupKind.Medkit, 0))
            .Concat(Enumerable.Range(0, (int)Ingredient.Count).Select(i => (PickupKind.Ingredient, i))).ToArray();

    public static string[] Shape(PickupKind kind, int sub) => kind switch
    {
        PickupKind.Weapon => WeaponInfo.Of((WeaponType)sub).Hands == 2 ? new[] { "XX" } : One,
        PickupKind.Ability => (Ability)sub switch
        {
            Ability.PhaseDash => new[] { "X", "X" },
            Ability.GravBoots => new[] { "X..X" },
            Ability.ThermalShell => new[] { "XX", "XX" },
            _ => One,
        },
        PickupKind.Module => (Module)sub switch
        {
            Module.Vital => new[] { "XXX", ".X." },
            Module.Overclock => new[] { "X", "X" },
            Module.Capacitor => new[] { "XX", "XX" },
            Module.Plating => new[] { "XX", "XX", "XX" },
            Module.Servo => new[] { "X", "X", "X" },
            _ => new[] { "XX", "X." },
        },
        _ => One,
    };

    public static int Stack(PickupKind kind) => kind switch { PickupKind.Ingredient => 10, PickupKind.Medkit => 3, _ => 1 };
    public static bool IsKey(PickupKind kind, int sub) => kind == PickupKind.Ability && sub >= (int)Ability.RedKey;
    public static bool IsGear(PickupKind kind, int sub) => kind == PickupKind.Module || (kind == PickupKind.Ability && !IsKey(kind, sub));
    /// Never dropped, by choice or by death.
    public static bool IsBound(PickupKind kind, int sub) =>
        (kind == PickupKind.Weapon && sub == (int)WeaponType.Sidearm) || (kind == PickupKind.Ability && !IsKey(kind, sub));

    public static string Name(PickupKind kind, int sub) => kind switch
    {
        PickupKind.Weapon => WeaponInfo.Of((WeaponType)sub).Name,
        PickupKind.Ability => AbilityInfo.Name((Ability)sub),
        PickupKind.Ingredient => ((Ingredient)sub).ToString().ToUpperInvariant(),
        PickupKind.Medkit => "MEDKIT",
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
        PickupKind.Ingredient => "crafting ingredient",
        PickupKind.Medkit => "heals 45. press H or right click",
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
    public IEnumerable<(int X, int Y)> Cells(int rot)
    {
        string[] shape = ItemInfo.Shape(Kind, Sub);
        int w = shape[0].Length, h = shape.Length;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            if (shape[y][x] == 'X')
                yield return (rot & 3) switch { 0 => (x, y), 1 => (h - 1 - y, x), 2 => (w - 1 - x, h - 1 - y), _ => (y, w - 1 - x) };
    }

    public (int W, int H) Size(int rot)
    {
        string[] shape = ItemInfo.Shape(Kind, Sub);
        return (rot & 1) == 0 ? (shape[0].Length, shape.Length) : (shape.Length, shape[0].Length);
    }
}

/// Three grids: two hand cells, a body-shaped grid for worn gear, and a backpack. The server owns the real one; clients
/// hold a copy and use the same rules to preview moves.
public sealed class Inventory
{
    static readonly string[] Body =
    {
        "..XX..",
        "..XX..",
        "XXXXXX",
        "XXXXXX",
        "X.XX.X",
        "X.XX.X",
        ".XXXX.",
        ".X..X.",
        ".X..X.",
    };

    public readonly List<Item> Items = new();

    public const int Layouts = 4;
    /// The layout in use. It always is whatever the hands hold, so rearranging them edits it.
    public int Layout;
    readonly Item?[,] _saved = new Item?[Layouts, 2];

    /// What a layout puts in a hand. Weapons that have since been lost or dropped leave their place empty.
    public Item? InLayout(int layout, int hand)
    {
        if (layout == Layout) return At(Zone.Hands, hand, 0);
        return _saved[layout, hand] is { } i && Items.Contains(i) ? i : null;
    }

    public bool IsEmpty(int layout) => InLayout(layout, 0) == null && InLayout(layout, 1) == null;

    public void SetLayout(int layout, Item? left, Item? right) => (_saved[layout, 0], _saved[layout, 1]) = (left, right);

    /// Switches both hands to another layout. Weapons put away take the places of those drawn when they fit there.
    public bool Select(int layout)
    {
        if (layout is < 0 or >= Layouts) return false;
        if (layout == Layout) return true;
        Item?[] draw = { InLayout(layout, 0), InLayout(layout, 1) }, held = { At(Zone.Hands, 0, 0), At(Zone.Hands, 1, 0) };
        var before = Items.Select(i => (i, i.Zone, i.X, i.Y, i.Rot)).ToList();
        var freed = draw.OfType<Item>().Distinct().Where(i => i.Zone == Zone.Pack).Select(i => (i.X, i.Y)).ToList();
        var away = held.OfType<Item>().Distinct().Where(i => !draw.Contains(i)).ToList();
        foreach (Item i in away) Items.Remove(i);
        for (int h = 1; h >= 0; h--)
            if (draw[h] is { } i) Put(i, Zone.Hands, i.Weapon!.Big ? 0 : h, 0, 0);
        bool ok = true;
        foreach (Item i in away.OrderByDescending(i => i.Weapon!.Info.Hands))
        {
            (Zone, int, int, int)? to = null;
            foreach (var (x, y) in freed)
                if (to == null && Blockers(i, Zone.Pack, x, y, 0) is { Count: 0 }) to = (Zone.Pack, x, y, 0);
            to ??= Spot(i, Zone.Pack);
            if (!(ok = to != null)) break;
            Put(i, to!.Value.Item1, to.Value.Item2, to.Value.Item3, to.Value.Item4);
            Items.Add(i);
        }
        if (!ok)
            foreach (var (i, bz, bx, by, br) in before) Put(i, bz, bx, by, br);
        Items.Clear();
        Items.AddRange(before.Select(b => b.i));
        if (!ok) return false;
        SetLayout(Layout, held[0], held[1]);
        Layout = layout;
        return true;
    }

    /// The next layout in a direction that holds anything, or the current one.
    public int NextLayout(int dir)
    {
        for (int k = 1; k < Layouts; k++)
        {
            int n = ((Layout + dir * k) % Layouts + Layouts) % Layouts;
            if (!IsEmpty(n)) return n;
        }
        return Layout;
    }

    public static (int W, int H) Size(Zone z) => z switch { Zone.Hands => (2, 1), Zone.Body => (Body[0].Length, Body.Length), _ => (8, 7) };

    public static bool Has(Zone z, int x, int y)
    {
        var (w, h) = Size(z);
        return x >= 0 && y >= 0 && x < w && y < h && (z != Zone.Body || Body[y][x] == 'X');
    }

    public static bool Allowed(Zone z, Item i) => z switch
    {
        Zone.Hands => i.Kind == PickupKind.Weapon,
        Zone.Body => ItemInfo.IsGear(i.Kind, i.Sub),
        _ => true,
    };

    public Item? At(Zone z, int x, int y) => Items.Find(i => i.Zone == z && i.Cells(i.Rot).Any(c => (i.X + c.X, i.Y + c.Y) == (x, y)));
    public Item? Find(int id) => Items.Find(i => i.Id == id);
    public Weapon? Hand(int x) => At(Zone.Hands, x, 0)?.Weapon;
    public bool Carries(PickupKind kind, int sub) => Items.Exists(i => i.Is(kind, sub));
    public int Count(PickupKind kind, int sub) => Items.Where(i => i.Is(kind, sub)).Sum(i => i.Count);
    public int Worn(PickupKind kind, int sub) => Items.Count(i => i.Zone == Zone.Body && i.Is(kind, sub));

    /// Items in the way, or null if the shape does not fit the grid at all.
    List<Item>? Blockers(Item item, Zone z, int x, int y, int rot)
    {
        if (!Allowed(z, item)) return null;
        var hit = new List<Item>();
        foreach (var (cx, cy) in item.Cells(rot))
        {
            if (!Has(z, x + cx, y + cy)) return null;
            if (At(z, x + cx, y + cy) is { } o && o != item && !hit.Contains(o)) hit.Add(o);
        }
        return hit;
    }

    static void Put(Item i, Zone z, int x, int y, int rot) => (i.Zone, i.X, i.Y, i.Rot) = (z, x, y, rot);

    (Zone, int, int, int)? Spot(Item item, Zone z)
    {
        var (w, h) = Size(z);
        for (int rot = 0; rot < 4; rot++)
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            if (Blockers(item, z, x, y, rot) is { Count: 0 }) return (z, x, y, rot);
        return null;
    }

    (Zone, int, int, int)? Spot(Item item) =>
        item.Kind == PickupKind.Weapon ? Spot(item, Zone.Hands) ?? Spot(item, Zone.Pack)
        : ItemInfo.IsGear(item.Kind, item.Sub) ? Spot(item, Zone.Body) ?? Spot(item, Zone.Pack)
        : Spot(item, Zone.Pack);

    public bool HasRoom(PickupKind kind, int sub) =>
        Items.Exists(i => i.Is(kind, sub) && i.Count < ItemInfo.Stack(kind)) || Spot(new Item { Kind = kind, Sub = (byte)sub }) != null;

    /// Stores as many as fit, topping up stacks first and equipping what it can. Returns how many were left over.
    public int Add(PickupKind kind, int sub, int count = 1, int level = 1, float condition = 1)
    {
        int stack = ItemInfo.Stack(kind);
        foreach (Item i in Items.Where(i => i.Is(kind, sub)))
        {
            int n = Math.Min(count, stack - i.Count);
            i.Count += n;
            count -= n;
        }
        for (int guard = 0; guard < 255 && count > 0; guard++)
        {
            var item = new Item { Kind = kind, Sub = (byte)sub, Count = Math.Min(count, stack) };
            if (Spot(item) is not { } at || Items.Count >= 250) break;
            Put(item, at.Item1, at.Item2, at.Item3, at.Item4);
            if (kind == PickupKind.Weapon) item.Weapon = new Weapon((WeaponType)sub, level) { Condition = condition };
            item.Id = (byte)Enumerable.Range(1, 255).First(n => Find(n) == null);
            Items.Add(item);
            count -= item.Count;
        }
        return count;
    }

    /// Moves an item. Whatever was there goes to the spot it came from, or else into the pack; if that fails nothing moves.
    public bool Move(Item item, Zone z, int x, int y, int rot)
    {
        if (Blockers(item, z, x, y, rot) is not { } inWay) return false;
        if (inWay.Count == 1 && inWay[0].Is(item.Kind, item.Sub) && inWay[0].Count < ItemInfo.Stack(item.Kind))
        {
            int n = Math.Min(item.Count, ItemInfo.Stack(item.Kind) - inWay[0].Count);
            inWay[0].Count += n;
            if ((item.Count -= n) == 0) Items.Remove(item);
            return true;
        }
        var before = Items.Select(i => (i, i.Zone, i.X, i.Y, i.Rot)).ToList();
        var (oz, ox, oy) = (item.Zone, item.X, item.Y);
        Put(item, z, x, y, rot);
        foreach (Item o in inWay) Items.Remove(o);
        bool ok = true;
        foreach (Item o in inWay)
        {
            var to = Blockers(o, oz, ox, oy, o.Rot) is { Count: 0 } ? (oz, ox, oy, o.Rot) : Spot(o, Zone.Pack);
            if (to is { } t) Put(o, t.Item1, t.Item2, t.Item3, t.Item4);
            else ok = false;
            if (!ok) break;
            Items.Add(o);
        }
        if (!ok)
            foreach (var (i, bz, bx, by, br) in before) Put(i, bz, bx, by, br);
        Items.Clear();
        Items.AddRange(before.Select(b => b.i));
        return ok;
    }

    public bool WouldMove(Item item, Zone z, int x, int y, int rot)
    {
        var copy = new Inventory();
        foreach (Item i in Items)
            copy.Items.Add(new Item { Id = i.Id, Kind = i.Kind, Sub = i.Sub, Count = i.Count, Weapon = i.Weapon, Zone = i.Zone, X = i.X, Y = i.Y, Rot = i.Rot });
        return copy.Find(item.Id) is { } same && copy.Move(same, z, x, y, rot);
    }

    /// Hand to pack or back, body to pack or back.
    public bool Toggle(Item item)
    {
        Zone home = item.Kind == PickupKind.Weapon ? Zone.Hands : Zone.Body;
        if (!Allowed(home, item)) return false;
        Zone goal = item.Zone == home ? Zone.Pack : home;
        if (Spot(item, goal) is { } at) return Move(item, at.Item1, at.Item2, at.Item3, at.Item4);
        return goal == Zone.Hands && Move(item, Zone.Hands, 0, 0, 0);
    }

    /// Swaps the next carried weapon into a hand, skipping any that would leave no room for the old one.
    public bool Cycle(int hand)
    {
        var all = Items.Where(i => i.Kind == PickupKind.Weapon).ToList();
        int cur = At(Zone.Hands, hand, 0) is { } held ? all.IndexOf(held) : -1;
        for (int k = 1; k <= all.Count; k++)
        {
            Item next = all[(cur + k + all.Count) % all.Count];
            if (next.Zone == Zone.Pack && Move(next, Zone.Hands, next.Weapon!.Info.Hands == 2 ? 0 : hand, 0, 0)) return true;
        }
        return false;
    }

    public bool Spend(PickupKind kind, int sub, int count)
    {
        if (Count(kind, sub) < count) return false;
        foreach (Item i in Items.Where(i => i.Is(kind, sub)).OrderBy(i => i.Count).ToArray())
        {
            int n = Math.Min(count, i.Count);
            i.Count -= n;
            count -= n;
            if (i.Count == 0) Items.Remove(i);
        }
        return true;
    }
}

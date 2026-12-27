using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Bounty.Core.Sim;
using Bounty.Core.World;

[assembly: DisableRuntimeMarshalling]

namespace Bounty.Core.Native;

[Flags]
public enum ItemTraits { None = 0, Exists = 1, Key = 2, Gear = 4, Bound = 8 }

/// The cells of an item or grid, one bit each, row by row.
public readonly record struct Outline(ulong Bits, ulong More, byte W, byte H)
{
    public bool Has(int x, int y) => x >= 0 && y >= 0 && x < W && y < H && ((y * W + x < 64 ? Bits : More) >> (y * W + x & 63) & 1) != 0;

    public void Deconstruct(out Outline all, out byte w, out byte h) => (all, w, h) = (this, W, H);

    public IEnumerable<(int X, int Y)> Cells()
    {
        for (int i = 0; i < W * H; i++)
            if (Has(i % W, i / W)) yield return (i % W, i / W);
    }
}

/// The Zig rules library, built from sim/ by Core.csproj. Struct layouts here must match sim/src.
static unsafe class SimLib
{
    internal const string Lib = "bounty_sim";

    internal readonly struct GridView
    {
        readonly Cell* _cells;
        readonly int _w, _h;

        public GridView(Cell* cells, TileGrid g)
        {
            _cells = cells;
            _w = g.W;
            _h = g.H;
        }
    }

    [DllImport(Lib)] static extern ulong bh_layout();
    [DllImport(Lib)] static extern uint bh_mat_flags(byte mat);
    [DllImport(Lib)] static extern void bh_player_step(MoveState* s, InputFrame* input, GridView g, Gate* gates, uint gateCount, uint abilities);

    [DllImport(Lib)] static extern uint bh_ability_level(uint abilities, byte ability);
    [DllImport(Lib)] static extern float bh_jet_time(uint abilities);
    public static uint AbilityLevel(uint abilities, Ability a) => bh_ability_level(abilities, (byte)a);
    public static float JetTime(uint abilities) => bh_jet_time(abilities);

    internal readonly record struct WeaponRow(byte Hands, DamageType Type, WeaponType Base, float Damage, float Cooldown, int Mag, float Reload, float Life);

    internal struct SpeciesRow
    {
        public bool Hostile, Flies;
        public Ingredient Drop;
        public byte DropMax;
        public float Hp, HalfW, HalfH, Speed, Damage, Sight;
        fixed float _resist[(int)DamageType.Cold + 1];
        public readonly float Resist(DamageType t) => _resist[(int)t];
    }

    [DllImport(Lib)] static extern uint bh_weapon(uint i, WeaponRow* row);
    [DllImport(Lib)] static extern uint bh_species(uint i, SpeciesRow* row);

    static SimLib()
    {
        Assembly self = typeof(SimLib).Assembly;
        string? built = self.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "SimLibPath")?.Value;
        if (built != null)
            NativeLibrary.SetDllImportResolver(self, (name, _, _) => name == Lib && NativeLibrary.TryLoad(built, out nint h) ? h : 0);

        ulong mine = (uint)sizeof(MoveState) | (ulong)(uint)sizeof(InputFrame) << 16 | (ulong)(uint)sizeof(Cell) << 32 | (ulong)(uint)sizeof(Gate) << 48;
        ulong theirs = bh_layout();
        if (mine != theirs) throw new InvalidOperationException($"{Lib} has struct layout {theirs:x}, expected {mine:x}: rebuild sim/");
    }

    /// Runs the static constructor, which finds and checks the library.
    public static void Load() { }

    public static int WeaponCount => (int)bh_weapon(uint.MaxValue, null);
    public static int SpeciesCount => (int)bh_species(uint.MaxValue, null);

    public static WeaponRow Weapon(int i)
    {
        WeaponRow row;
        bh_weapon((uint)i, &row);
        return row;
    }

    public static SpeciesRow Creature(int i)
    {
        SpeciesRow row;
        bh_species((uint)i, &row);
        return row;
    }

    public static MatFlags Flags(Mat m) => (MatFlags)bh_mat_flags((byte)m);

    public static void PlayerStep(ref MoveState s, InputFrame input, TileGrid g, IReadOnlyList<Gate> gates, int abilities)
    {
        ReadOnlySpan<Gate> list = gates switch
        {
            Gate[] a => a,
            List<Gate> l => CollectionsMarshal.AsSpan(l),
            _ => gates.ToArray(),
        };
        fixed (MoveState* state = &s)
        fixed (Cell* cells = g.Cells)
        fixed (Gate* first = list)
            bh_player_step(state, &input, new GridView(cells, g), first, (uint)list.Length, (uint)abilities);
    }

    [DllImport(Lib)] static extern uint bh_recipe(uint i, RecipeRow* row);
    [DllImport(Lib)] static extern ItemTraits bh_item_traits(byte kind, byte sub);
    [DllImport(Lib)] static extern void bh_item_outline(byte kind, byte sub, byte rot, Outline* shape);
    [DllImport(Lib)] static extern void bh_zone_outline(byte zone, Outline* shape);
    [DllImport(Lib)] static extern bool bh_bag_would_move(Carried* items, uint count, byte layout, byte id, byte zone, byte x, byte y, byte rot);
    [DllImport(Lib)] static extern bool bh_bag_can_craft(Carried* items, uint count, byte layout, uint recipe);
    [DllImport(Lib)] static extern float bh_use_distance(byte kind, byte sub, Vector2* pos, Vector2* at);

    internal struct RecipeRow
    {
        public Ingredient Item0;
        public byte Count0;
        public Ingredient Item1;
        public byte Count1;
    }

    struct Carried
    {
        public float Condition;
        public byte Id, Kind, Sub, Count, Level, Zone, X, Y, Rot;
    }

    static Carried[] Pack(Inventory bag) => bag.Items.Select(i => new Carried
    {
        Condition = i.Weapon?.Condition ?? 1, Id = i.Id, Kind = (byte)i.Kind, Sub = i.Sub, Count = (byte)i.Count, Level = (byte)i.Level,
        Zone = (byte)i.Zone, X = (byte)i.X, Y = (byte)i.Y, Rot = (byte)i.Rot,
    }).ToArray();

    public static int RecipeCount => (int)bh_recipe(uint.MaxValue, null);

    public static RecipeRow Recipe(int i)
    {
        RecipeRow row;
        bh_recipe((uint)i, &row);
        return row;
    }

    public static ItemTraits Traits(PickupKind kind, int sub) => bh_item_traits((byte)kind, (byte)sub);

    public static Outline Shape(PickupKind kind, int sub, int rot)
    {
        Outline shape;
        bh_item_outline((byte)kind, (byte)sub, (byte)(rot & 3), &shape);
        return shape;
    }

    public static Outline Shape(Zone zone)
    {
        Outline shape;
        bh_zone_outline((byte)zone, &shape);
        return shape;
    }

    public static bool WouldMove(Inventory bag, Item item, Zone zone, int x, int y, int rot)
    {
        if (x is < 0 or > 255 || y is < 0 or > 255) return false;
        Carried[] items = Pack(bag);
        fixed (Carried* first = items)
            return bh_bag_would_move(first, (uint)items.Length, (byte)bag.Layout, item.Id, (byte)zone, (byte)x, (byte)y, (byte)(rot & 3));
    }

    public static bool CanCraft(Inventory bag, int recipe)
    {
        if (bag.Items.Count == 0) return false;
        Carried[] items = Pack(bag);
        fixed (Carried* first = items) return bh_bag_can_craft(first, (uint)items.Length, (byte)bag.Layout, (uint)recipe);
    }

    [DllImport(Lib)] static extern byte bh_key_of_part(byte sub);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)] static extern bool bh_wants(Carried* items, uint count, byte layout, byte kind, byte sub);

    public static byte KeyOfPart(int sub) => bh_key_of_part((byte)sub);

    public static bool Wants(Inventory bag, PickupKind kind, int sub)
    {
        if (bag.Items.Count == 0) return true;
        Carried[] items = Pack(bag);
        fixed (Carried* first = items) return bh_wants(first, (uint)items.Length, (byte)bag.Layout, (byte)kind, (byte)sub);
    }

    public static float UseDistance(EntKind kind, byte sub, Vector2 pos, Vector2 at) => bh_use_distance((byte)kind, sub, &pos, &at);
}

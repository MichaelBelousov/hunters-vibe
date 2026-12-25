using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Bounty.Core.Sim;
using Bounty.Core.World;

[assembly: DisableRuntimeMarshalling]

namespace Bounty.Core.Native;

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
    [DllImport(Lib)] static extern uint bh_body_move(GridView g, Vector2* pos, Vector2* vel, Vector2* half, float dt, bool grounded, bool drop);
    [DllImport(Lib)] static extern bool bh_body_overlaps(GridView g, Vector2* pos, Vector2* half);

    [DllImport(Lib), SuppressGCTransition] static extern float bh_sin(float x);
    [DllImport(Lib), SuppressGCTransition] static extern float bh_cos(float x);
    [DllImport(Lib), SuppressGCTransition] static extern float bh_atan2(float y, float x);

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

    public static float Sin(float x) => bh_sin(x);
    public static float Cos(float x) => bh_cos(x);
    public static float Atan2(float y, float x) => bh_atan2(y, x);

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

    public static Hit Move(TileGrid g, ref Vector2 pos, ref Vector2 vel, Vector2 half, float dt, bool grounded, bool drop)
    {
        fixed (Cell* cells = g.Cells)
        fixed (Vector2* p = &pos, v = &vel)
            return (Hit)bh_body_move(new GridView(cells, g), p, v, &half, dt, grounded, drop);
    }

    public static bool Overlaps(TileGrid g, Vector2 pos, Vector2 half)
    {
        fixed (Cell* cells = g.Cells)
            return bh_body_overlaps(new GridView(cells, g), &pos, &half);
    }
}

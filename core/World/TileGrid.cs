namespace Bounty.Core.World;

public enum Mat : byte { Empty, Rock, Dirt, Hull, Bedrock, Ice, Crystal, Obsidian, Moss, Glass, Platform, Flesh, Ladder, Energy }

public enum Fluid : byte { None, Water, Lava }

[Flags]
public enum MatFlags { None = 0, Solid = 1, OneWay = 2, Flammable = 4, Conductive = 8, Slippery = 16, Reflective = 32, Meltable = 64 }

public readonly record struct MatInfo(MatFlags Flags, float Toughness);

public struct Cell
{
    public Mat Mat;
    public Fluid Fluid;
    public byte Level;
    public byte Fire;
}

public static class Mats
{
    public const float Unbreakable = float.PositiveInfinity;

    static readonly MatInfo[] Table =
    {
        new(MatFlags.None, 0),
        new(MatFlags.Solid, 60),
        new(MatFlags.Solid, 24),
        new(MatFlags.Solid | MatFlags.Conductive, Unbreakable),
        new(MatFlags.Solid, Unbreakable),
        new(MatFlags.Solid | MatFlags.Slippery | MatFlags.Meltable, 30),
        new(MatFlags.Solid | MatFlags.Reflective, 45),
        new(MatFlags.Solid, 110),
        new(MatFlags.Solid | MatFlags.Flammable, 14),
        new(MatFlags.Solid, 8),
        new(MatFlags.OneWay | MatFlags.Conductive, Unbreakable),
        new(MatFlags.Solid, 26),
        new(MatFlags.Conductive, Unbreakable),
        new(MatFlags.Solid | MatFlags.Conductive | MatFlags.Reflective, 90),
    };

    public static MatInfo Info(Mat m) => Table[(int)m];
    public static bool Has(Mat m, MatFlags f) => (Table[(int)m].Flags & f) != 0;
}

public sealed class TileGrid
{
    public const int Tile = 8;
    public const int MaxLevel = 8;

    public readonly int W, H;
    public readonly Cell[] Cells;
    readonly float[] _wear;
    readonly bool[] _dirtyFlag;
    readonly List<int> _dirty = new();
    static readonly Cell Outside = new() { Mat = Mat.Bedrock };

    public TileGrid(int w, int h)
    {
        W = w;
        H = h;
        Cells = new Cell[w * h];
        _wear = new float[w * h];
        _dirtyFlag = new bool[w * h];
    }

    /// Tiles worn through by damage since the owner last cleared the list.
    public readonly List<(int Index, Mat Was)> Broken = new();
    public IReadOnlyList<int> Dirty => _dirty;
    public bool In(int x, int y) => (uint)x < (uint)W && (uint)y < (uint)H;
    public int Idx(int x, int y) => y * W + x;

    public Cell At(int x, int y) => In(x, y) ? Cells[y * W + x] : Outside;

    /// Out-of-range lookups clamp to the edge so door openings extend past the room while a transition is in flight.
    /// A hatch platform only exists on its own row, so it does not repeat above or below the room.
    public Mat MatClamped(int x, int y)
    {
        Mat m = Cells[Math.Clamp(y, 0, H - 1) * W + Math.Clamp(x, 0, W - 1)].Mat;
        return m == Mat.Platform && (y < 0 || y >= H) ? Mat.Empty : m;
    }

    /// Something to stand on without being solid: a platform, or the top rung of a ladder.
    public bool Rests(int x, int y)
    {
        Mat m = MatClamped(x, y);
        return Mats.Has(m, MatFlags.OneWay) || (m == Mat.Ladder && MatClamped(x, y - 1) != Mat.Ladder);
    }

    public bool Solid(int x, int y) => Mats.Has(At(x, y).Mat, MatFlags.Solid);
    public bool Open(int x, int y) => In(x, y) && !Solid(x, y);

    public void MarkDirty(int i)
    {
        if (_dirtyFlag[i]) return;
        _dirtyFlag[i] = true;
        _dirty.Add(i);
    }

    public void ClearDirty()
    {
        foreach (int i in _dirty) _dirtyFlag[i] = false;
        _dirty.Clear();
    }

    public void SetMat(int x, int y, Mat m)
    {
        if (!In(x, y)) return;
        int i = Idx(x, y);
        ref Cell c = ref Cells[i];
        if (c.Mat == m) return;
        c.Mat = m;
        _wear[i] = 0;
        if (Mats.Has(m, MatFlags.Solid))
        {
            c.Fluid = Fluid.None;
            c.Level = 0;
        }
        MarkDirty(i);
    }

    public void SetFluid(int x, int y, Fluid f, int level)
    {
        if (!In(x, y)) return;
        int i = Idx(x, y);
        ref Cell c = ref Cells[i];
        byte l = (byte)Math.Clamp(level, 0, MaxLevel);
        Fluid nf = l == 0 ? Fluid.None : f;
        if (c.Fluid == nf && c.Level == l) return;
        c.Fluid = nf;
        c.Level = l;
        MarkDirty(i);
    }

    public void SetFire(int x, int y, int fire)
    {
        if (!In(x, y)) return;
        int i = Idx(x, y);
        ref Cell c = ref Cells[i];
        bool was = c.Fire > 0;
        c.Fire = (byte)Math.Clamp(fire, 0, 255);
        if (was != c.Fire > 0) MarkDirty(i);
    }

    /// Accumulates wear and returns true when the tile gives way.
    public bool Damage(int x, int y, float amount)
    {
        if (!In(x, y)) return false;
        int i = Idx(x, y);
        Mat m = Cells[i].Mat;
        if (!Mats.Has(m, MatFlags.Solid)) return false;
        float tough = Mats.Info(m).Toughness;
        if (float.IsPositiveInfinity(tough)) return false;
        _wear[i] += amount;
        if (_wear[i] < tough) return false;
        SetMat(x, y, Mat.Empty);
        Broken.Add((i, m));
        return true;
    }
}

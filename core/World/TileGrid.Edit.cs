namespace Bounty.Core.World;

public sealed partial class TileGrid
{
    float[]? _wearOf;
    bool[]? _dirtyOf;
    float[] _wear => _wearOf ??= new float[Cells.Length];
    bool[] _dirtyFlag => _dirtyOf ??= new bool[Cells.Length];
    readonly List<int> _dirty = new();

    /// Tiles worn through by damage since the owner last cleared the list.
    public readonly List<(int Index, Mat Was)> Broken = new();
    public IReadOnlyList<int> Dirty => _dirty;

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

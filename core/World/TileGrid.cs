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

public sealed partial class TileGrid
{
    public const int Tile = 8;
    public const int MaxLevel = 8;

    public readonly int W, H;
    public readonly Cell[] Cells;
    static readonly Cell Outside = new() { Mat = Mat.Bedrock };

    public TileGrid(int w, int h)
    {
        W = w;
        H = h;
        Cells = new Cell[w * h];
    }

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
}

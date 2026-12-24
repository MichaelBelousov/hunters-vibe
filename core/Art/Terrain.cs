using Bounty.Core.World;

namespace Bounty.Core.Art;

/// Paints tiles from surface distance and small procedural relief, so carved terrain always gets a lit rim.
public sealed class TerrainPainter
{
    const int T = TileGrid.Tile;
    static readonly Ramp Dirt = new(28, 0.34f, 0.34f), Ice = new(198, 0.5f, 0.66f, false, 0.4f), Crystal = new(292, 0.55f, 0.6f, false, 0.55f);
    static readonly Ramp Obsidian = new(265, 0.28f, 0.22f), Moss = new(112, 0.45f, 0.36f), Glass = new(190, 0.35f, 0.6f), Plate = new(212, 0.14f, 0.38f);
    static readonly Ramp Grate = new(40, 0.22f, 0.44f), Bed = new(235, 0.18f, 0.2f);

    readonly Ramp _rock;
    readonly bool _base;
    readonly ulong _seed;

    public static float RockHue(Theme t) => t switch
    {
        Theme.Cavern => 262, Theme.Fungal => 165, Theme.Flooded => 205, Theme.Ice => 218, Theme.Magma => 8, _ => 225,
    };

    public TerrainPainter(Theme theme, ulong seed)
    {
        _rock = new Ramp(RockHue(theme), theme == Theme.Base ? 0.12f : 0.24f, 0.33f);
        _base = theme == Theme.Base;
        _seed = seed;
    }

    static bool Natural(Mat m) => m is Mat.Rock or Mat.Dirt or Mat.Moss or Mat.Ice or Mat.Obsidian or Mat.Bedrock or Mat.Crystal;
    static bool Opaque(TileGrid g, int x, int y) => !g.In(x, y) || (g.Solid(x, y) && g.At(x, y).Mat != Mat.Glass);

    /// Writes one 8x8 tile into an RGBA buffer at (px,py).
    public void Tile(TileGrid g, int tx, int ty, byte[] rgba, int stride, int px, int py)
    {
        Mat m = g.At(tx, ty).Mat;
        if (m == Mat.Empty)
        {
            for (int y = 0; y < T; y++) Array.Clear(rgba, ((py + y) * stride + px) * 4, T * 4);
            return;
        }
        Span<(float X, float Y)> open = stackalloc (float, float)[25];
        int n = 0;
        if (Mats.Has(m, MatFlags.Solid))
            for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
                if (!Opaque(g, tx + dx, ty + dy)) open[n++] = (dx * T + 3.5f, dy * T + 3.5f);
        bool up = !Opaque(g, tx, ty - 1), down = !Opaque(g, tx, ty + 1), left = !Opaque(g, tx - 1, ty), right = !Opaque(g, tx + 1, ty);

        for (int y = 0; y < T; y++)
        for (int x = 0; x < T; x++)
        {
            int i = ((py + y) * stride + px + x) * 4;
            float dist = 20;
            for (int k = 0; k < n; k++)
            {
                float ox = MathF.Max(0, MathF.Abs(x - open[k].X) - 3.5f), oy = MathF.Max(0, MathF.Abs(y - open[k].Y) - 3.5f);
                dist = MathF.Min(dist, MathF.Sqrt(ox * ox + oy * oy));
            }
            bool cut = Natural(m) && ((up && left && x + y < 2) || (up && right && 7 - x + y < 2) || (down && left && x + 7 - y < 2) || (down && right && 14 - x - y < 2));
            Rgb c = default;
            byte a = 255;
            if (cut) a = 0;
            else (c, a) = Shade(m, tx * T + x, ty * T + y, x, y, dist, up, down, left, right);
            rgba[i] = c.R;
            rgba[i + 1] = c.G;
            rgba[i + 2] = c.B;
            rgba[i + 3] = a;
        }
    }

    (Rgb, byte) Shade(Mat m, int wx, int wy, int x, int y, float dist, bool up, bool down, bool left, bool right)
    {
        float v = 0.6f - MathF.Min(dist, 16) * 0.033f;
        if (up && y < 2) v += 0.26f - y * 0.08f;
        else if (left && x < 1) v += 0.12f;
        if (down && y > 5) v -= 0.16f;
        if (right && x > 6) v -= 0.1f;
        switch (m)
        {
            case Mat.Rock or Mat.Bedrock when !(m == Mat.Bedrock && _base):
                return ((m == Mat.Bedrock ? Bed : _rock).At(v + Cracks(wx, wy, 9, 6), wx, wy), 255);
            case Mat.Dirt:
                return (Dirt.At(v + (Noise.Fbm(_seed, wx / 5f, wy / 4f, 2) - 0.5f) * 0.4f, wx, wy), 255);
            case Mat.Obsidian:
                return (Obsidian.At(v + 0.05f + Cracks(wx, wy, 6, 9) * 1.6f, wx, wy), 255);
            case Mat.Moss:
                float hang = Noise.Value(_seed, wx / 1.7f, 3) * 5;
                return dist < 3 + hang ? (Moss.At(v + (Noise.Value(_seed, wx / 2f, wy / 2f) - 0.5f) * 0.5f, wx, wy), (byte)255) : (Dirt.At(v, wx, wy), (byte)255);
            case Mat.Ice:
                int glint = (wx + wy * 2) % 23;
                return (Ice.At(v + 0.12f + (glint is 0 or 1 or 4 ? 0.28f : 0), wx, wy), 255);
            case Mat.Crystal:
                float f = ((wx * 2 + wy) / 7 + (wx - wy * 2) / 9) % 3 * 0.17f;
                return (Crystal.At(0.38f + MathF.Abs(f) + (up && y < 2 ? 0.2f : 0), wx, wy), 255);
            case Mat.Glass:
                bool edge = x == 0 || y == 0 || x == 7 || y == 7, shine = (x + y) is 5 or 6;
                return (Glass.C[edge ? 4 : 3], (byte)(edge ? 170 : shine ? 130 : 60));
            case Mat.Platform:
                if (y > 3) return (default, (byte)0);
                bool hole = y is 1 or 2 && wx % 4 is 1 or 2;
                return (Grate.C[hole ? 0 : y == 0 ? 5 : 3], (byte)(hole ? 200 : 255));
            default:
                int sx = wx % 24, sy = (wy + wx / 24 % 2 * 8) % 16;
                bool seam = sx == 0 || sy == 0, rivet = sx is 2 or 21 && sy is 2 or 13;
                float p = v + 0.04f + (sx == 1 || sy == 1 ? 0.07f : 0) - (seam ? 0.2f : 0) + (rivet ? 0.16f : 0);
                float rust = Noise.Fbm(_seed + 9, wx / 14f, wy / 9f, 2);
                return ((rust > 0.66f ? Dirt : Plate).At(p, wx, wy), 255);
        }
    }

    /// Blocky relief: each cell of a warped grid gets its own tilt, dropping sharply at the joints.
    float Cracks(int wx, int wy, float w, float h)
    {
        float warp = (Noise.Value(_seed, wx / 7f, wy / 7f) - 0.5f) * 5;
        float gy = (wy + warp) / h, row = MathF.Floor(gy);
        float gx = (wx + warp + (Rng.Hash(_seed, (int)row) & 7)) / w, col = MathF.Floor(gx);
        float fx = gx - col, fy = gy - row, tone = ((Rng.Hash(_seed, (int)row, (int)col) & 255) / 255f - 0.5f) * 0.14f;
        return tone + (fx < 0.13f || fy < 0.17f ? -0.13f : fy < 0.4f ? 0.05f : 0);
    }

    public const int BackSize = 256;

    /// Seamless backdrop, darker and flatter than the playable layer.
    public static byte[] Backdrop(Theme theme, ulong seed)
    {
        var px = new byte[BackSize * BackSize * 4];
        var ramp = new Ramp(RockHue(theme), theme == Theme.Base ? 0.14f : 0.3f, theme == Theme.Base ? 0.17f : 0.15f);
        for (int y = 0; y < BackSize; y++)
        for (int x = 0; x < BackSize; x++)
        {
            float v;
            if (theme == Theme.Base)
            {
                int sx = x % 64, sy = y % 64;
                v = 0.42f - (sx < 2 || sy < 2 ? 0.25f : 0) + (sx == 2 || sy == 2 ? 0.12f : 0);
                ulong panel = Rng.Hash(seed, x / 64, y / 64);
                if (panel % 3 == 0 && sx is > 10 and < 54 && sy is > 14 and < 50) v = sy % 6 < 2 ? 0.12f : 0.34f;
                if (panel % 3 == 1 && sy is > 26 and < 36) v = sy is 27 or 28 ? 0.72f : sy > 33 ? 0.2f : 0.52f;
                v += (Noise.Fbm(seed, x / 32f, y / 32f, 3, 8) - 0.5f) * 0.4f;
            }
            else
            {
                float far = Noise.Fbm(seed, x / 32f, y / 16f, 4, 8);
                float col = Noise.Fbm(seed + 5, x / 16f, y / 64f, 3, 4);
                v = 0.1f + far * 0.55f + (col > 0.56f ? 0.18f : 0) - (col > 0.54f && col <= 0.56f ? 0.12f : 0);
            }
            Rgb c = ramp.At(v, x, y);
            int i = (y * BackSize + x) * 4;
            (px[i], px[i + 1], px[i + 2], px[i + 3]) = (c.R, c.G, c.B, 255);
        }
        return px;
    }
}

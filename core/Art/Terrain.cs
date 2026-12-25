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
    static readonly Ramp Flesh = new(318, 0.3f, 0.34f), Vein = new(8, 0.6f, 0.52f), Root = new(28, 0.3f, 0.42f);
    readonly bool _base, _alive;
    readonly ulong _seed;
    readonly Veins _veins;

    public static float RockHue(Theme t) => t switch
    {
        Theme.Cavern => 262, Theme.Fungal => 165, Theme.Flooded => 205, Theme.Ice => 218, Theme.Magma => 8, Theme.UnoxVein => 318, _ => 225,
    };

    public TerrainPainter(Theme theme, ulong seed)
    {
        _rock = new Ramp(RockHue(theme), theme == Theme.Base ? 0.12f : 0.24f, 0.33f);
        _base = theme == Theme.Base;
        _alive = theme == Theme.UnoxVein;
        _seed = seed;
        _veins = new Veins(seed, 21, 17, 1.75f);
    }

    static readonly Ramp Beam = new(188, 0.9f, 0.66f, true);

    static bool Natural(Mat m) => m is Mat.Rock or Mat.Dirt or Mat.Moss or Mat.Ice or Mat.Obsidian or Mat.Bedrock or Mat.Crystal or Mat.Flesh;
    static bool Opaque(TileGrid g, int x, int y) => !g.In(x, y) || (g.Solid(x, y) && g.At(x, y).Mat is not (Mat.Glass or Mat.Energy));

    /// Paints a whole grid as square RGBA chunks, in row order.
    public byte[][] Chunks(TileGrid g, int size)
    {
        int across = (g.W + size - 1) / size, down = (g.H + size - 1) / size;
        var chunks = new byte[across * down][];
        Parallel.For(0, chunks.Length, i =>
        {
            var px = new byte[size * T * size * T * 4];
            int ox = i % across * size, oy = i / across * size;
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                if (g.In(ox + x, oy + y)) Tile(g, ox + x, oy + y, px, size * T, x * T, y * T);
            chunks[i] = px;
        });
        return chunks;
    }

    /// Writes one 8x8 tile into an RGBA buffer at (px,py).
    public void Tile(TileGrid g, int tx, int ty, byte[] rgba, int stride, int px, int py)
    {
        Mat m = g.At(tx, ty).Mat;
        if (m == Mat.Empty)
        {
            for (int y = 0; y < T; y++) Array.Clear(rgba, ((py + y) * stride + px) * 4, T * 4);
            return;
        }
        if (m == Mat.Ladder)
        {
            int shift = g.At(tx - 1, ty).Mat == Mat.Ladder ? T : 0;
            bool top = g.At(tx, ty - 1).Mat != Mat.Ladder && ty > 0;
            for (int y = 0; y < T; y++)
            for (int x = 0; x < T; x++)
            {
                (Rgb c, byte a) = Rungs(x + shift, ty * T + y, top && y < 2);
                int i = ((py + y) * stride + px + x) * 4;
                (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (c.R, c.G, c.B, a);
            }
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

    /// Steel rungs in bases, planks on rope in caves, sinew in unox ship veins.
    (Rgb, byte) Rungs(int x, int wy, bool lip)
    {
        Ramp r = _alive ? Root : _base ? Grate : Dirt;
        if (lip) return (r.C[(wy & 1) == 0 ? 5 : 3], 255);
        float sway = _base ? 0 : MathF.Sin(wy * (_alive ? 0.23f : 0.11f)) * (_alive ? 1.2f : 0.7f);
        float l = MathF.Abs(x - 2.5f - sway), rr = MathF.Abs(x - 12.5f - (_alive ? -sway : sway));
        if (MathF.Min(l, rr) < 1) return (r.C[x - sway is < 2.5f or (> 11 and < 12.5f) ? 5 : 3], 255);
        int step = _base ? 4 : 6, at = wy % step;
        if (x is < 3 or > 12 || at > 1) return (default, 0);
        return (r.C[at == 0 ? 5 : 2], 255);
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
            case Mat.Flesh or Mat.Bedrock when m == Mat.Flesh || _alive:
                return (Tissue(wx, wy, v, dist), 255);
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
            case Mat.Energy:
                float off7 = MathF.Abs(x - 3.5f), ripple = (wy + (int)off7 * 2) % 6 < 2 ? 1 : 0;
                return off7 < 1 ? (Beam.C[5], (byte)255) : off7 < 2 ? (Beam.C[4], (byte)230) : (Beam.C[3], (byte)(off7 < 3 ? 110 + 60 * ripple : 40 + 60 * ripple));
            case Mat.Platform when _alive:
                float sag = 1.6f + MathF.Sin(wx * 0.5f) * 0.9f + MathF.Sin(wx * 0.19f) * 0.7f, off = y - sag;
                return MathF.Abs(off) > 1.6f ? (default, (byte)0) : (Root.C[off < -0.6f ? 5 : off < 0.7f ? 3 : 1], (byte)255);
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

    /// Fibrous muscle threaded with rounded veins that fade out away from the open tunnel.
    Rgb Tissue(int wx, int wy, float v, float dist)
    {
        float near = MathF.Max(0, 1 - dist / 18);
        var (d, below, r) = _veins.Sample(wx, wy);
        if (d < 1 && r > 0.75f - 0.3f * near) return Vein.At(0.2f + 0.42f * near + 0.1f * r * near - below * 0.24f, wx, wy);
        if (r > 1.1f && (d - 1) * r < 1.6f) v -= below > 0 ? 0.24f : 0.1f;
        float fibre = Noise.Value(_seed + 7, wx / 9f + wy / 5f, wy / 2.4f);
        return Flesh.At(v + 0.03f + (fibre - 0.5f) * 0.24f, wx, wy);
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
        var veins = new Veins(seed, 32, 32, 3.2f, BackSize / 32);
        for (int y = 0; y < BackSize; y++)
        for (int x = 0; x < BackSize; x++)
        {
            float v;
            if (theme == Theme.UnoxVein)
            {
                float rib = MathF.Sin((x + 14 * MathF.Sin(y / 256f * MathF.Tau * 2)) / 256f * MathF.Tau * 5);
                var (d, below, r) = veins.Sample(x, y);
                v = 0.26f + 0.16f * rib + (Noise.Fbm(seed, x / 32f, y / 16f, 3, 8) - 0.5f) * 0.36f;
                if (d < 1) v = 0.5f - below * 0.2f;
                else if ((d - 1) * r < 2) v -= 0.15f;
            }
            else if (theme == Theme.Base)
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

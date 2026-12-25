using System.Numerics;

namespace Bounty.Core.Art;

public readonly record struct Rgb(byte R, byte G, byte B);

/// Six tones from shadow to highlight. Dark tones lean toward blue and light ones toward yellow.
public sealed class Ramp
{
    public const int Steps = 6;
    public readonly Rgb[] C = new Rgb[Steps];
    public readonly bool Glow;

    public Ramp(float hue, float sat, float light, bool glow = false, float spread = 0.62f)
    {
        Glow = glow;
        for (int i = 0; i < Steps; i++)
        {
            float t = i / (Steps - 1f);
            float target = t < 0.5f ? 235 : 55, k = MathF.Abs(t - 0.5f) * 2 * 0.24f;
            float d = ((target - hue + 540) % 360) - 180;
            float s = sat * (1 - 0.35f * MathF.Pow(MathF.Abs(t - 0.5f) * 2, 2));
            C[i] = Hsl(hue + d * k, s, Math.Clamp(light * (1 - spread + 2 * spread * t), 0.03f, 0.95f));
        }
    }

    public static Rgb Hsl(float h, float s, float l)
    {
        h = ((h % 360) + 360) % 360 / 60;
        float c = (1 - MathF.Abs(2 * l - 1)) * s, x = c * (1 - MathF.Abs(h % 2 - 1)), m = l - c / 2;
        var (r, g, b) = (int)h switch { 0 => (c, x, 0f), 1 => (x, c, 0f), 2 => (0f, c, x), 3 => (0f, x, c), 4 => (x, 0f, c), _ => (c, 0f, x) };
        return new Rgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    static readonly float[] Bayer = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

    /// Flat bands, with dither only in a thin strip where two bands meet.
    public static int Band(float v, int steps, int x, int y, float strip = 0.22f)
    {
        float f = Math.Clamp(v, 0, 0.9999f) * steps;
        int i = (int)f;
        float frac = f - i, th = (Bayer[(y & 3) * 4 + (x & 3)] + 0.5f) / 16;
        if (frac > 1 - strip && (frac - (1 - strip)) / (2 * strip) > th) i++;
        else if (frac < strip && 0.5f + frac / (2 * strip) < th) i--;
        return Math.Clamp(i, 0, steps - 1);
    }

    public Rgb At(float v, int x, int y) => C[Band(v, Steps, x, y)];
}

public sealed class Sprite
{
    public readonly int W, H;
    public readonly byte[] Px;
    public Vector2 Pivot;

    public Sprite(int w, int h)
    {
        W = w;
        H = h;
        Px = new byte[w * h * 4];
    }

    public void Set(int x, int y, Rgb c, byte a = 255)
    {
        if ((uint)x >= (uint)W || (uint)y >= (uint)H) return;
        int i = (y * W + x) * 4;
        Px[i] = c.R;
        Px[i + 1] = c.G;
        Px[i + 2] = c.B;
        Px[i + 3] = a;
    }

    public bool Solid(int x, int y) => (uint)x < (uint)W && (uint)y < (uint)H && Px[(y * W + x) * 4 + 3] > 0;
}

/// Shapes described as geometry and baked to pixel art: voxelise, find each pixel's surface and normal, light it,
/// cast shadows, mark depth edges, round to six tones, then colour and outline. x is right, y is down, z faces the viewer.
public sealed class Voxels
{
    readonly int _w, _h, _d;
    readonly byte[] _v;
    readonly List<Ramp> _inks = new() { new Ramp(0, 0, 0) };
    float _cos = 1, _sin, _zoom = 1;
    Vector2 _pivot, _about;

    public Voxels(int w, int h, int d)
    {
        _w = w;
        _h = h;
        _d = d;
        _v = new byte[w * h * d];
    }

    public byte Ink(Ramp r)
    {
        int i = _inks.IndexOf(r);
        if (i >= 0) return (byte)i;
        _inks.Add(r);
        return (byte)(_inks.Count - 1);
    }

    public Voxels Turn(Vector2 pivot, float angle)
    {
        _pivot = pivot;
        _cos = MathF.Cos(angle);
        _sin = MathF.Sin(angle);
        return this;
    }

    /// Scales later shapes about a point, before turning.
    public Voxels Zoom(Vector2 about, float k)
    {
        _about = about;
        _zoom = k;
        return this;
    }

    void Fill(Ramp r, Vector3 lo, Vector3 hi, Func<Vector3, bool> inside)
    {
        byte ink = Ink(r);
        bool turned = _sin != 0 || _cos != 1;
        lo = new Vector3(_about + (new Vector2(lo.X, lo.Y) - _about) * _zoom, lo.Z);
        hi = new Vector3(_about + (new Vector2(hi.X, hi.Y) - _about) * _zoom, hi.Z);
        if (turned)
        {
            Vector2 min = new(1e9f), max = new(-1e9f);
            for (int i = 0; i < 4; i++)
            {
                var p = new Vector2((i & 1) == 0 ? lo.X : hi.X, (i & 2) == 0 ? lo.Y : hi.Y) - _pivot;
                var q = new Vector2(p.X * _cos - p.Y * _sin, p.X * _sin + p.Y * _cos) + _pivot;
                min = Vector2.Min(min, q);
                max = Vector2.Max(max, q);
            }
            lo = new Vector3(min, lo.Z);
            hi = new Vector3(max, hi.Z);
        }
        for (int z = Math.Max(0, (int)lo.Z - 1); z < Math.Min(_d, hi.Z + 1); z++)
        for (int y = Math.Max(0, (int)lo.Y - 1); y < Math.Min(_h, hi.Y + 1); y++)
        for (int x = Math.Max(0, (int)lo.X - 1); x < Math.Min(_w, hi.X + 1); x++)
        {
            var p = new Vector3(x + 0.5f, y + 0.5f, z + 0.5f);
            if (turned)
            {
                float px = p.X - _pivot.X, py = p.Y - _pivot.Y;
                p.X = px * _cos + py * _sin + _pivot.X;
                p.Y = -px * _sin + py * _cos + _pivot.Y;
            }
            p.X = _about.X + (p.X - _about.X) / _zoom;
            p.Y = _about.Y + (p.Y - _about.Y) / _zoom;
            if (inside(p)) _v[(z * _h + y) * _w + x] = ink;
        }
    }

    public Voxels Box(Ramp r, float x0, float y0, float z0, float x1, float y1, float z1)
    {
        Vector3 lo = new(x0, y0, z0), hi = new(x1, y1, z1);
        Fill(r, lo, hi, p => p.X >= lo.X && p.Y >= lo.Y && p.Z >= lo.Z && p.X < hi.X && p.Y < hi.Y && p.Z < hi.Z);
        return this;
    }

    public Voxels Ball(Ramp r, float x, float y, float z, float rx, float ry = 0, float rz = 0)
    {
        Vector3 c = new(x, y, z), k = new(rx, ry == 0 ? rx : ry, rz == 0 ? rx : rz);
        Fill(r, c - k, c + k, p => ((p - c) / k).LengthSquared() <= 1);
        return this;
    }

    public Voxels Tube(Ramp r, float ax, float ay, float az, float bx, float by, float bz, float ra, float rb = 0)
    {
        if (rb == 0) rb = ra;
        Vector3 a = new(ax, ay, az), b = new(bx, by, bz), ab = b - a;
        float m = MathF.Max(ra, rb), len = MathF.Max(0.001f, ab.LengthSquared());
        Fill(r, Vector3.Min(a, b) - new Vector3(m), Vector3.Max(a, b) + new Vector3(m), p =>
        {
            float t = Math.Clamp(Vector3.Dot(p - a, ab) / len, 0, 1), k = ra + (rb - ra) * t;
            return (p - a - ab * t).LengthSquared() <= k * k;
        });
        return this;
    }

    bool Full(int x, int y, int z) => (uint)x < (uint)_w && (uint)y < (uint)_h && (uint)z < (uint)_d && _v[(z * _h + y) * _w + x] != 0;

    static readonly Vector3 Light = Vector3.Normalize(new Vector3(-0.55f, -0.75f, 0.6f));

    public Sprite Bake(Vector2 pivot, bool outline = true)
    {
        var s = new Sprite(_w, _h) { Pivot = pivot };
        var depth = new int[_w * _h];
        for (int y = 0; y < _h; y++)
        for (int x = 0; x < _w; x++)
        {
            int z = _d - 1;
            while (z >= 0 && !Full(x, y, z)) z--;
            depth[y * _w + x] = z;
        }
        for (int y = 0; y < _h; y++)
        for (int x = 0; x < _w; x++)
        {
            int z = depth[y * _w + x];
            if (z < 0) continue;
            Ramp r = _inks[_v[(z * _h + y) * _w + x]];
            if (r.Glow)
            {
                s.Set(x, y, r.C[3]);
                continue;
            }
            Vector3 n = Vector3.Zero;
            for (int dz = -2; dz <= 2; dz++)
            for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
                if (!Full(x + dx, y + dy, z + dz)) n += new Vector3(dx, dy, dz);
            n = n.LengthSquared() < 0.01f ? Vector3.UnitZ : Vector3.Normalize(n);
            float lit = 0.3f + 0.72f * MathF.Max(0, Vector3.Dot(n, Light));
            for (int i = 2; i < 12; i++)
            {
                Vector3 p = new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) + Light * i;
                if (!Full((int)p.X, (int)p.Y, (int)p.Z)) continue;
                lit *= 0.62f;
                break;
            }
            int near = 0;
            if (x > 0) near = Math.Max(near, depth[y * _w + x - 1] - z);
            if (x < _w - 1) near = Math.Max(near, depth[y * _w + x + 1] - z);
            if (y > 0) near = Math.Max(near, depth[(y - 1) * _w + x] - z);
            if (near > 2) lit -= 0.2f;
            s.Set(x, y, r.At(lit, x, y));
        }
        if (outline) Outline(s, depth);
        return s;
    }

    /// One pixel outside the silhouette, taken from the neighbouring part's own darkest tone.
    void Outline(Sprite s, int[] depth)
    {
        for (int y = 0; y < _h; y++)
        for (int x = 0; x < _w; x++)
        {
            if (depth[y * _w + x] >= 0) continue;
            for (int k = 0; k < 4; k++)
            {
                int nx = x + (k == 0 ? 1 : k == 1 ? -1 : 0), ny = y + (k == 2 ? 1 : k == 3 ? -1 : 0);
                if ((uint)nx >= (uint)_w || (uint)ny >= (uint)_h || depth[ny * _w + nx] < 0) continue;
                Rgb c = _inks[_v[(depth[ny * _w + nx] * _h + ny) * _w + nx]].C[0];
                s.Set(x, y, new Rgb((byte)(c.R * 0.6f), (byte)(c.G * 0.6f), (byte)(c.B * 0.7f)));
                break;
            }
        }
    }
}

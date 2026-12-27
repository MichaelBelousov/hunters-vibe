using System.Numerics;

namespace Bounty.Core.Art;

/// Paints the unoxcyte: lumps of wet meat rolling around inside one skin, squeezed into whatever box it is given, crawling on
/// countless little feet, with a pair of lips on the side it reaches out from. Repainted for every frame, since no two are
/// alike.
public sealed class Blob
{
    public const int W = 128, H = 96;
    const int Lumps = 9, Tones = 7;

    /// Where it is, half its size, seconds, how much it lies on the floor rather than hangs on the wall, the direction of its
    /// mouth, and how far that has formed and opened, all up to 1.
    public readonly record struct Pose(Vector2 At, Vector2 Half, float Time, float Lie, float Angle, float Mouth, float Open, bool Flash);

    static readonly Rgb[] Meat = Enumerable.Range(0, Tones).Select(i => Ramp.Hsl(352 - i * 2 + (i > 4 ? 12 : 0), 0.62f - i * 0.03f, 0.1f + i * 0.095f)).ToArray();
    static readonly Rgb[] Lip = Enumerable.Range(0, Tones).Select(i => Ramp.Hsl(350, 0.5f, 0.2f + i * 0.075f)).ToArray();
    static readonly Rgb Throat = Ramp.Hsl(345, 0.7f, 0.06f), Gullet = Ramp.Hsl(350, 0.7f, 0.15f);

    public readonly byte[] Body = new byte[W * H * 4], Lips = new byte[W * H * 4];
    readonly float[] _height = new float[W * H];
    /// How far down each column of it sags to lie on uneven ground.
    public readonly float[] Sag = new float[W];
    readonly Vector4[] _lumps = new Vector4[Lumps];

    /// `inside` says whether a point relative to the middle can be reached without going through a wall.
    public void Paint(in Pose p, Func<float, float, bool> inside)
    {
        Array.Clear(Body);
        Array.Clear(Lips);
        Roll(p);
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++) _height[y * W + x] = Height(x + 0.5f - W / 2f, y + 0.5f - H / 2f - Sag[x], p);
        Feet(p, inside);
        for (int y = 1; y < H - 1; y++)
        for (int x = 1; x < W - 1; x++)
        {
            float h = _height[y * W + x];
            if (h <= 0 || !inside(x + 0.5f - W / 2f, y + 0.5f - H / 2f)) continue;
            Put(Body, x, y, p.Flash ? new Rgb(255, 235, 225) : Skin(x, y, h, p.Time));
        }
        if (p.Mouth > 0.05f) Pucker(p, inside);
    }

    /// The lumps circle slowly, each at its own pace. The last two are the skirts it drags over the floor.
    void Roll(in Pose p)
    {
        for (int i = 0; i < Lumps - 2; i++)
        {
            float a = i * 2.4f + p.Time * (0.35f + i % 3 * 0.16f) * (i % 2 == 0 ? 1 : -1), reach = 0.34f + i % 3 * 0.15f;
            _lumps[i] = new Vector4(MathF.Cos(a) * p.Half.X * reach, MathF.Sin(a) * p.Half.Y * reach, p.Half.Y * (0.42f + i % 4 * 0.06f), 0.75f + i % 2 * 0.2f);
        }
        for (int i = 0; i < 2; i++)
        {
            float side = i * 2 - 1, slosh = MathF.Sin(p.Time * 2.1f + i * 1.9f) * 3;
            _lumps[Lumps - 2 + i] = new Vector4(side * (p.Half.X * (0.5f + 0.22f * p.Lie)) + slosh, p.Half.Y * 0.62f * p.Lie, p.Half.Y * 0.42f, 0.7f);
        }
    }

    /// How thick it is at a point, 0 outside it.
    float Height(float x, float y, in Pose p)
    {
        float a = MathF.Atan2(y / p.Half.Y, x / p.Half.X);
        float wobble = 1 + 0.045f * MathF.Sin(a * 3 + p.Time * 2.3f) + 0.035f * MathF.Sin(a * 5 - p.Time * 3.1f) + 0.02f * MathF.Sin(a * 9 + p.Time * 1.7f)
            + (1 - p.Lie) * (0.1f * MathF.Sin(a * 2 + p.Time * 0.9f) + 0.07f * MathF.Sin(a * 4 - p.Time * 1.3f));
        float ex = MathF.Abs(x) / (p.Half.X * wobble), ey = MathF.Abs(y) / (p.Half.Y * (y > 0 ? 1 + (wobble - 1) * (1 - p.Lie) : wobble));
        // Rounded on top and flat where it lies.
        float k = y > 0 ? 2.3f + 1.7f * p.Lie : 2.3f;
        float skin = 1 - MathF.Pow(MathF.Pow(ex, k) + MathF.Pow(ey, k), 1 / k);
        float h = skin > 0 ? 0.5f + MathF.Sqrt(skin) * 6 : 0;
        foreach (Vector4 l in _lumps)
        {
            float dx = (x - l.X) / l.Z, dy = (y - l.Y) / l.Z, d = 1 - dx * dx - dy * dy;
            if (d > 0 && (skin > 0 || y < p.Half.Y)) h += MathF.Sqrt(d) * l.Z * 0.55f * l.W;
        }
        return y > p.Half.Y && p.Lie > 0.5f ? 0 : h;
    }

    Rgb Skin(int x, int y, float h, float time)
    {
        float Side(int dx, int dy) => _height[(y + dy) * W + x + dx];
        bool rim = Side(1, 0) <= 0 || Side(-1, 0) <= 0 || Side(0, 1) <= 0 || Side(0, -1) <= 0;
        if (rim) return Meat[0];
        var n = Vector3.Normalize(new Vector3(Side(-1, 0) - Side(1, 0), Side(0, -1) - Side(0, 1), 1.5f));
        float light = Vector3.Dot(n, Vector3.Normalize(new Vector3(-0.45f, -0.75f, 0.6f)));
        float shine = Vector3.Dot(n, Vector3.Normalize(new Vector3(-0.3f, -0.6f, 0.9f)));
        if (shine > 0.985f && h > 6) return new Rgb(255, 214, 206);
        // Marbling and veins drift with the flesh.
        float u = x - W / 2f + MathF.Sin(y * 0.16f + time * 0.6f) * 4, v = y - H / 2f + MathF.Sin(x * 0.13f - time * 0.5f) * 4;
        float vein = MathF.Abs(MathF.Sin(u * 0.17f + MathF.Sin(v * 0.21f) * 1.7f));
        float tone = 1.5f + light * 3.6f + ((x + y) % 2 == 0 ? 0.25f : -0.25f);
        if (vein < 0.1f) tone -= 1.3f;
        return Meat[Math.Clamp((int)tone, 1, Tones - 1)];
    }

    const int Spacing = 6, Longest = 13;

    /// Each foot holds on to a spot that stays where it is while the body moves past, until it is out of reach.
    void Feet(in Pose p, Func<float, float, bool> inside)
    {
        int x0 = (int)MathF.Floor((p.At.X - W / 2f) / Spacing), y0 = (int)MathF.Floor((p.At.Y - H / 2f) / Spacing);
        for (int gy = y0; gy <= y0 + H / Spacing; gy++)
        for (int gx = x0; gx <= x0 + W / Spacing; gx++)
        {
            uint hash = (uint)(gx * 73856093 ^ gy * 19349663) * 2654435761u;
            var spot = new Vector2((gx + (hash >> 8 & 255) / 255f) * Spacing, (gy + (hash >> 16 & 255) / 255f) * Spacing) - p.At;
            float phase = (hash >> 24) / 40f, reach = Longest * (0.72f + 0.28f * MathF.Sin(p.Time * 2.6f + phase));
            if (Thick(spot) > 0 || !inside(spot.X, spot.Y) || spot.Y - SagAt(spot.X) < p.Half.Y * (1.6f * p.Lie - 1.4f)) continue;
            Vector2 inward = Vector2.Normalize(new Vector2(-spot.X * p.Half.Y / p.Half.X, SagAt(spot.X) - spot.Y) + new Vector2(0.01f, 0));
            int length = 1;
            while (length <= reach && Thick(spot + inward * length) <= 0) length++;
            if (length > reach) continue;
            Vector2 across = new Vector2(-inward.Y, inward.X) * (MathF.Sin(p.Time * 5 + phase * 3) * length * 0.16f);
            for (int i = 0; i <= length + 1; i++)
            {
                float t = i / (length + 1f);
                Vector2 at = spot + inward * i + across * MathF.Sin(t * MathF.PI);
                if (!inside(at.X, at.Y)) continue;
                Dot(at, Meat[i == 0 ? 4 : t < 0.6f ? 2 : 1]);
                if (i == 0 || t > 0.55f) Dot(at + new Vector2(1, 0), Meat[i == 0 ? 3 : 1]);
            }
        }
    }

    float SagAt(float x) => Sag[Math.Clamp((int)MathF.Floor(x + W / 2f), 0, W - 1)];

    float Thick(Vector2 at)
    {
        int x = (int)MathF.Floor(at.X + W / 2f), y = (int)MathF.Floor(at.Y + H / 2f);
        return x < 0 || y < 0 || x >= W || y >= H ? 0 : _height[y * W + x];
    }

    void Dot(Vector2 at, Rgb c)
    {
        int x = (int)MathF.Floor(at.X + W / 2f), y = (int)MathF.Floor(at.Y + H / 2f);
        if (x >= 0 && y >= 0 && x < W && y < H) Put(Body, x, y, c);
    }

    void Pucker(in Pose p, Func<float, float, bool> inside)
    {
        var dir = new Vector2(MathF.Cos(p.Angle), MathF.Sin(p.Angle));
        var side = new Vector2(-dir.Y, dir.X);
        float edge = 1 / MathF.Max(0.01f, new Vector2(dir.X / p.Half.X, dir.Y / p.Half.Y).Length());
        Vector2 at = dir * (edge - 5 + 7 * p.Mouth);
        at.Y += SagAt(at.X);
        float wide = (6 + 7 * p.Open) * p.Mouth, deep = (3.5f + 3 * p.Open) * p.Mouth, thick = 4.5f * p.Mouth;
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
        {
            Vector2 d = new Vector2(x + 0.5f - W / 2f, y + 0.5f - H / 2f) - at;
            float u = Vector2.Dot(d, dir), v = Vector2.Dot(d, side);
            // Bulges in the middle of each lip and pinches at the corners.
            float fold = 1 + 0.12f * MathF.Sin(v * 1.1f + p.Time * 5);
            float inner = MathF.Sqrt(u * u / (deep * deep) + v * v / (wide * wide));
            float outer = MathF.Sqrt(u * u / MathF.Pow(deep + thick * fold, 2) + v * v / MathF.Pow(wide + thick * 0.8f, 2));
            if (outer > 1 || !inside(d.X + at.X, d.Y + at.Y)) continue;
            if (inner < 1)
            {
                // Wet folds that swallow, one behind the other.
                float gulp = MathF.Sin(inner * 11 + p.Time * 6 + 0.5f * MathF.Sin(v * 0.9f));
                Put(Lips, x, y, inner < 0.35f ? Throat : gulp > 0.55f ? Meat[2] : gulp > -0.2f ? Gullet : Throat);
                continue;
            }
            float ring = (inner - 1) / MathF.Max(0.01f, inner / outer - 1), round = MathF.Sin(Math.Clamp(ring, 0, 1) * MathF.PI);
            float light = -(d.X * 0.45f + d.Y * 0.75f) / (wide + thick);
            Put(Lips, x, y, outer > 0.93f ? Lip[0] : Lip[Math.Clamp((int)(1 + round * 3.4f + light * 2), 0, Tones - 1)]);
        }
    }

    static void Put(byte[] px, int x, int y, Rgb c)
    {
        int i = (y * W + x) * 4;
        (px[i], px[i + 1], px[i + 2], px[i + 3]) = (c.R, c.G, c.B, 255);
    }
}

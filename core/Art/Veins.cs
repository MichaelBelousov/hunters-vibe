using System.Collections.Concurrent;
using System.Numerics;

namespace Bounty.Core.Art;

/// Endless branching veins. Jittered grid nodes each flow to one neighbour in the previous column, so twigs merge into
/// ever thicker trunks and never close into loops.
public sealed class Veins
{
    const int Depth = 6;
    readonly ulong _seed;
    readonly float _w, _h, _thick;
    readonly int _period;
    readonly ConcurrentDictionary<(int, int), Segment> _cache = new();

    readonly record struct Segment(Vector2 A, Vector2 B, float Ra, float Rb);

    /// With a period, the pattern repeats after that many cells in both directions.
    public Veins(ulong seed, float cellW, float cellH, float thick, int period = 0) =>
        (_seed, _w, _h, _thick, _period) = (seed, cellW, cellH, thick, period);

    int Wrap(int v) => _period > 0 ? ((v % _period) + _period) % _period : v;
    ulong Roll(int i, int j) => Rng.Hash(_seed, Wrap(i), Wrap(j));
    int Parent(int i, int j) => j + (int)((Roll(i, j) >> 20) % 3) - 1;

    Vector2 Node(int i, int j)
    {
        ulong r = Roll(i, j);
        return new Vector2((i + 0.15f + 0.7f * (r & 255) / 255f) * _w, (j + 0.1f + 0.8f * (r >> 8 & 255) / 255f) * _h);
    }

    int Flow(int i, int j, int depth)
    {
        int sum = (Roll(i, j) >> 30) % 5 < 2 ? 1 : 0;
        if (depth == 0) return sum;
        for (int d = -1; d <= 1; d++)
            if (Parent(i + 1, j + d) == j) sum += Flow(i + 1, j + d, depth - 1);
        return sum;
    }

    float Radius(int flow) => flow == 0 ? 0 : _thick * (0.25f + 0.32f * MathF.Sqrt(flow));

    Segment At(int i, int j)
    {
        if (_cache.TryGetValue((i, j), out Segment s)) return s;
        int p = Parent(i, j);
        s = new Segment(Node(i, j), Node(i - 1, p), Radius(Flow(i, j, Depth)), Radius(Flow(i - 1, p, Depth)));
        return _cache[(i, j)] = s;
    }

    /// Distance from the nearest vein's axis over its radius (1 is its edge), and how far below the axis the point is.
    public (float Dist, float Below, float Radius) Sample(float x, float y)
    {
        float bx = x + (Noise.Value(_seed + 3, x / _w * 2, y / _w * 2, _period * 2) - 0.5f) * _w * 0.55f;
        float by = y + (Noise.Value(_seed + 4, x / _w * 2, y / _w * 2, _period * 2) - 0.5f) * _w * 0.55f;
        int ci = (int)MathF.Floor(bx / _w), cj = (int)MathF.Floor(by / _h);
        var best = (Dist: 99f, Below: 0f, Radius: 1f);
        var p = new Vector2(bx, by);
        for (int i = ci; i <= ci + 1; i++)
        for (int j = cj - 1; j <= cj + 1; j++)
        {
            Segment s = At(i, j);
            if (s.Ra == 0) continue;
            Vector2 d = s.B - s.A;
            float t = Math.Clamp(Vector2.Dot(p - s.A, d) / MathF.Max(0.01f, d.LengthSquared()), 0, 1);
            float r = s.Ra + (s.Rb - s.Ra) * t;
            Vector2 off = p - (s.A + d * t);
            float k = off.Length() / r;
            if (k < best.Dist) best = (k, off.Y / r, r);
        }
        return best;
    }
}

using System.Numerics;

namespace Bounty.Core;

public sealed class Rng
{
    ulong _s;

    public Rng(ulong seed) => _s = Mix(seed + 0x9E3779B97F4A7C15UL);

    public static ulong Mix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public static ulong Hash(ulong a, long b, long c = 0, long d = 0) =>
        Mix(Mix(Mix(a ^ (ulong)b * 0x9E3779B97F4A7C15UL) ^ (ulong)c * 0xC2B2AE3D27D4EB4FUL) ^ (ulong)d * 0x165667B19E3779F9UL);

    public ulong Next()
    {
        _s += 0x9E3779B97F4A7C15UL;
        return Mix(_s);
    }

    public float Float() => (Next() >> 40) / (float)(1UL << 24);
    public float Range(float lo, float hi) => lo + (hi - lo) * Float();
    public int Range(int lo, int hiExclusive) => hiExclusive <= lo ? lo : lo + (int)(Next() % (ulong)(hiExclusive - lo));
    public bool Chance(float p) => Float() < p;
    public int Sign() => Chance(0.5f) ? 1 : -1;
    public T Pick<T>(IReadOnlyList<T> items) => items[Range(0, items.Count)];
    public Vector2 Dir()
    {
        float a = Range(0f, MathF.Tau);
        return new Vector2(MathF.Cos(a), MathF.Sin(a));
    }

    public void Shuffle<T>(IList<T> items)
    {
        for (int i = items.Count - 1; i > 0; i--)
        {
            int j = Range(0, i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }
}

public static class Noise
{
    static float Lattice(ulong seed, int x, int y, int period)
    {
        if (period > 0)
        {
            x = ((x % period) + period) % period;
            y = ((y % period) + period) % period;
        }
        return (Rng.Hash(seed, x, y) >> 40) / (float)(1UL << 24);
    }

    public static float Value(ulong seed, float x, float y, int period = 0)
    {
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
        float fx = x - ix, fy = y - iy;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        float a = Lattice(seed, ix, iy, period), b = Lattice(seed, ix + 1, iy, period);
        float c = Lattice(seed, ix, iy + 1, period), d = Lattice(seed, ix + 1, iy + 1, period);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
    }

    public static float Fbm(ulong seed, float x, float y, int octaves, int period = 0)
    {
        float sum = 0, amp = 0.5f, norm = 0;
        for (int i = 0; i < octaves; i++)
        {
            sum += Value(seed + (ulong)i, x, y, period) * amp;
            norm += amp;
            amp *= 0.5f;
            x *= 2;
            y *= 2;
            period *= 2;
        }
        return sum / norm;
    }
}

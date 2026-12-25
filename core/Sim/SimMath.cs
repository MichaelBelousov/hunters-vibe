using System.Numerics;
using Bounty.Core.Native;

namespace Bounty.Core.Sim;

/// Maths that comes out bit for bit the same as in sim/. System trigonometry differs between platforms, and
/// Vector2.Lerp and Reflect between processors.
public static class SimMath
{
    public static float Sin(float x) => SimLib.Sin(x);
    public static float Cos(float x) => SimLib.Cos(x);
    public static float Atan2(float y, float x) => SimLib.Atan2(y, x);

    public static Vector2 Polar(float angle) => new(Cos(angle), Sin(angle));
    /// Zero for a zero vector, where Vector2.Normalize gives NaN.
    public static Vector2 Normalize(Vector2 v)
    {
        float len = v.Length();
        return len > 0 ? v / len : Vector2.Zero;
    }

    public static Vector2 Lerp(Vector2 a, Vector2 b, float t) => a + (b - a) * t;

    public static Vector2 Reflect(Vector2 v, Vector2 normal)
    {
        float d = 2 * (v.X * normal.X + v.Y * normal.Y);
        return new Vector2(v.X - d * normal.X, v.Y - d * normal.Y);
    }

    public static Vector2 Rotate(Vector2 v, float angle)
    {
        Vector2 turn = Polar(angle);
        return new Vector2(v.X * turn.X - v.Y * turn.Y, v.X * turn.Y + v.Y * turn.X);
    }

    public static float Pow(float x, int n)
    {
        float v = 1;
        for (int i = 0; i < n; i++) v *= x;
        return v;
    }
}

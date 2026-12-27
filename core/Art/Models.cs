using System.Numerics;
using Bounty.Core.Native;
using Bounty.Core.Sim;
using Bounty.Core.World;

namespace Bounty.Core.Art;

/// First-pass models. Every sprite in the game comes from here, so swapping in reference art means replacing one method.
public static class Models
{
    static readonly Ramp Steel = new(215, 0.12f, 0.5f), Dark = new(225, 0.18f, 0.24f), Gun = new(230, 0.14f, 0.36f), Cloth = new(230, 0.2f, 0.2f);
    static readonly Ramp Cyan = new(185, 0.9f, 0.62f, true), Amber = new(38, 0.95f, 0.6f, true), Red = new(355, 0.9f, 0.6f, true);
    static readonly Ramp Violet = new(275, 0.85f, 0.7f, true), Lime = new(110, 0.8f, 0.6f, true), White = new(50, 0.5f, 0.85f, true);
    static readonly Ramp Frost = new(200, 0.55f, 0.78f, true), Olive = new(82, 0.38f, 0.36f), Tank = new(4, 0.7f, 0.42f), Hazard = new(50, 0.85f, 0.5f), Snow = new(205, 0.18f, 0.72f);
    static readonly Ramp Brass = new(42, 0.5f, 0.45f), Rust = new(18, 0.45f, 0.36f), Bone = new(48, 0.25f, 0.62f);

    public static readonly float[] PlayerHues = { 28, 200, 130, 330, 55, 265, 0, 170 };

    static Vector2 Knee(Vector2 hip, Vector2 foot, float len, int dir)
    {
        Vector2 d = foot - hip;
        float l = MathF.Min(d.Length(), len * 2 - 0.05f), h = MathF.Sqrt(MathF.Max(0, len * len - l * l / 4));
        Vector2 n = d.LengthSquared() < 0.01f ? new Vector2(1, 0) : Vector2.Normalize(new Vector2(d.Y, -d.X));
        return (hip + foot) / 2 + n * h * dir;
    }

    /// anim follows PlayerEnt.Anim: 0 idle, 1 run, 2 air, 3 dash, 4 wall, 5 climb. 6 is walking backwards.
    public static Sprite Player(int color, int anim, int frame)
    {
        var armor = new Ramp(PlayerHues[color % PlayerHues.Length], 0.55f, 0.48f);
        var v = new Voxels(28, 28, 16);
        float ph = frame / 6f * MathF.Tau;
        float bob = anim is 1 or 6 ? MathF.Abs(MathF.Sin(ph)) * -1.2f : anim == 0 && frame % 2 == 1 ? 0.5f : 0;
        float lean = anim switch { 1 => 1.2f, 6 => -1.2f, 3 => 3, 4 => -1, _ => 0 };
        for (int i = 0; i < 2; i++)
        {
            float p = (anim == 6 ? -ph : ph) + i * MathF.PI, z = i == 0 ? 5 : 10;
            var hip = new Vector2(13.5f, 17 + bob);
            Vector2 foot = anim switch
            {
                1 => new Vector2(13.5f + MathF.Cos(p) * 5.5f, 25.5f - MathF.Max(0, -MathF.Sin(p)) * 4),
                6 => new Vector2(13f + MathF.Cos(p) * 4.5f, 25.5f - MathF.Max(0, MathF.Sin(p)) * 2.8f),
                2 => new Vector2(12f + i * 5, 23.5f - i * 2.5f),
                3 => new Vector2(6f + i * 2, 21.5f + i * 2.5f),
                4 => new Vector2(17f - i * 1, 21f + i * 4),
                5 => new Vector2(16f, 23.2f + MathF.Sin(p) * 2.4f),
                _ => new Vector2(11.7f + i * 4, 25.5f),
            };
            Vector2 knee = Knee(hip, foot, 4.6f, 1);
            v.Tube(Cloth, hip.X, hip.Y, z, knee.X, knee.Y, z, 2, 1.8f).Tube(armor, knee.X, knee.Y, z, foot.X, foot.Y - 1, z, 1.9f, 1.5f);
            v.Box(Dark, foot.X - 1.8f, foot.Y - 1.5f, z - 2, foot.X + 2.8f, foot.Y + 0.8f, z + 2);
        }
        float x = 13.5f + lean, y = bob;
        v.Tube(Cloth, 13.5f, 17 + y, 7.5f, x, 11 + y, 7.5f, 3, 3.4f);
        v.Ball(armor, x + 0.4f, 11.8f + y, 8, 4.3f, 3.6f, 4.6f);
        v.Box(Steel, x - 6.5f, 9 + y, 4, x - 3, 15.5f + y, 11).Box(Cyan, x - 6.5f, 11 + y, 11, x - 5, 13 + y, 12);
        v.Ball(armor, x + 0.8f, 5.6f + y, 7.5f, 3.9f, 3.9f, 4).Box(Cyan, x + 2, 4.6f + y, 4, x + 5.4f, 6.8f + y, 11);
        v.Ball(Steel, x, 10.4f + y, 12, 2, 2, 2);
        if (anim == 5) v.Tube(Cloth, x, 10, 13, x + 5, 5 - MathF.Sin(ph) * 2.5f, 13, 1.7f, 1.4f).Ball(Dark, x + 5.5f, 4.5f - MathF.Sin(ph) * 2.5f, 13, 1.7f);
        return v.Bake(new Vector2(13.5f, 17));
    }

    public const int WeaponSize = 56;

    /// Held weapon with its arm, pivoting on the shoulder.
    public static Sprite Weapon(WeaponType w, float angle, float swing = 0)
    {
        const float c = WeaponSize / 2f, z = 5;
        var v = new Voxels(WeaponSize, WeaponSize, 10);
        v.Turn(new Vector2(c, c), angle);
        if (w != WeaponType.None) v.Tube(Cloth, c, c + 1, z, c + 6, c + 1.5f, z, 1.6f).Ball(Dark, c + 6.5f, c + 1.5f, z, 1.8f);
        float g = c + 6;
        WeaponType kind = WeaponInfo.Kind(w);
        if (kind != w)
        {
            bool big = WeaponInfo.Of(w).Hands == 2;
            v.Zoom(new Vector2(g, c), big ? 1.35f : 0.72f);
            if (big) v.Box(Dark, g - 8, c - 0.5f, 3.5f, g - 1, c + 2.5f, 6.5f).Box(Brass, g - 9, c - 1.5f, 3, g - 7.5f, c + 4, 7);
            else v.Box(Dark, g - 1, c, 3.5f, g + 2, c + 6, 6.5f);
        }
        switch (kind)
        {
            case WeaponType.Sidearm:
                v.Box(Gun, g - 1, c - 1.5f, 3, g + 7, c + 1, 7).Box(Dark, g - 1, c, 4, g + 1.5f, c + 4, 6).Box(Amber, g + 5, c - 1, 7, g + 7, c, 8);
                break;
            case WeaponType.MachineGun:
                v.Box(Gun, g - 6, c - 2.5f, 3, g + 8, c + 1.5f, 7).Tube(Steel, g + 8, c - 1.5f, z, g + 15, c - 1.5f, z, 0.8f).Tube(Steel, g + 8, c + 0.8f, z, g + 15, c + 0.8f, z, 0.8f);
                v.Ball(Brass, g + 4, c + 4.5f, z, 4, 4, 3).Ball(Dark, g + 4, c + 4.5f, z + 2.6f, 1.4f).Box(Dark, g - 2, c - 5, 4, g + 4, c - 4, 6).Box(Dark, g + 10, c - 2.6f, 3, g + 12, c + 2, 7);
                break;
            case WeaponType.Shotgun:
                v.Tube(Steel, g, c - 1, z - 1, g + 11, c - 1, z - 1, 1.2f).Tube(Steel, g, c - 1, z + 1.5f, g + 11, c - 1, z + 1.5f, 1.2f);
                v.Box(Rust, g - 6, c - 1.5f, 3, g + 1, c + 2, 7).Box(Rust, g + 4, c, 3, g + 9, c + 2, 7).Box(Dark, g - 1, c, 4, g + 1, c + 4, 6);
                break;
            case WeaponType.Sniper:
                v.Tube(Steel, g, c - 0.5f, z, g + 20, c - 0.5f, z, 0.9f).Box(Gun, g - 8, c - 2, 3, g + 6, c + 2, 7).Box(Steel, g + 18, c - 2, 3, g + 21, c + 1, 7);
                v.Box(Dark, g - 2, c - 5, 4, g + 5, c - 3, 7).Box(Red, g + 5, c - 5, 4, g + 6, c - 3, 7);
                break;
            case WeaponType.Laser:
                v.Box(Steel, g - 3, c - 2, 3, g + 6, c + 1.5f, 7).Tube(Red, g + 6, c, z, g + 11, c, z, 1.2f).Box(Dark, g + 6, c - 2.5f, 3, g + 7.5f, c + 2, 7);
                v.Box(Dark, g + 9, c - 2.5f, 3, g + 10.5f, c + 2, 7).Box(Red, g - 2, c - 1, 7, g + 4, c, 8);
                break;
            case WeaponType.Lightning:
                v.Box(Gun, g - 3, c - 2, 3, g + 4, c + 2, 7).Tube(Brass, g + 4, c, z, g + 11, c, z, 0.9f);
                for (int i = 0; i < 3; i++) v.Ball(i == 2 ? Cyan : Brass, g + 5 + i * 3, c, z, 2.2f - i * 0.2f);
                break;
            case WeaponType.Saber:
                v.Tube(Dark, g - 1, c + 1, z, g + 3, c + 1, z, 1.3f).Tube(Cyan, g + 4, c + 1, z, g + 18, c + 1, z, 1.1f, 0.7f);
                break;
            case WeaponType.Halberd:
                v.Tube(Gun, c - 9, c + 1, z, g + 14, c + 1, z, 1).Tube(Violet, g + 14, c + 1, z, g + 20, c + 1, z, 1.2f, 0.5f);
                v.Ball(Violet, g + 12, c - 2, z, 3.6f, 4.4f, 1.6f).Box(Dark, g + 9, c - 0.5f, 3, g + 15, c + 2.5f, 7);
                break;
            case WeaponType.Nunchuks:
                v.Tube(Amber, g - 1, c + 1, z, g + 5, c + 1, z, 1.3f);
                float a = swing > 0 ? swing : 1.75f;
                Vector2 e = new(g + 7 + MathF.Cos(a) * 8, c + 1 + MathF.Sin(a) * 8);
                v.Tube(Steel, g + 5, c + 1, z, g + 7, c + 1, z, 0.6f).Tube(Amber, g + 7, c + 1, z, e.X, e.Y, z, 1.3f);
                break;
            case WeaponType.Missiles:
                v.Box(Steel, g - 5, c - 4, 2, g + 6, c + 2, 8).Box(Dark, g + 6, c - 3.5f, 2.5f, g + 7, c + 1.5f, 7.5f);
                v.Ball(Red, g + 7, c - 2, z, 1.3f).Ball(Red, g + 7, c + 0.6f, z, 1.3f).Box(Amber, g - 4, c - 1.5f, 8, g + 2, c - 0.5f, 9);
                break;
            case WeaponType.Bombs:
                v.Ball(Dark, g + 3, c + 0.5f, z, 3.4f).Ball(Red, g + 4, c - 0.5f, z + 3, 1.3f);
                break;
            case WeaponType.Napalm:
                v.Tube(Rust, g - 4, c - 0.5f, z, g + 9, c - 0.5f, z, 2.9f).Tube(Dark, g + 9, c - 0.5f, z, g + 12, c - 0.5f, z, 3.4f);
                v.Ball(Brass, g - 3, c + 4, z, 3).Box(Amber, g + 10, c - 1.5f, 8, g + 12, c + 0.5f, 9);
                break;
            case WeaponType.FreezeRay:
                v.Box(Snow, g - 3, c - 1, 3, g + 6, c + 2, 7).Tube(Frost, g - 3, c - 4, z, g + 4, c - 4, z, 2.4f);
                for (int i = 0; i < 3; i++) v.Tube(Snow, g + 6 + i * 2.6f, c + 0.5f, z, g + 7.2f + i * 2.6f, c + 0.5f, z, 1.6f + i * 1.3f);
                v.Ball(Frost, g + 14, c + 0.5f, z, 1.8f);
                break;
            case WeaponType.FlameThrower:
                v.Tube(Dark, g - 3, c - 1, z, g + 17, c - 1, z, 1).Tube(Tank, g - 5, c + 4, z - 1, g + 5, c + 4, z - 1, 2.6f).Tube(Brass, g + 4, c + 3, z, g + 10, c - 1, z, 0.8f);
                v.Box(Gun, g - 3, c - 2, 3, g + 3, c + 1, 7).Ball(Amber, g + 18.5f, c - 1.5f, z, 1.9f);
                break;
            case WeaponType.Grenades:
                v.Ball(Olive, g + 1, c, z, 5, 5, 4).Ball(Dark, g + 1, c, z + 3.5f, 1.8f).Tube(Olive, g + 5, c - 1, z, g + 11, c - 1, z, 2.7f).Tube(Dark, g + 11, c - 1, z, g + 12, c - 1, z, 3.2f);
                v.Box(Rust, g - 9, c - 1, 3.5f, g - 3, c + 2, 6.5f);
                break;
            case WeaponType.Swapper:
                v.Box(Gun, g - 1, c - 1, 3, g + 4, c + 2, 7).Box(Dark, g - 1, c + 1, 4, g + 1.5f, c + 4, 6);
                v.Tube(Steel, g + 3, c, z, g + 6, c - 4, z, 0.9f).Tube(Steel, g + 6, c - 4, z, g + 11, c - 4, z, 0.9f);
                v.Tube(Steel, g + 3, c + 1, z, g + 6, c + 5, z, 0.9f).Tube(Steel, g + 6, c + 5, z, g + 11, c + 5, z, 0.9f).Ball(Violet, g + 9, c + 0.5f, z, 2.7f);
                break;
            case WeaponType.Ricochet:
                v.Box(Gun, g - 1, c, 3, g + 5, c + 2, 7).Box(Dark, g - 1, c + 1, 4, g + 1.5f, c + 4, 6);
                v.Ball(Lime, g + 6, c - 2, z, 4.6f, 4.6f, 1.6f).Ball(Dark, g + 6, c - 2, z + 1.2f, 1.7f);
                break;
            case WeaponType.WallGun:
                v.Box(Snow, g - 1, c - 1, 3, g + 6, c + 2, 7).Box(Dark, g - 1, c + 1, 4, g + 1.5f, c + 4, 6);
                v.Box(Gun, g + 6, c - 7, 3, g + 8, c + 8, 7).Box(Cyan, g + 8, c - 6, 4, g + 9.5f, c + 7, 6);
                break;
            case WeaponType.Mines:
                v.Box(Hazard, g - 1, c - 4, 2, g + 7, c + 3, 8).Box(Dark, g + 1, c - 4, 8, g + 2.5f, c + 3, 9).Box(Dark, g + 4.5f, c - 4, 8, g + 6, c + 3, 9);
                v.Ball(Dark, g + 9.5f, c, z, 1.6f, 3.4f, 3).Ball(Red, g + 11, c, z, 1.3f);
                break;
            case WeaponType.Radar:
                v.Box(Olive, g - 1, c - 4, 3, g + 7, c + 3, 7).Box(Dark, g, c - 3, 7, g + 6, c + 1, 8).Ball(Lime, g + 3, c - 1, 8, 1.6f).Box(Dark, g + 1, c + 3, 4, g + 4, c + 6, 6);
                v.Tube(Steel, g + 7, c - 2, z, g + 11, c - 5, z, 0.8f).Ball(Steel, g + 12, c - 6, z, 1.6f, 4.2f, 3.4f).Ball(Amber, g + 14, c - 6, z, 1.1f);
                break;
            case WeaponType.Scanner:
                v.Box(Snow, g - 1, c - 3, 3, g + 6, c + 2, 7).Box(Cyan, g + 1, c - 2, 7, g + 5, c, 8).Box(Dark, g, c + 2, 4, g + 3, c + 6, 6);
                v.Box(Gun, g + 6, c - 5, 3, g + 8, c + 4, 7).Box(Gun, g + 8, c - 5, 3, g + 12, c - 3.5f, 7).Box(Gun, g + 8, c + 2.5f, 3, g + 12, c + 4, 7).Ball(Cyan, g + 8.5f, c - 0.5f, z, 1.7f);
                break;
        }
        return v.Bake(new Vector2(c, c));
    }

    public static Sprite Creature(Species s, int state, int frame)
    {
        float t = frame / 4f * MathF.Tau, sin = MathF.Sin(t), cos = MathF.Cos(t);
        bool act = state == (int)AiState.Attack, wind = state == (int)AiState.Windup;
        switch (s)
        {
            case Species.Skitter:
            {
                var shell = new Ramp(345, 0.5f, 0.36f);
                var v = new Voxels(24, 16, 14);
                for (int i = 0; i < 3; i++)
                {
                    float w = MathF.Sin(t + i * 2.1f) * 1.8f, x = 7.5f + i * 3.5f;
                    v.Tube(Dark, x, 9, 4, x - 2.5f + w, 14, 2, 0.8f).Tube(Dark, x, 9, 10, x - 2.5f - w, 14, 12, 0.8f);
                }
                v.Ball(shell, 9, 9, 7, 6, 3.6f, 4.5f).Ball(shell, 16, 9.5f, 7, 3.4f, 2.6f, 3.2f).Ball(Amber, 18, 8.8f, 9.5f, 1.1f);
                float m = act ? 2 : 0;
                v.Tube(Bone, 18, 11, 6, 21, 12 + m, 6, 0.8f).Tube(Bone, 18, 10, 8, 21, 9 - m * 0.5f, 8, 0.8f);
                return v.Bake(new Vector2(12, 10));
            }
            case Species.Bulwark:
            {
                var shell = new Ramp(75, 0.28f, 0.36f);
                var hide = new Ramp(20, 0.3f, 0.34f);
                var v = new Voxels(38, 28, 22);
                float low = wind || act ? 2 : 0;
                for (int i = 0; i < 4; i++)
                {
                    float w = MathF.Sin(t + i * 1.7f) * 2, x = 10 + (i % 2) * 14;
                    v.Tube(hide, x, 17, i < 2 ? 5 : 16, x + w, 25, i < 2 ? 5 : 16, 2.4f, 2);
                }
                v.Ball(hide, 16, 15, 11, 11, 6.5f, 8).Ball(shell, 14, 11.5f, 11, 11, 7, 9).Ball(shell, 25, 13 + low, 11, 6.5f, 8, 8.5f);
                for (int i = 0; i < 4; i++) v.Tube(Bone, 6 + i * 5, 6.5f, 11, 5 + i * 5, 3, 11, 1.6f, 0.5f);
                v.Tube(Bone, 29, 15 + low, 13, 35, 11 + low * 2, 13, 1.7f, 0.6f).Ball(Amber, 30, 13 + low, 17.5f, 1.2f);
                return v.Bake(new Vector2(18, 17));
            }
            case Species.VoltJelly:
            {
                var bell = new Ramp(300, 0.45f, 0.55f);
                var v = new Voxels(26, 30, 20);
                float sq = sin * 0.9f + (wind ? 1.5f : 0);
                for (int i = 0; i < 5; i++)
                {
                    float x = 6.5f + i * 3.2f;
                    for (int k = 0; k < 4; k++)
                        v.Tube(k == 3 ? Cyan : bell, x + MathF.Sin(t + k * 0.9f + i) * 1.4f, 13 + k * 3.4f, 10, x + MathF.Sin(t + k * 0.9f + 0.9f + i) * 1.4f, 16.4f + k * 3.4f, 10, 0.8f);
                }
                v.Ball(bell, 13, 9, 10, 8.5f + sq * 0.5f, 7 - sq * 0.5f, 8).Ball(wind ? White : Cyan, 13, 9.5f, 17.4f, 3 + (wind ? 1 : 0), 2.4f, 2);
                return v.Bake(new Vector2(13, 13));
            }
            case Species.Burrower:
            {
                var skin = new Ramp(12, 0.42f, 0.42f);
                var v = new Voxels(28, 26, 16);
                for (int i = 0; i < 6; i++) v.Ball(skin, 5 + i * 3.2f, 20 - i * 2.2f + MathF.Sin(t + i) * 1, 8, 4.4f - MathF.Abs(i - 3) * 0.4f);
                float j = act || wind ? 2.4f : 1;
                v.Ball(Dark, 23, 9, 8, 2.8f).Tube(Bone, 22, 6, 8, 26, 5 - j, 8, 1.1f, 0.5f).Tube(Bone, 22, 12, 8, 26, 12 + j, 8, 1.1f, 0.5f);
                v.Ball(Red, 19, 7, 11.5f, 1.1f);
                return v.Bake(new Vector2(13, 17));
            }
            case Species.Emberback:
            {
                var hide = new Ramp(280, 0.12f, 0.27f);
                var v = new Voxels(32, 24, 18);
                for (int i = 0; i < 4; i++) v.Tube(hide, 9 + (i % 2) * 11, 15, i < 2 ? 4 : 13, 9 + (i % 2) * 11 + MathF.Sin(t + i * 1.6f) * 2, 22, i < 2 ? 4 : 13, 2, 1.6f);
                v.Ball(hide, 14, 13, 9, 10, 6, 7).Ball(hide, 24, 14, 9, 4.5f, 3.8f, 4);
                float g = wind ? 1.6f : 1;
                for (int i = 0; i < 4; i++) v.Ball(i % 2 == 0 ? Amber : new Ramp(14, 0.95f, 0.55f, true), 7 + i * 4.4f, 7.6f + (i % 2), 11, 2 * g, 1.7f * g, 3);
                v.Ball(Amber, 26, 13, 12.5f, 1);
                return v.Bake(new Vector2(16, 15));
            }
            case Species.Rimewing:
            {
                var fur = new Ramp(205, 0.35f, 0.66f);
                var wing = new Ramp(215, 0.5f, 0.52f);
                var v = new Voxels(34, 28, 18);
                float f = act ? 1 : cos;
                v.Tube(wing, 16, 13, 4, 8, 13 - f * 8, 3, 2.2f, 1).Tube(wing, 8, 13 - f * 8, 3, 3, 13 - f * 5, 3, 1.8f, 0.6f);
                v.Ball(fur, 16, 14, 9, 6, 3.8f, 4).Ball(fur, 22, 13, 9, 3.2f).Ball(Cyan, 24, 12.4f, 11, 1.1f).Tube(Bone, 24.5f, 13.5f, 9, 27, 15, 9, 0.9f, 0.4f);
                v.Tube(wing, 15, 13, 14, 9, 13 - f * 9, 15, 2.4f, 1).Tube(wing, 9, 13 - f * 9, 15, 3, 14 - f * 6, 15, 2, 0.6f);
                v.Tube(fur, 11, 15, 9, 5, 17, 9, 2, 0.7f);
                return v.Bake(new Vector2(16, 14));
            }
            case Species.Stalker:
            {
                var skin = new Ramp(190, 0.18f, 0.5f);
                var v = new Voxels(38, 24, 18);
                for (int i = 0; i < 4; i++)
                {
                    float x = i % 2 == 0 ? 11 : 24, z = i < 2 ? 4 : 13, w = MathF.Sin(t + (i % 3) * 2) * 4;
                    var hip = new Vector2(x, 12);
                    var foot = new Vector2(x + (act ? (i % 2 == 0 ? -6 : 6) : w), 21);
                    Vector2 k = Knee(hip, foot, 5.6f, i % 2 == 0 ? 1 : -1);
                    v.Tube(skin, hip.X, hip.Y, z, k.X, k.Y, z, 2, 1.3f).Tube(skin, k.X, k.Y, z, foot.X, foot.Y, z, 1.3f, 1);
                }
                v.Tube(skin, 11, 10, 9, 24, 9.5f, 9, 3.8f, 4.2f).Tube(skin, 11, 10, 9, 2, 6 + sin * 2, 9, 2, 0.7f);
                v.Ball(skin, 29, 8, 9, 4, 3, 3.4f).Tube(skin, 30, 9, 9, 34, 10, 9, 1.8f, 1.1f).Ball(Lime, 30.5f, 7, 12, 1);
                for (int i = 0; i < 4; i++) v.Box(Steel, 12 + i * 3.4f, 5.4f, 7, 14 + i * 3.4f, 7.5f, 11);
                return v.Bake(new Vector2(19, 15));
            }
            case Species.Sentry:
            {
                var v = new Voxels(26, 22, 18);
                v.Ball(Steel, 13, 10, 9, 7, 5.6f, 7).Box(Gun, 6, 8.5f, 2, 20, 10.5f, 16.5f).Ball(wind || act ? White : Red, 18, 10, 13, 2.2f);
                v.Tube(Gun, 13, 5, 9, 13, 1.5f, 9, 0.8f).Ball(frame % 2 == 0 ? Red : Dark, 13, 1.8f, 9, 1.1f);
                v.Tube(Dark, 9, 14, 9, 7, 18, 9, 1.4f, 0.8f).Tube(Dark, 16, 14, 9, 18, 18, 9, 1.4f, 0.8f).Tube(Gun, 18, 13, 13, 24, 13, 13, 1);
                return v.Bake(new Vector2(13, 10));
            }
            case Species.Mosshorn:
            {
                var fur = new Ramp(95, 0.34f, 0.36f);
                var hide = new Ramp(32, 0.32f, 0.42f);
                var v = new Voxels(34, 28, 18);
                float low = wind || act ? 4 : 0;
                for (int i = 0; i < 4; i++) v.Tube(hide, 9 + (i % 2) * 11, 16, i < 2 ? 5 : 12, 9 + (i % 2) * 11 + MathF.Sin(t + (i % 3) * 2) * 2.6f, 25.5f, i < 2 ? 5 : 12, 1.8f, 1.3f);
                v.Ball(hide, 15, 15, 8.5f, 9.5f, 5.4f, 6).Ball(fur, 13.5f, 12.5f, 8.5f, 9, 4.4f, 6.4f).Tube(hide, 22, 13, 8.5f, 26, 9 + low, 8.5f, 3, 2.4f);
                v.Ball(hide, 27, 9 + low, 8.5f, 3.6f, 2.6f, 2.8f).Ball(White, 28, 8.4f + low, 11, 0.9f);
                v.Tube(Bone, 26, 7 + low, 11, 28, 2.5f + low, 12, 1, 0.8f).Tube(Bone, 28, 2.5f + low, 12, 32, 2 + low * 1.4f, 12, 0.8f, 0.4f);
                return v.Bake(new Vector2(16, 18));
            }
            case Species.Shardback:
            {
                var v = new Voxels(42, 32, 16);
                for (int i = 6; i >= 0; i--) ShardbackPart(v, i, 34 - i * 4.4f, 25, 1, false);
                return v.Bake(new Vector2(20, 25));
            }
            case Species.Phage:
            {
                var pale = new Ramp(48, 0.3f, 0.62f);
                var core = new Ramp(345, 0.8f, 0.6f, true);
                var v = new Voxels(26, 26, 20);
                for (int i = 0; i < 8; i++)
                {
                    float a = i / 8f * MathF.Tau + sin * 0.18f, r = (i % 2 == 0 ? 10.5f : 8.5f) + (act ? 1 : 0);
                    float ex = 13 + MathF.Cos(a) * r, ey = 13 + MathF.Sin(a) * r;
                    v.Tube(pale, 13, 13, 9, ex, ey, 9, 1.5f, 0.7f).Ball(core, ex, ey, 9.5f, 1.1f);
                }
                v.Ball(pale, 13, 13, 10, 5.6f, 5.4f + cos * 0.4f, 5.6f).Ball(core, 13, 13, 15, act ? 3 : 2.2f, act ? 3 : 2.2f, 1.6f);
                return v.Bake(new Vector2(13, 13));
            }
            default:
            {
                var skin = new Ramp(165, 0.5f, 0.38f);
                var v = new Voxels(32, 14, 12);
                for (int i = 0; i < 9; i++) v.Ball(skin, 4 + i * 2.7f, 7 + MathF.Sin(t + i * 0.8f) * 2 * (1 - i / 11f), 6, 1.2f + i * 0.27f);
                v.Tube(skin, 14, 5, 6, 10, 2, 6, 1.4f, 0.5f).Ball(Amber, 27, 6.4f, 9, 1.1f).Tube(Bone, 28, 9, 6, 30.5f, 9, 6, 0.8f);
                return v.Bake(new Vector2(15, 7));
            }
        }
    }

    public const int PartAngles = 24, GrowSteps = 4;

    /// One ball of a shardback, 0 being its head, turned away from what it stands on.
    public static Sprite ShardbackPart(int part, int grown, bool lit, float angle)
    {
        var v = new Voxels(36, 36, 16);
        v.Turn(new Vector2(18, 18), angle);
        ShardbackPart(v, part, 18, 18, grown / (float)GrowSteps, lit);
        return v.Bake(new Vector2(18, 18));
    }

    static void ShardbackPart(Voxels v, int part, float x, float y, float grown, bool lit)
    {
        var hide = new Ramp(262, 0.24f, 0.38f);
        var belly = new Ramp(28, 0.3f, 0.5f);
        if (part == 0)
        {
            v.Ball(hide, x, y, 8, 3.8f, 3.7f, 4.4f).Ball(Amber, x + 1.6f, y - 0.6f, 12, 1);
            v.Tube(Bone, x + 2.8f, y + 1.8f, 10, x + 5, y + 3.2f, 10, 0.8f, 0.4f).Tube(hide, x + 0.4f, y - 3, 9, x + 2.8f, y - 6.5f, 9, 0.6f, 0.4f);
            return;
        }
        float r = part switch { 1 => 3.7f, 5 => 3.6f, 6 => 2.9f, _ => 4.1f };
        for (int k = -1; k <= 1; k += 2) v.Tube(belly, x + k * 1.2f, y + r - 1.5f, 8 + k * 3, x + k * 1.4f, y + 4.2f, 8 + k * 3, 0.9f, 0.6f);
        v.Ball(hide, x, y, 8, r, r, 5).Ball(belly, x, y + r * 0.55f, 11, r * 0.55f, 1.4f, 2.4f);
        float tall = part switch { 1 => 7.5f, 2 => 10.5f, 3 => 7, 4 => 11, 5 => 7.5f, _ => 4.5f } * grown, foot = y - r + 1.6f, lean = part % 2 == 0 ? -1.5f : 0.6f;
        var crystal = new Ramp(276, 0.55f, lit ? 0.6f : 0.44f);
        if (tall < 1)
        {
            v.Ball(crystal, x, foot - 0.4f, 8, 1.5f);
            return;
        }
        v.Tube(crystal, x, foot, 8, x + lean * grown, foot - tall, 8, part % 2 == 0 ? 2.3f : 1.6f, 0.5f);
        v.Tube(new Ramp(296, 0.8f, lit ? 0.88f : 0.74f, true), x - 0.6f, foot - 1, 10.5f, x + lean * grown - 0.3f, foot - tall + 1, 9, 0.6f, 0.4f);
    }

    public static Sprite FloraSprite(Flora f, int variant)
    {
        var v = new Voxels(18, 20, 12);
        float k = (variant % 3) * 0.8f;
        switch (f)
        {
            case Flora.GlowCap:
                var cap = new Ramp(168, 0.6f, 0.5f);
                v.Tube(Bone, 9, 18.5f, 6, 9 + k * 0.5f, 9, 6, 1.6f, 1.2f).Ball(cap, 9 + k * 0.5f, 7.5f, 6, 6, 3.6f, 5).Ball(Cyan, 7, 7, 10.5f, 1.1f).Ball(Cyan, 11, 8, 10.5f, 0.9f);
                v.Tube(Bone, 13, 18.5f, 6, 14, 15, 6, 1, 0.8f).Ball(cap, 14, 14, 6, 2.6f, 1.8f, 2.4f);
                break;
            case Flora.FireBulb:
                var leaf = new Ramp(5, 0.35f, 0.32f);
                for (int i = -1; i <= 1; i += 2) v.Tube(leaf, 9, 18, 6, 9 + i * 6, 12 - k, 6, 1.6f, 0.5f);
                v.Ball(new Ramp(22, 0.8f, 0.48f), 9, 11 - k * 0.5f, 6, 4.4f, 5.4f, 4.4f).Ball(Amber, 9, 11, 9.4f, 2, 3, 1.4f);
                break;
            case Flora.FrostLily:
                var petal = new Ramp(200, 0.5f, 0.68f);
                v.Tube(new Ramp(180, 0.3f, 0.35f), 9, 18.5f, 6, 9, 11, 6, 1);
                for (int i = -2; i <= 2; i++) v.Tube(petal, 9, 11, 6, 9 + i * 3.2f, 5 + MathF.Abs(i) * 1.8f - k, 6 + (i & 1), 1.5f, 0.5f);
                v.Ball(White, 9, 10, 8, 1.3f);
                break;
            case Flora.Bladder:
                var sac = new Ramp(322, 0.42f, 0.5f);
                v.Tube(new Ramp(330, 0.35f, 0.32f), 9, 18.5f, 6, 9, 13, 6, 2.2f, 1.6f).Ball(sac, 9, 9, 6, 5.4f + k * 0.4f, 6, 5);
                v.Tube(new Ramp(12, 0.75f, 0.6f, true), 6, 12, 10.6f, 8, 6, 10.8f, 0.7f).Tube(new Ramp(12, 0.75f, 0.6f, true), 8, 9, 11, 12, 7, 10.4f, 0.7f);
                break;
            default:
                var shard = new Ramp(290, 0.5f, 0.6f);
                v.Tube(shard, 9, 18, 6, 9, 5 - k, 6, 2.4f, 0.4f).Tube(shard, 8, 18, 7, 3, 10 + k, 7, 1.8f, 0.4f).Tube(shard, 10, 18, 7, 15, 9, 7, 1.8f, 0.4f);
                v.Ball(Violet, 9, 14, 8.4f, 1);
                break;
        }
        return v.Bake(new Vector2(9, 13));
    }

    public const int GeneratorFrames = 4;

    /// Generator frame 0 is stopped, the rest are the running cycle.
    public static Sprite Prop(EntKind k, int frame)
    {
        switch (k)
        {
            case EntKind.Crate:
            {
                var v = new Voxels(16, 16, 12);
                v.Box(Rust, 1.5f, 2, 0, 14.5f, 15, 10).Box(Steel, 1.5f, 2, 0, 14.5f, 4, 11).Box(Steel, 1.5f, 13, 0, 14.5f, 15, 11);
                v.Box(Steel, 6.5f, 2, 0, 9.5f, 15, 11).Box(Amber, 7, 7, 11, 9, 9, 12);
                return v.Bake(new Vector2(8, 9));
            }
            case EntKind.Lamp when frame == 1:
            {
                var stalk = new Ramp(330, 0.35f, 0.36f);
                var glow = new Ramp(28, 0.75f, 0.68f, true);
                var v = new Voxels(16, 22, 12);
                v.Tube(stalk, 8, 0, 6, 7, 10, 6, 2.2f, 1.1f).Ball(glow, 7, 14, 6, 3.6f, 4.4f, 3.6f);
                v.Tube(stalk, 7, 9, 6, 3.4f, 14, 8, 1.2f, 0.7f).Tube(stalk, 7, 9, 6, 10.8f, 14, 8, 1.2f, 0.7f);
                return v.Bake(new Vector2(8, 4));
            }
            case EntKind.Lamp:
            {
                var v = new Voxels(12, 10, 10);
                v.Box(Dark, 2, 0, 2, 10, 3, 8).Ball(White, 6, 5, 5, 2.6f, 2.6f, 2.6f);
                return v.Bake(new Vector2(6, 4));
            }
            case EntKind.Terminal:
            {
                var v = new Voxels(18, 24, 12);
                v.Box(Gun, 3, 14, 2, 15, 23, 9).Box(Steel, 2, 3, 3, 16, 14, 8).Box(Dark, 3, 4, 8, 15, 13, 9).Box(frame % 2 == 0 ? Lime : Cyan, 4, 5 + frame % 4 * 2, 9, 12, 6 + frame % 4 * 2, 10);
                v.Box(Lime, 4, 11, 9, 9, 12, 10);
                return v.Bake(new Vector2(9, 14));
            }
            case EntKind.Lock:
            {
                var v = new Voxels(18, 26, 12);
                v.Box(Gun, 2, 21, 1, 16, 25, 10).Box(Steel, 4, 4, 2, 14, 22, 9).Box(Hazard, 4, 18, 9, 14, 20, 10).Box(Dark, 5, 6, 9, 13, 14, 10);
                v.Ball(Red, 9, 10, 10, frame % 2 == 0 ? 3 : 2.2f).Tube(Steel, 6, 4, 5, 6, 0, 5, 0.7f).Ball(Red, 6, 0.8f, 5, 1.2f).Tube(Rust, 13, 5, 5, 16, 13, 5, 1).Tube(Rust, 16, 13, 5, 13, 21, 5, 1);
                return v.Bake(new Vector2(9, 15));
            }
            case EntKind.Portal:
            {
                Vector2 h = new(28, 42), mid = h + new Vector2(8, 4);
                var v = new Voxels((int)(h.X * 2) + 16, (int)(h.Y * 2) + 8, 22);
                Ramp lit = frame switch { 0 => Dark, 1 => Violet, _ => Amber };
                float foot = mid.Y + h.Y;
                v.Box(Gun, 10, foot - 6, 0, mid.X * 2 - 10, foot, 18).Box(Steel, 15, foot - 9, 1, mid.X * 2 - 15, foot - 5, 19);
                for (int i = 0; i < 96; i++)
                {
                    float a = i / 96f * MathF.Tau, dx = MathF.Cos(a), dy = MathF.Sin(a);
                    v.Ball(i % 12 < 2 ? Brass : i % 4 == 0 ? Gun : Steel, mid.X + dx * 25, mid.Y - 3 + dy * 36, 8, 4.4f, 4.4f, 6);
                }
                for (int i = 0; i < 12; i++)
                {
                    float a = (i + 0.5f) / 12 * MathF.Tau, dx = MathF.Cos(a), dy = MathF.Sin(a);
                    v.Tube(Rust, mid.X + dx * 23, mid.Y - 3 + dy * 33, 12, mid.X + dx * 29, mid.Y - 3 + dy * 40, 10, 1.8f, 1.2f);
                    v.Ball(lit, mid.X + dx * 25, mid.Y - 3 + dy * 36, 14, 1.9f, 1.9f, 3);
                }
                return v.Bake(mid);
            }
            case EntKind.Generator:
            {
                bool on = frame > 0;
                Ramp core = on ? Violet : Dark;
                var v = new Voxels(52, 42, 16);
                v.Box(Gun, 2, 36, 0, 50, 41, 14).Box(Steel, 4, 33, 1, 48, 37, 13);
                for (int s = 0; s < 2; s++)
                {
                    float x = 4 + s * 33;
                    v.Box(Gun, x, 10, 1, x + 11, 34, 11).Box(Rust, x, 8, 1, x + 11, 11, 12);
                    for (int i = 0; i < 4; i++)
                        v.Box(on && (i + frame) % 3 == 0 ? Amber : Dark, x + 2, 14 + i * 5, 11, x + 9, 16 + i * 5, 12);
                    v.Tube(Brass, x + 5.5f, 9, 6, 26, 3, 6, 1.6f);
                }
                v.Box(Steel, 18, 30, 2, 34, 34, 12).Box(Steel, 18, 5, 2, 34, 9, 12).Ball(core, 26, 19.5f, 7, 6.4f, 9.5f, 5);
                for (int i = 0; i < 3; i++)
                {
                    float y = 13 + (i * 6 + (on ? (frame - 1) * 2 : 0)) % 17;
                    v.Box(Brass, 18, y, 8, 34, y + 1.6f, 13);
                }
                v.Box(Red, 24, 34, 13, 28, 36, 15);
                return v.Bake(new Vector2(26, 24));
            }
            case EntKind.Bank:
            {
                var v = new Voxels(26, 30, 12);
                Ramp glow = frame switch { 0 => Amber, 1 => Red, _ => Cyan };
                v.Box(Gun, 2, 2, 0, 24, 28, 9).Box(Steel, 2, 2, 0, 24, 4, 10).Box(Steel, 2, 26, 0, 24, 28, 10);
                for (int y = 0; y < 5; y++) v.Box(Dark, 5, 6 + y * 4, 9, 21, 8 + y * 4, 10).Box(glow, 6 + (y * 5) % 9, 6 + y * 4, 10, 11 + (y * 5) % 9, 8 + y * 4, 11);
                return v.Bake(new Vector2(13, 15));
            }
            default:
                return new Sprite(1, 1);
        }
    }

    /// The Ledger: a wall of cabinets, dead monitors and cabling around one lens.
    public static Sprite Boss(bool open, int phase)
    {
        var v = new Voxels(130, 150, 20);
        var beige = new Ramp(45, 0.14f, 0.42f);
        v.Box(Gun, 14, 20, 0, 116, 148, 6);
        var rng = new Rng(11);
        for (int col = 0; col < 6; col++)
        {
            float x = 16 + col * 16.6f, top = 24 + MathF.Abs(col - 2.5f) * 7;
            v.Box(col % 2 == 0 ? beige : Steel, x, top, 0, x + 15, 147, 9);
            for (float y = top + 5; y < 140; y += 9)
            {
                int kind = rng.Range(0, 4);
                if (kind == 0)
                    for (int i = 0; i < 4; i++) v.Box(Dark, x + 2, y + i * 2, 9, x + 13, y + 1 + i * 2, 10);
                else if (kind == 1)
                    v.Ball(Dark, x + 4.5f, y + 3, 9, 3, 3, 2).Ball(Dark, x + 10.5f, y + 3, 9, 3, 3, 2);
                else if (kind == 2)
                    for (int i = 0; i < 5; i++) v.Box(rng.Pick(new[] { Amber, Lime, Red, Dark }), x + 2 + i * 2.4f, y + 2, 9, x + 3.4f + i * 2.4f, y + 3.4f, 10);
                else v.Box(Dark, x + 2, y, 9, x + 13, y + 6, 10).Box(Lime, x + 3, y + 1, 10, x + 6 + rng.Range(0, 6), y + 2, 11);
            }
        }
        for (int i = 0; i < 9; i++)
        {
            float x = 10 + i * 13.5f;
            v.Tube(i % 3 == 0 ? Rust : Cloth, x, 148, 8, x + rng.Range(-10f, 10f), 100 + rng.Range(0, 20), 10, 1.8f);
            v.Tube(i % 2 == 0 ? Cloth : Rust, x, 0, 6, x + rng.Range(-6f, 6f), 34, 8, 1.6f);
        }
        const float cx = 65, cy = 60;
        v.Ball(Gun, cx, cy, 8, 25, 25, 7).Ball(Steel, cx, cy, 11, 21, 21, 6).Ball(Dark, cx, cy, 14, 16, 16, 4);
        if (open) v.Ball(phase == 3 ? Red : Amber, cx, cy, 17, 11, 11, 2).Ball(White, cx - 3, cy - 3, 19, 4, 4, 1);
        else
            for (int i = 0; i < 5; i++) v.Box(Steel, cx - 14, cy - 13 + i * 5.4f, 15, cx + 14, cy - 9 + i * 5.4f, 18);
        return v.Bake(new Vector2(cx, cy));
    }

    public static Sprite Pickup(PickupKind k, int item)
    {
        if (k == PickupKind.Weapon) return Weapon((WeaponType)item, 0);
        var v = new Voxels(16, 16, 12);
        switch (k)
        {
            case PickupKind.Medkit:
                v.Box(Bone, 3, 4, 2, 13, 13, 9).Box(Red, 7, 5, 9, 9, 12, 10).Box(Red, 4.5f, 7.5f, 9, 11.5f, 9.5f, 10);
                break;
            case PickupKind.Module:
                v.Box(Gun, 3, 3, 2, 13, 13, 8).Box(new[] { Red, Amber, Cyan, White, Violet, Lime }[item % 6], 5.5f, 5.5f, 8, 10.5f, 10.5f, 9);
                for (int i = 0; i < 3; i++) v.Box(Brass, 1, 4 + i * 3, 4, 15, 5.4f + i * 3, 6);
                break;
            case PickupKind.Part:
                int cut = item % 3;
                v.Box(Bone, cut == 2 ? 6 : 3, cut == 0 ? 5 : 4, 3, cut == 0 ? 9 : 13, cut == 1 ? 9 : 13, 6).Box(GateRamp(ItemInfo.KeyOf(item)), cut == 2 ? 6 : 3, 6, 6, cut == 0 ? 9 : 13, 8, 7);
                if (cut != 1) v.Box(Brass, 7, 9.5f, 6, 8.5f, 11.5f, 7);
                break;
            case PickupKind.Ability when item >= (int)Ability.RedKey:
                v.Box(Bone, 2, 4, 3, 14, 13, 6).Box(GateRamp((Ability)item), 2, 6, 6, 14, 8, 7).Box(Dark, 4, 9.5f, 6, 8, 11.5f, 7).Box(Brass, 10, 9.5f, 6, 12.5f, 11.5f, 7);
                break;
            case PickupKind.Ability:
                v.Ball(Steel, 8, 8, 5, 7, 7, 4).Ball(GateRamp((Ability)item), 8, 8, 8, 4.6f, 4.6f, 3).Ball(White, 6.8f, 6.8f, 11, 1.4f);
                break;
            default:
                switch ((Ingredient)item)
                {
                    case Ingredient.Biomass: v.Ball(new Ramp(110, 0.5f, 0.42f), 8, 9, 6, 4, 3.4f, 3).Ball(Lime, 9, 8, 9, 1.2f); break;
                    case Ingredient.Chitin: v.Ball(new Ramp(345, 0.4f, 0.42f), 8, 9, 6, 4.4f, 2.8f, 3).Tube(Bone, 5, 8, 7, 11, 5, 7, 1, 0.5f); break;
                    case Ingredient.Volatile: v.Ball(new Ramp(22, 0.8f, 0.5f), 8, 9, 6, 3.4f).Ball(Amber, 8, 8.5f, 9, 1.5f); break;
                    case Ingredient.Crystal: v.Tube(new Ramp(195, 0.55f, 0.62f), 6, 12, 6, 10, 4, 6, 2.4f, 0.6f); break;
                    default: v.Box(new Ramp(140, 0.4f, 0.34f), 4, 5, 4, 12, 12, 6).Box(Brass, 6, 7, 6, 9, 10, 7).Box(Dark, 9.5f, 6, 6, 11, 8, 7); break;
                }
                break;
        }
        return v.Bake(new Vector2(8, 8));
    }

    public static Ramp GateRamp(Ability a) => a switch
    {
        Ability.PhaseDash => Cyan, Ability.RocketJump or Ability.CorePower => Violet, Ability.PowerJump => Hazard, Ability.Jetpack => Frost, Ability.ThermalShell => Amber,
        Ability.RedKey or Ability.Clearance => Red, Ability.GreenKey => Lime, _ => White,
    };

    public const int GearCell = 18;

    /// Inventory picture of worn gear: one plate cut to the item's shape, with details that say what it does.
    public static Sprite Gear(PickupKind kind, int sub)
    {
        Outline shape = SimLib.Shape(kind, sub, 0);
        const int c = GearCell;
        int w = shape.W, h = shape.H;
        var v = new Voxels(w * c, h * c, 14);
        bool On(int x, int y) => shape.Has(x, y);
        Ramp body = kind == PickupKind.Ability ? Steel : (Module)sub switch { Module.Plating => Gun, Module.Vital => Cloth, Module.Servo => Rust, _ => Steel };
        Ramp lit = kind == PickupKind.Ability ? GateRamp((Ability)sub) : new[] { Red, Amber, Cyan, White, Violet, Lime }[sub % 6];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (!On(x, y)) continue;
            float x0 = x * c + (On(x - 1, y) ? 0 : 3), x1 = (x + 1) * c - (On(x + 1, y) ? 0 : 3);
            float y0 = y * c + (On(x, y - 1) ? 0 : 3), y1 = (y + 1) * c - (On(x, y + 1) ? 0 : 3);
            float cx = (x + 0.5f) * c, cy = (y + 0.5f) * c;
            v.Box(body, x0, y0, 1, x1, y1, 7);
            if (kind == PickupKind.Ability && (Ability)sub is Ability.RocketJump or Ability.PowerJump)
                v.Box(Dark, x0, cy - 5, 7, x1, cy - 2, 9).Box(lit, x0, y1 - 3, 7, x1, y1 - 1, 9);
            else if (kind == PickupKind.Ability && sub == (int)Ability.Jetpack)
                v.Tube(Gun, cx, y0 + 2, 8, cx, y1 - 2, 8, 5).Box(lit, cx - 3, y == 0 ? y0 + 1 : y1 - 4, 10, cx + 3, y == 0 ? y0 + 4 : y1 - 1, 13);
            else if (kind == PickupKind.Module && sub == (int)Module.Plating)
                v.Ball(Steel, (x == 0 ? x1 : x0), cy, 5, 11, 7.5f, 6).Box(lit, x == 0 ? x0 + 2 : x1 - 4, cy - 1, 7, x == 0 ? x0 + 4 : x1 - 2, cy + 1, 10);
            else if (kind == PickupKind.Module && sub == (int)Module.Servo)
                v.Ball(Gun, cx, cy, 6, 5, 5, 5).Ball(lit, cx, cy, 10, 2).Tube(Brass, cx - 4, y0, 8, cx - 4, y1, 8, 1);
            else if (kind == PickupKind.Module && sub == (int)Module.Overclock)
                for (int i = 0; i < 4; i++) v.Box(i % 2 == 0 ? Brass : lit, x0 + 1, y0 + 1 + i * 3.6f, 6, x1 - 1, y0 + 3 + i * 3.6f, 10);
            else v.Box(Dark, cx - 5, cy - 5, 7, cx + 5, cy + 5, 8).Ball(lit, cx, cy, 9, 3.4f, 3.4f, 3);
        }
        return v.Bake(new Vector2(w * c / 2f, h * c / 2f));
    }

    public static Sprite Shot(ShotKind k)
    {
        var v = new Voxels(16, 12, 8);
        switch (k)
        {
            case ShotKind.Missile or ShotKind.Seeker:
                v.Tube(k == ShotKind.Missile ? Steel : Dark, 4, 6, 4, 11, 6, 4, 1.7f, 1.2f).Ball(Red, 12, 6, 4, 1.4f).Ball(Amber, 3, 6, 4, 1.3f);
                break;
            case ShotKind.Bomb: v.Ball(Dark, 8, 6, 4, 3.6f).Ball(Red, 8.5f, 5, 6.8f, 1.3f); break;
            case ShotKind.Napalm: v.Ball(Rust, 8, 6, 4, 3).Ball(Amber, 8, 6, 6, 1.8f); break;
            case ShotKind.Ember: v.Ball(Amber, 8, 6, 4, 2); break;
            case ShotKind.Orb: v.Ball(new Ramp(330, 0.9f, 0.55f, true), 8, 6, 4, 3).Ball(White, 8, 6, 6.5f, 1.5f); break;
            case ShotKind.IceShard: v.Tube(new Ramp(200, 0.6f, 0.75f, true), 4, 6, 4, 11, 6, 4, 1.3f, 0.5f); break;
            case ShotKind.Shard: v.Tube(new Ramp(286, 0.75f, 0.66f, true), 3, 6, 4, 12, 6, 4, 1.5f, 0.5f); break;
            case ShotKind.Bolt: v.Tube(Red, 5, 6, 4, 11, 6, 4, 0.9f); break;
            case ShotKind.Flame: v.Ball(Amber, 8, 6, 4, 2.6f).Ball(White, 8.5f, 6, 6, 1.3f); break;
            case ShotKind.Grenade: v.Ball(Olive, 8, 6, 4, 3).Box(Brass, 7, 2, 3, 9, 4, 5); break;
            case ShotKind.Swap: v.Ball(Violet, 8, 6, 4, 3).Ball(White, 8, 6, 6.5f, 1.4f); break;
            case ShotKind.Disc: v.Ball(Lime, 8, 6, 4, 3.4f, 2, 3); break;
            case ShotKind.WallSeed: v.Box(Cyan, 7, 2, 3, 9, 10, 5); break;
            case ShotKind.Mine: v.Ball(Hazard, 8, 6, 4, 4, 2.4f, 4).Ball(Dark, 8, 5, 6, 2.2f, 1.6f, 2); break;
            default: v.Tube(Amber, 6, 6, 4, 10, 6, 4, 0.7f); break;
        }
        return v.Bake(new Vector2(8, 6), k is ShotKind.Missile or ShotKind.Seeker or ShotKind.Bomb or ShotKind.Grenade or ShotKind.Mine);
    }
}

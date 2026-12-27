using Bounty.Core.Art;
using Bounty.Core.Sim;
using Godot;
using Sprite = Bounty.Core.Art.Sprite;

namespace Bounty;

public readonly record struct Pic(ImageTexture Tex, Vector2 Pivot);

/// Bakes sprites on first use and keeps the textures.
public static class SpriteBank
{
    public const int WeaponAngles = 32;
    static readonly Dictionary<(int Kind, int A, int B, int C), Pic> Cache = new();

    public static ImageTexture Texture(int w, int h, byte[] rgba) =>
        ImageTexture.CreateFromImage(Image.CreateFromData(w, h, false, Image.Format.Rgba8, rgba));

    static Pic Get((int, int, int, int) key, Func<Sprite> bake)
    {
        if (Cache.TryGetValue(key, out Pic p)) return p;
        Sprite s = bake();
        return Cache[key] = new Pic(Texture(s.W, s.H, s.Px), new Vector2(s.Pivot.X, s.Pivot.Y));
    }

    public static Pic Player(int color, int anim, float time)
    {
        int f = anim is 1 or 6 ? (int)(time * 12) % 6 : anim == 0 ? (int)(time * 1.6f) % 2 : 0;
        return Get((0, color, anim, f), () => Models.Player(color, anim, f));
    }

    public static Pic Weapon(WeaponType w, float angle, float time, bool active)
    {
        int step = (int)MathF.Round(angle / MathF.Tau * WeaponAngles) & (WeaponAngles - 1);
        int swing = w == WeaponType.Nunchuks && active ? (int)(time * 30) % 8 + 1 : 0;
        return Get((1, (int)w, step, swing), () => Models.Weapon(w, step * MathF.Tau / WeaponAngles, swing / 8f * MathF.Tau));
    }

    public static Pic Creature(Species s, int state, float time)
    {
        int f = (int)(time * 8) % 4, st = state is (int)AiState.Windup or (int)AiState.Attack ? state : 0;
        return Get((2, (int)s, st, f), () => Models.Creature(s, st, f));
    }

    public static Pic ShardbackPart(int part, float grown, bool lit, float angle)
    {
        int step = Mathf.PosMod((int)MathF.Round(angle / MathF.Tau * Models.PartAngles), Models.PartAngles), size = part == 0 ? 0 : (int)(grown * Models.GrowSteps);
        return Get((9, part, step, size * 2 + (lit ? 1 : 0)), () => Models.ShardbackPart(part, size, lit, step * MathF.Tau / Models.PartAngles));
    }

    public static Pic Flora(Flora f, int variant) => Get((3, (int)f, variant % 3, 0), () => Models.FloraSprite(f, variant));
    public static Pic Prop(EntKind k, int frame) => Get((4, (int)k, frame, 0), () => Models.Prop(k, frame));
    public static Pic Boss(bool open, int phase) => Get((5, open ? 1 : 0, open ? phase : 0, 0), () => Models.Boss(open, phase));
    public static Pic Pickup(PickupKind k, int item) => Get((6, (int)k, item, 0), () => Models.Pickup(k, item));
    public static Pic Shot(ShotKind k) => Get((7, (int)k, 0, 0), () => Models.Shot(k));

    /// Trimmed picture for an inventory cell. One-handed guns lie diagonally to fit a single cell.
    public static Pic Icon(PickupKind k, int item) => Get((8, (int)k, item, 0), () => ItemInfo.IsGear(k, item) ? Models.Gear(k, item)
        : Trim(k != PickupKind.Weapon ? Models.Pickup(k, item) : Models.Weapon((WeaponType)item, WeaponInfo.Of((WeaponType)item).Hands == 1 ? -MathF.PI / 4 : 0)));

    static Sprite Trim(Sprite s)
    {
        int x0 = s.W, y0 = s.H, x1 = 0, y1 = 0;
        for (int y = 0; y < s.H; y++)
        for (int x = 0; x < s.W; x++)
            if (s.Px[(y * s.W + x) * 4 + 3] > 0) (x0, y0, x1, y1) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x), Math.Max(y1, y));
        s.Pivot = new System.Numerics.Vector2((x0 + x1 + 1) / 2, (y0 + y1 + 1) / 2);
        return s;
    }

    public static Color Col(Rgb c, float a = 1) => new(c.R / 255f, c.G / 255f, c.B / 255f, a);
}

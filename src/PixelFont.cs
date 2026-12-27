using Godot;

namespace Bounty;

public static class PixelFont
{
    public const int Size = 8;

    /// 5x7 glyphs for ASCII 32..126, one byte per column, low bit at the top.
    const string Glyphs =
        "0000000000 00005F0000 0007000700 147F147F14 242A7F2A12 2313086462 3649562050 0008070300 001C224100 0041221C00 2A1C7F1C2A " +
        "08083E0808 0080703000 0808080808 0000606000 2010080402 3E5149453E 00427F4000 7249494946 2141494D33 1814127F10 2745454539 " +
        "3C4A494931 4121110907 3649494936 464949291E 0000140000 0040340000 0008142241 1414141414 0041221408 0201590906 3E415D594E " +
        "7C1211127C 7F49494936 3E41414122 7F4141413E 7F49494941 7F09090901 3E41415173 7F0808087F 00417F4100 2040413F01 7F08142241 " +
        "7F40404040 7F021C027F 7F0408107F 3E4141413E 7F09090906 3E4151215E 7F09192946 2649494932 03017F0103 3F4040403F 1F2040201F " +
        "3F4038403F 6314081463 0304780403 6159494D43 007F414141 0204081020 004141417F 0402010204 4040404040 0003070800 2054547840 " +
        "7F28444438 3844444428 384444287F 3854545418 00087E0902 18A4A49C78 7F08040478 00447D4000 2040403D00 7F10284400 00417F4000 " +
        "7C04780478 7C08040478 3844444438 FC18242418 18242418FC 7C08040408 4854545424 04043F4424 3C4040207C 1C2040201C 3C4030403C " +
        "4428102844 4C9090907C 4464544C44 0008364100 0000770000 0041360800 0201020402";

    static FontFile? _font;

    public static FontFile Font => _font ??= Build();

    static FontFile Build()
    {
        string[] g = Glyphs.Split(' ');
        const int cols = 16, cw = 6, ch = 9;
        Image img = Image.CreateEmpty(cols * cw, (g.Length + cols - 1) / cols * ch, false, Image.Format.Rgba8);
        var f = new FontFile
        {
            FixedSize = Size, Antialiasing = TextServer.FontAntialiasing.None, Hinting = TextServer.Hinting.None,
            SubpixelPositioning = TextServer.SubpixelPositioning.Disabled, GenerateMipmaps = false,
        };
        for (int i = 0; i < g.Length; i++)
            for (int x = 0; x < 5; x++)
            {
                int bits = Convert.ToInt32(g[i].Substring(x * 2, 2), 16);
                for (int y = 0; y < 8; y++)
                    if ((bits >> y & 1) != 0) img.SetPixel(i % cols * cw + x, i / cols * ch + y, Colors.White);
            }
        var size = new Vector2I(Size, 0);
        f.SetTextureImage(0, size, 0, img);
        f.SetCacheAscent(0, Size, 7);
        f.SetCacheDescent(0, Size, 2);
        for (int i = 0; i < g.Length; i++)
        {
            int c = i + 32;
            f.SetGlyphAdvance(0, Size, c, new Vector2(i == 0 ? 4 : cw, 0));
            f.SetGlyphOffset(0, size, c, new Vector2(0, -7));
            f.SetGlyphSize(0, size, c, new Vector2(cw, ch));
            f.SetGlyphUVRect(0, size, c, new Rect2(i % cols * cw, i / cols * ch, cw, ch));
            f.SetGlyphTextureIdx(0, size, c, 0);
        }
        return f;
    }

    public static void Text(this CanvasItem ci, Vector2 at, string s, Color c, HorizontalAlignment align = HorizontalAlignment.Left)
    {
        float w = Width(s);
        if (align == HorizontalAlignment.Center) at.X -= MathF.Round(w / 2);
        else if (align == HorizontalAlignment.Right) at.X -= w;
        at = at.Round();
        ci.DrawString(Font, at + Vector2.One, s, HorizontalAlignment.Left, -1, Size, new Color(0, 0, 0, c.A * 0.8f));
        ci.DrawString(Font, at, s, HorizontalAlignment.Left, -1, Size, c);
    }

    /// Breaks text between words so that no line is wider than this.
    public static IEnumerable<string> Wrap(string s, float width)
    {
        string line = "";
        foreach (string word in s.Split(' '))
        {
            string longer = line.Length > 0 ? $"{line} {word}" : word;
            if (line.Length > 0 && Width(longer) > width)
            {
                yield return line;
                line = word;
            }
            else line = longer;
        }
        if (line.Length > 0) yield return line;
    }

    public static float Width(string s) => s.Length * 6 - s.Count(c => c == ' ') * 2;
}

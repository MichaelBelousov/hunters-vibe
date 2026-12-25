using Godot;

namespace Bounty;

public static class Ui
{
    public static readonly Color Ink = new(0.86f, 0.9f, 0.96f), Dim = new(0.5f, 0.56f, 0.68f), Gold = new(1, 0.76f, 0.32f), Bad = new(1, 0.42f, 0.36f);
    static Theme? _theme;

    /// Green when new, through amber, to red just before it breaks.
    public static Color WearColor(float k) => Color.FromHsv(Math.Clamp(k, 0, 1) * 0.34f, 0.78f, 0.92f);

    public static void Wear(CanvasItem on, Vector2 at, float width, float k, float alpha = 1)
    {
        on.DrawRect(new Rect2(at, new Vector2(width, 2)), new Color(0.02f, 0.02f, 0.04f, alpha));
        on.DrawRect(new Rect2(at, new Vector2(MathF.Ceiling(width * Math.Clamp(k, 0, 1)), 2)), new Color(WearColor(k), alpha));
    }

    static StyleBoxFlat Box(Color fill, Color line, int pad = 3) => new()
    {
        BgColor = fill, BorderColor = line, BorderWidthBottom = 1, BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1,
        ContentMarginLeft = pad + 2, ContentMarginRight = pad + 2, ContentMarginTop = pad, ContentMarginBottom = pad - 1, AntiAliasing = false,
    };

    public static Theme Theme => _theme ??= Build();

    static Theme Build()
    {
        var t = new Theme { DefaultFont = PixelFont.Font, DefaultFontSize = PixelFont.Size };
        Color fill = new(0.1f, 0.11f, 0.17f, 0.96f), line = new(0.28f, 0.32f, 0.44f);
        t.SetStylebox("normal", "Button", Box(fill, line));
        t.SetStylebox("hover", "Button", Box(new Color(0.18f, 0.2f, 0.3f), Gold));
        t.SetStylebox("pressed", "Button", Box(new Color(0.3f, 0.24f, 0.14f), Gold));
        t.SetStylebox("disabled", "Button", Box(new Color(0.07f, 0.07f, 0.1f, 0.9f), new Color(0.16f, 0.18f, 0.24f)));
        t.SetStylebox("focus", "Button", new StyleBoxEmpty());
        t.SetColor("font_color", "Button", Ink);
        t.SetColor("font_hover_color", "Button", Gold);
        t.SetColor("font_disabled_color", "Button", new Color(0.36f, 0.4f, 0.48f));
        t.SetStylebox("normal", "LineEdit", Box(new Color(0.04f, 0.04f, 0.07f), line));
        t.SetStylebox("focus", "LineEdit", Box(new Color(0.04f, 0.04f, 0.07f), Gold));
        t.SetColor("font_color", "LineEdit", Ink);
        t.SetColor("font_color", "Label", Ink);
        t.SetStylebox("panel", "PanelContainer", Box(new Color(0.05f, 0.055f, 0.09f, 0.94f), line, 8));
        t.SetConstant("separation", "VBoxContainer", 3);
        t.SetConstant("separation", "HBoxContainer", 4);
        return t;
    }

    public static Label Label(string text, Color? c = null, HorizontalAlignment a = HorizontalAlignment.Left)
    {
        var l = new Label { Text = text, HorizontalAlignment = a };
        if (c is { } col) l.AddThemeColorOverride("font_color", col);
        return l;
    }

    public static Button Button(string text, Action pressed, bool enabled = true, string sound = "click")
    {
        var b = new Button { Text = text, Disabled = !enabled, Alignment = HorizontalAlignment.Left, FocusMode = Control.FocusModeEnum.None };
        b.Pressed += () => Sounds.Play(b, sound);
        b.Pressed += pressed;
        return b;
    }

    /// Centered panel holding a column that callers fill.
    public static (Control Root, VBoxContainer Column) Panel(float width)
    {
        var root = new CenterContainer { Theme = Theme, MouseFilter = Control.MouseFilterEnum.Stop };
        root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(width, 0) };
        var col = new VBoxContainer();
        panel.AddChild(col);
        root.AddChild(panel);
        return (root, col);
    }
}

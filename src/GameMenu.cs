using Bounty.Core.Net;
using Godot;

namespace Bounty;

/// Everything that is not the game itself, behind tabs. Each tab is laid out in screen coordinates and moved down to make
/// room for them.
public partial class GameMenu : Control
{
    public static readonly string[] Tabs = { "inventory", "logs", "players", "settings", "exit" };
    public static readonly Vector2 Shift = new(0, 9);
    readonly GameClient _c;
    readonly Action _close, _leave;
    readonly List<Button> _buttons = new();
    Control? _page;

    public string Tab { get; private set; } = "";

    public GameMenu(GameClient c, Action close, Action leave)
    {
        (_c, _close, _leave) = (c, close, leave);
        Theme = Ui.Theme;
        MouseFilter = MouseFilterEnum.Stop;
        SetAnchorsPreset(LayoutPreset.FullRect);
        var bar = new HBoxContainer { Position = new Vector2(InventoryPanel.Frame.Position.X, 3) };
        bar.AddThemeConstantOverride("separation", 2);
        foreach (string tab in Tabs)
        {
            Button b = Ui.Button(tab.ToUpperInvariant(), () => Show(tab));
            b.CustomMinimumSize = new Vector2(60, 0);
            _buttons.Add(b);
            bar.AddChild(b);
        }
        AddChild(bar);
    }

    public void Show(string tab)
    {
        if (tab == Tab) return;
        Tab = tab;
        _page?.QueueFree();
        _page = tab switch
        {
            "inventory" => new InventoryPanel(_c),
            "logs" => new LogsPanel(_c),
            "players" => new PlayersPanel(_c),
            "settings" => Inset(new ControlsPanel()),
            _ => Exit(),
        };
        AddChild(_page);
        MoveChild(_page, 0);
        _page.Position = Shift;
        for (int i = 0; i < Tabs.Length; i++)
        {
            if (Tabs[i] == tab) _buttons[i].AddThemeColorOverride("font_color", Ui.Gold);
            else _buttons[i].RemoveThemeColorOverride("font_color");
        }
    }

    static Control Inset(Control content)
    {
        var page = new Control { MouseFilter = MouseFilterEnum.Ignore };
        content.Position = InventoryPanel.Frame.Position + new Vector2(8, 8);
        page.AddChild(content);
        return page;
    }

    Control Exit()
    {
        var col = new VBoxContainer { CustomMinimumSize = new Vector2(120, 0) };
        col.AddChild(Ui.Button("RESUME", _close));
        col.AddChild(Ui.Button("LEAVE", _leave));
        col.AddChild(Ui.Button("QUIT", () => GetTree().Quit()));
        return Inset(col);
    }

    public override void _Draw()
    {
        var frame = new Rect2(InventoryPanel.Frame.Position + Shift, InventoryPanel.Frame.Size);
        DrawRect(new Rect2(Vector2.Zero, new Vector2(Size.X, frame.Position.Y)), new Color(0.02f, 0.02f, 0.04f, 0.92f));
        DrawRect(frame, new Color(0.05f, 0.055f, 0.09f, 0.95f));
        DrawRect(frame, new Color(0.28f, 0.32f, 0.44f), false);
        this.Text(new Vector2(frame.End.X, 14), "THE WORLD IS NOT PAUSED", Ui.Dim, HorizontalAlignment.Right);
    }
}

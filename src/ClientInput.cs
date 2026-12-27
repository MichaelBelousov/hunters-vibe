using Bounty.Core.Sim;
using Godot;

namespace Bounty;

/// Turns input events into button state. It listens to events instead of polling the Input singleton so that several
/// clients can share one process, each fed through its own viewport.
public partial class ClientInput : Node
{
    static readonly (string Name, Btn Btn)[] Buttons =
    {
        ("left", Btn.Left), ("right", Btn.Right), ("up", Btn.Up), ("down", Btn.Down), ("jump", Btn.Jump), ("dash", Btn.Dash),
        ("interact", Btn.Interact), ("detonate", Btn.Detonate), ("heal", Btn.Heal),
        ("fire_left", Btn.FireL), ("fire_right", Btn.FireR),
    };

    static readonly string[] UiActions = { "inventory", "players", "map", "menu", "console", "layout_1", "layout_2", "layout_3", "layout_4", "layout_5" };

    Btn _tapped;
    public Btn Held { get; private set; }
    public Vector2 Mouse { get; private set; } = new(300, 135);
    /// While a text field has the keyboard only closing it still works.
    public bool Typing { get; set; }
    public event Action<string>? UiPressed;
    public event Action<int>? Scrolled;

    /// Held buttons plus anything tapped since the last call, so presses shorter than a tick still count.
    public Btn Take()
    {
        Btn b = Held | _tapped;
        _tapped = Btn.None;
        return b;
    }

    public void Clear() => Held = _tapped = Btn.None;

    public override void _Input(InputEvent e)
    {
        if (e is InputEventMouseMotion m) Mouse = m.Position;
        if (Match(e, false) is { } b) Held &= ~b;
        if (Typing && e is InputEventKey { PhysicalKeycode: Key.Quoteleft }) GetViewport().SetInputAsHandled();
        foreach (string name in UiActions)
            if (e.IsActionPressed(name) && (!Typing || name is "menu" or "console"))
            {
                UiPressed?.Invoke(name);
                GetViewport().SetInputAsHandled();
            }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (Typing) return;
        if (e.IsActionPressed("layout_next")) Scrolled?.Invoke(1);
        if (e.IsActionPressed("layout_prev")) Scrolled?.Invoke(-1);
        if (Match(e, true) is not { } b) return;
        Held |= b;
        _tapped |= b;
    }

    /// 1 for a notch toward the player, -1 away, 0 for anything else.
    public static int Wheel(InputEvent e) => e is not InputEventMouseButton { Pressed: true } b ? 0 : b.ButtonIndex == MouseButton.WheelDown ? 1 : b.ButtonIndex == MouseButton.WheelUp ? -1 : 0;

    static Btn? Match(InputEvent e, bool down)
    {
        if (e is not (InputEventKey or InputEventMouseButton) || e.IsEcho()) return null;
        foreach (var (name, btn) in Buttons)
            if (down ? e.IsActionPressed(name) : e.IsActionReleased(name)) return btn;
        return null;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMWindowFocusOut) Clear();
    }
}

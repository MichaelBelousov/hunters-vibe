using Bounty.Core.Sim;
using Godot;

namespace Bounty;

/// Turns input events into button state. It listens to events instead of polling the Input singleton so that several
/// clients can share one process, each fed through its own viewport.
public partial class ClientInput : Node
{
    static readonly (string Name, Btn Btn, Key Key, Key Alt)[] Keys =
    {
        ("left", Btn.Left, Key.A, Key.Left), ("right", Btn.Right, Key.D, Key.Right), ("up", Btn.Up, Key.W, Key.Up),
        ("down", Btn.Down, Key.S, Key.Down), ("jump", Btn.Jump, Key.Space, Key.None), ("dash", Btn.Dash, Key.Shift, Key.None),
        ("interact", Btn.Interact, Key.E, Key.None), ("detonate", Btn.Detonate, Key.F, Key.None), ("heal", Btn.Heal, Key.H, Key.None),
        ("swap_left", Btn.SwapL, Key.Key1, Key.Q), ("swap_right", Btn.SwapR, Key.Key2, Key.R),
    };

    static readonly (string Name, Key Key, Key Alt)[] UiKeys = { ("inventory", Key.I, Key.Tab), ("map", Key.M, Key.None), ("menu", Key.Escape, Key.None), ("console", Key.Quoteleft, Key.None) };

    Btn _tapped;
    public Btn Held { get; private set; }
    public Vector2 Mouse { get; private set; } = new(300, 135);
    /// While a text field has the keyboard only closing it still works.
    public bool Typing { get; set; }
    public event Action<string>? UiPressed;
    public event Action<int>? Scrolled;

    public static void InstallActions()
    {
        if (InputMap.HasAction("jump")) return;
        foreach (var (name, _, key, alt) in Keys) Bind(name, key, alt);
        foreach (var (name, key, alt) in UiKeys) Bind(name, key, alt);
        BindMouse("fire_left", MouseButton.Left);
        BindMouse("fire_right", MouseButton.Right);
    }

    static void Bind(string name, Key key, Key alt)
    {
        InputMap.AddAction(name);
        foreach (Key k in new[] { key, alt })
            if (k != Key.None) InputMap.ActionAddEvent(name, new InputEventKey { PhysicalKeycode = k });
    }

    static void BindMouse(string name, MouseButton b)
    {
        InputMap.AddAction(name);
        InputMap.ActionAddEvent(name, new InputEventMouseButton { ButtonIndex = b });
    }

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
        foreach (var (name, _, _) in UiKeys)
            if (e.IsActionPressed(name) && (!Typing || name is "menu" or "console"))
            {
                UiPressed?.Invoke(name);
                GetViewport().SetInputAsHandled();
            }
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (Typing) return;
        if (Wheel(e) is var turn && turn != 0) Scrolled?.Invoke(turn);
        if (Match(e, true) is not { } b) return;
        Held |= b;
        _tapped |= b;
    }

    /// 1 for a notch toward the player, -1 away, 0 for anything else.
    public static int Wheel(InputEvent e) => e is not InputEventMouseButton { Pressed: true } b ? 0 : b.ButtonIndex == MouseButton.WheelDown ? 1 : b.ButtonIndex == MouseButton.WheelUp ? -1 : 0;

    static Btn? Match(InputEvent e, bool down)
    {
        if (e is not (InputEventKey or InputEventMouseButton) || e.IsEcho()) return null;
        foreach (var (name, btn, _, _) in Keys)
            if (down ? e.IsActionPressed(name) : e.IsActionReleased(name)) return btn;
        if (down ? e.IsActionPressed("fire_left") : e.IsActionReleased("fire_left")) return Btn.FireL;
        if (down ? e.IsActionPressed("fire_right") : e.IsActionReleased("fire_right")) return Btn.FireR;
        return null;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMWindowFocusOut) Clear();
    }
}

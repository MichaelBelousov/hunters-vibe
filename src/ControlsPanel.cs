using Godot;

namespace Bounty;

/// Lists every action with its two bindings. Click one, then press the new key or mouse button.
public partial class ControlsPanel : VBoxContainer
{
    const string Help = "CLICK A KEY TO CHANGE IT. RIGHT CLICK CLEARS IT";
    readonly List<(Button Button, string Name, int Slot)> _keys = new();
    readonly Label _status = Ui.Label(Help, Ui.Dim);
    (string Name, int Slot)? _waiting;

    public ControlsPanel(Action back)
    {
        AddChild(Ui.Label("CONTROLS", Ui.Gold));
        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 12);
        AddChild(columns);
        int half = (Controls.Rows.Length + 1) / 2;
        foreach (Controls.Row[] part in Controls.Rows.Chunk(half))
        {
            var grid = new GridContainer { Columns = 3 };
            grid.AddThemeConstantOverride("h_separation", 3);
            grid.AddThemeConstantOverride("v_separation", 2);
            columns.AddChild(grid);
            foreach (Controls.Row r in part)
            {
                Label label = Ui.Label(r.Label);
                label.CustomMinimumSize = new Vector2(76, 0);
                grid.AddChild(label);
                for (int slot = 0; slot < 2; slot++) grid.AddChild(KeyButton(r.Name, slot));
            }
        }
        AddChild(_status);
        AddChild(Ui.Label("HOLD CLIMB DOWN AND JUMP TO DROP THROUGH A PLATFORM", Ui.Dim));
        var row = new HBoxContainer();
        row.AddChild(Ui.Button("BACK", back));
        row.AddChild(Ui.Button("RESET ALL", () => { Controls.Reset(); Stop(Help); }));
        AddChild(row);
        Refresh();
    }

    public ControlsPanel() : this(() => { }) { }

    Button KeyButton(string name, int slot)
    {
        Button b = Ui.Button("", () => Wait(name, slot));
        b.CustomMinimumSize = new Vector2(68, 0);
        b.ClipText = true;
        b.GuiInput += e =>
        {
            if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right }) return;
            Controls.Set(name, slot, 0);
            Stop(Help);
        };
        _keys.Add((b, name, slot));
        return b;
    }

    public void Wait(string name, int slot)
    {
        _waiting = (name, slot);
        _status.Text = "PRESS A KEY OR MOUSE BUTTON. ESCAPE CANCELS";
        Refresh();
    }

    void Stop(string status)
    {
        _waiting = null;
        _status.Text = status;
        Refresh();
    }

    void Refresh()
    {
        foreach (var (b, name, slot) in _keys) b.Text = _waiting == (name, slot) ? "..." : Controls.Name(Controls.Get(name, slot));
    }

    public override void _Input(InputEvent e)
    {
        if (_waiting is not { } w || e is not (InputEventKey or InputEventMouseButton)) return;
        GetViewport().SetInputAsHandled();
        int code = Controls.Code(e);
        if (code == 0) return;
        if (code == (int)Key.Escape) Stop(Help);
        else Stop(Controls.Set(w.Name, w.Slot, code) ? Help : "THAT KEY IS RESERVED");
    }
}

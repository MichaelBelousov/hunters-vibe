using Godot;

namespace Bounty;

/// Command line along the bottom of the screen. Exists only in debug builds.
public partial class CheatConsole : Control
{
    const int Lines = 4;
    readonly List<string> _log = new() { "TYPE /help FOR COMMANDS" };
    readonly LineEdit _line = new() { MaxLength = 60, PlaceholderText = "/COMMAND", ContextMenuEnabled = false, KeepEditingOnTextSubmit = true };
    readonly Func<string, string> _run;

    /// The callback runs a command and returns what to print, or nothing to close the console.
    public CheatConsole(Func<string, string> run)
    {
        _run = run;
        Theme = Ui.Theme;
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_line);
        _line.TextSubmitted += Submit;
    }

    public override void _Ready()
    {
        _line.Position = new Vector2(4, 250);
        _line.Size = new Vector2(472, 16);
        _line.GrabFocus();
    }

    void Submit(string text)
    {
        _line.Clear();
        text = text.Trim();
        if (text.Length == 0) return;
        _log.Add("> " + text);
        string reply = _run(text);
        if (reply.Length > 0) _log.AddRange(reply.Split('\n'));
        if (_log.Count > Lines) _log.RemoveRange(0, _log.Count - Lines);
        QueueRedraw();
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(0, 246 - Lines * 11, 480, Lines * 11 + 24), new Color(0.02f, 0.02f, 0.05f, 0.85f));
        for (int i = 0; i < _log.Count; i++) this.Text(new Vector2(8, 245 - (_log.Count - 1 - i) * 11), _log[i], _log[i].StartsWith('>') ? Ui.Dim : Ui.Ink);
    }
}

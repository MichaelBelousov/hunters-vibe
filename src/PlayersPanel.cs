using Bounty.Core.Net;
using Godot;

namespace Bounty;

/// Everyone in the game with their lifetime kills and deaths, most kills first.
public partial class PlayersPanel : Control
{
    const float Left = 24, Kills = 300, Deaths = 380, Row = 12;
    readonly GameClient _c;

    public PlayersPanel(GameClient c)
    {
        _c = c;
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
    }

    public PlayersPanel() : this(null!) { }

    public override void _Process(double delta) => QueueRedraw();

    public override void _Draw()
    {
        void Line(float y, string name, string kills, string deaths, Color color)
        {
            this.Text(new Vector2(Left, y), name, color);
            this.Text(new Vector2(Kills, y), kills, color, HorizontalAlignment.Right);
            this.Text(new Vector2(Deaths, y), deaths, color, HorizontalAlignment.Right);
        }

        float y = 30;
        Line(y, "PLAYERS", "KILLS", "DEATHS", Ui.Gold);
        DrawRect(new Rect2(Left, y + 4, Deaths - Left, 1), new Color(0.28f, 0.32f, 0.44f));
        y += 5;
        foreach (RosterEntry r in _c.Roster.OrderByDescending(r => r.Kills).ThenBy(r => r.Deaths).ThenBy(r => r.Id))
        {
            y += Row;
            if (r.Id == _c.Session) DrawRect(new Rect2(Left - 4, y - 9, Deaths - Left + 8, Row - 1), new Color(0.16f, 0.19f, 0.28f));
            Line(y, r.Name, $"{r.Kills}", $"{r.Deaths}", r.Id == _c.Session ? Ui.Ink : Ui.Dim);
        }
    }
}

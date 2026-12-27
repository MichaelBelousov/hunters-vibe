using Bounty.Core.Art;
using Bounty.Core.Net;
using Bounty.Core.Sim;
using Godot;

namespace Bounty;

/// Everything scanned in this life, newest first, with a picture and a line about the one that is selected.
public partial class LogsPanel : Control
{
    static readonly Rect2 Picture = new(196, 24, 256, 130);
    readonly GameClient _c;
    readonly VBoxContainer _list = new();
    int _shown;

    public LogEntry? Open { get; private set; }

    public LogsPanel(GameClient c)
    {
        _c = c;
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
        var scroll = new ScrollContainer { Position = new Vector2(22, 20), Size = new Vector2(164, 230), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(_list);
        AddChild(scroll);
        Fill();
    }

    public LogsPanel() : this(null!) { }

    void Fill()
    {
        for (; _shown < _c.Logs.Count; _shown++)
        {
            LogEntry e = _c.Logs[_shown];
            Button b = Ui.Button($"{_shown + 1:00} {e.Name}", () => Select(e));
            b.ClipText = true;
            _list.AddChild(b);
            _list.MoveChild(b, 0);
            Select(e);
        }
    }

    void Select(LogEntry e)
    {
        Open = e;
        QueueRedraw();
    }

    public override void _Process(double delta) => Fill();

    static Pic? Look(LogEntry e) => e.Kind switch
    {
        EntKind.Creature => e.Unreadable ? null : SpriteBank.Creature((Species)e.Sub, 0, 0),
        EntKind.Pickup => SpriteBank.Icon((PickupKind)e.Sub, e.Item),
        EntKind.Flora => SpriteBank.Flora((Flora)e.Sub, 0),
        EntKind.Shot => SpriteBank.Shot((ShotKind)e.Sub),
        EntKind.Player => SpriteBank.Player(0, 0, 0),
        EntKind.Boss => SpriteBank.Boss(false, 1),
        _ => SpriteBank.Prop(e.Kind, e.Kind == EntKind.Bank ? e.Sub : 0),
    };

    public override void _Draw()
    {
        DrawRect(Picture, new Color(0.03f, 0.05f, 0.07f));
        for (float y = Picture.Position.Y + 2; y < Picture.End.Y; y += 4) DrawRect(new Rect2(Picture.Position.X, y, Picture.Size.X, 1), new Color(0.45f, 1, 0.9f, 0.04f));
        DrawRect(Picture, new Color(0.28f, 0.32f, 0.44f), false);
        if (Open is not { } e) return;
        if (Look(e) is { } pic)
        {
            Vector2 size = pic.Tex.GetSize();
            float zoom = Math.Clamp(MathF.Floor(MathF.Min((Picture.Size.X - 8) / size.X, (Picture.Size.Y - 8) / size.Y)), 1, 3);
            DrawTextureRect(pic.Tex, new Rect2((Picture.GetCenter() - size * zoom / 2).Round(), size * zoom), false);
        }
        var at = new Vector2(Picture.Position.X, Picture.End.Y + 14);
        this.Text(at, e.Name, Ui.Gold);
        foreach (string line in PixelFont.Wrap(e.Text.ToUpperInvariant(), Picture.Size.X)) this.Text(at += new Vector2(0, 11), line, Ui.Ink);
    }
}

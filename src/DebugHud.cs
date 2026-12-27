using Bounty.Core.Net;
using Bounty.Core.Sim;
using Bounty.Core.World;
using Godot;

namespace Bounty;

/// Every creature and item in the game in scrolling lists behind tabs. The wheel scrolls and a click spawns, but only while
/// the mouse is over it, so the game stays playable with the list open. Elsewhere the mouse shows what the tile under it is.
public partial class DebugHud : Control
{
    const int Row = 11, Rows = 12, Head = 30;
    /// Creatures have no item kind. Keycards are among the items, since they open doors instead of being worn.
    static readonly (string Name, Rect2 Box, (PickupKind? Kind, int Sub)[] List)[] Tabs =
    {
        ("ITEMS", new Rect2(2, 2, 47, 13), Items(i => i.Kind is not (PickupKind.Weapon or PickupKind.Ability) || ItemInfo.IsKey(i.Kind, i.Sub))),
        ("WEAPONS", new Rect2(49, 2, 57, 13), Items(i => i.Kind == PickupKind.Weapon)),
        ("ENEMIES", new Rect2(2, 15, 47, 13), Enumerable.Range(0, (int)Species.Count).Select(s => ((PickupKind?)null, s)).ToArray()),
        ("ABILITIES", new Rect2(49, 15, 57, 13), Items(i => i.Kind == PickupKind.Ability && !ItemInfo.IsKey(i.Kind, i.Sub))),
    };

    static (PickupKind?, int)[] Items(Func<(PickupKind Kind, int Sub), bool> which) => ItemInfo.All.Where(which).Select(i => ((PickupKind?)i.Kind, i.Sub)).ToArray();

    readonly GameClient _c;
    readonly ClientInput _input;
    readonly WorldView _view;
    /// How far each tab is scrolled.
    readonly int[] _tops = new int[Tabs.Length];
    int _tab, _flash = -1;
    float _flashTime;

    public DebugHud(GameClient c, ClientInput input, WorldView view)
    {
        _c = c;
        _input = input;
        _view = view;
        MouseFilter = MouseFilterEnum.Stop;
        Position = new Vector2(366, 80);
        Size = new Vector2(108, Head + Rows * Row + 3);
    }

    (PickupKind? Kind, int Sub)[] List => Tabs[_tab].List;

    public int Top
    {
        get => _tops[_tab];
        private set => _tops[_tab] = Math.Clamp(value, 0, Math.Max(0, List.Length - Rows));
    }

    public string Tab => Tabs[_tab].Name;

    /// Screen position of a tab.
    public Vector2 TabAt(string name) => Position + Tabs.First(t => t.Name == name).Box.GetCenter();

    /// Screen position of an entry of the open tab, scrolling so that it shows.
    public Vector2 Reveal(PickupKind? kind, int sub)
    {
        int row = Array.IndexOf(List, (kind, sub));
        Top = row;
        return Position + new Vector2(30, Head + (row - Top) * Row + Row / 2);
    }

    int Under(Vector2 at)
    {
        int row = (int)MathF.Floor((at.Y - Head) / Row);
        return row is >= 0 and < Rows && Top + row < List.Length && at.X >= 0 && at.X < Size.X ? Top + row : -1;
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is not InputEventMouseButton { Pressed: true } b) return;
        AcceptEvent();
        Top += ClientInput.Wheel(e) * 3;
        if (b.ButtonIndex != MouseButton.Left) return;
        int tab = Array.FindIndex(Tabs, t => t.Box.HasPoint(b.Position));
        if (tab >= 0) (_tab, _flash) = (tab, -1);
        if (Under(b.Position) is not (>= 0 and var i)) return;
        if (List[i].Kind is { } kind) _c.Spawn(kind, List[i].Sub);
        else _c.Spawn((Species)List[i].Sub);
        (_flash, _flashTime) = (i, 0.15f);
    }

    public override void _Process(double delta)
    {
        _flashTime -= (float)delta;
        QueueRedraw();
    }

    /// What fills the tile under the mouse and what that does, or empty outside the room.
    public (string Name, string Traits) TileUnder()
    {
        if (_c.Room is not { } room) return ("", "");
        Vector2 at = ((_view.Mouse + _view.CameraOrigin) / TileGrid.Tile).Floor();
        var (x, y) = ((int)at.X, (int)at.Y);
        if (!room.Grid.In(x, y)) return ("", "");
        Cell c = room.Grid.At(x, y);
        var parts = new List<string>();
        if (c.Mat != Mat.Empty) parts.Add(c.Mat.ToString());
        if (c.Fluid != Fluid.None && c.Level > 0) parts.Add($"{c.Fluid} {c.Level}/8");
        if (parts.Count == 0) parts.Add($"Open, {(room.Theme == Core.World.Theme.UnoxVein ? "Unox ship vein" : room.Theme)}");
        if (c.Fire > 0) parts.Add("on fire");
        string traits = string.Join(", ", Enum.GetValues<MatFlags>().Where(f => f != MatFlags.None && Mats.Has(c.Mat, f)));
        return (string.Join(", ", parts).ToUpperInvariant(), traits.ToUpperInvariant());
    }

    void DrawTile()
    {
        var (name, traits) = TileUnder();
        if (name == "") return;
        Vector2 cam = _view.CameraOrigin, mouse = _view.Mouse;
        Vector2 corner = ((mouse + cam) / TileGrid.Tile).Floor() * TileGrid.Tile - cam - Position;
        DrawRect(new Rect2(corner, new Vector2(TileGrid.Tile, TileGrid.Tile)), new Color(1, 1, 1, 0.5f), false);
        float wide = Math.Max(name.Length, traits.Length) * 6 + 4, tall = traits == "" ? 12 : 22;
        var at = new Vector2(Math.Clamp(mouse.X + 9, 0, WorldView.View.X - wide), Math.Clamp(mouse.Y + 9, 0, WorldView.View.Y - tall)) - Position;
        DrawRect(new Rect2(at, new Vector2(wide, tall)), new Color(0.03f, 0.03f, 0.06f, 0.8f));
        this.Text(at + new Vector2(2, 9), name, Ui.Ink);
        if (traits != "") this.Text(at + new Vector2(2, 19), traits, Ui.Dim);
    }

    static Color Tint(PickupKind? k) => k switch
    {
        null => Ui.Bad, PickupKind.Weapon => Ui.Ink, PickupKind.Ability => new Color(0.8f, 0.6f, 1), PickupKind.Module => new Color(0.5f, 0.85f, 1),
        PickupKind.Medkit => new Color(1, 0.55f, 0.55f), PickupKind.Part => new Color(0.8f, 0.6f, 1), _ => new Color(0.6f, 0.9f, 0.6f),
    };

    public override void _Draw()
    {
        Vector2 mouse = _input.Mouse - Position;
        int hover = Under(mouse);
        DrawRect(new Rect2(Vector2.Zero, Size), new Color(0.05f, 0.055f, 0.09f, 0.9f));
        DrawRect(new Rect2(Vector2.Zero, Size), Ui.Bad, false);
        for (int t = 0; t < Tabs.Length; t++)
        {
            Rect2 box = Tabs[t].Box;
            if (t == _tab) DrawRect(box, new Color(0.2f, 0.23f, 0.34f));
            this.Text(box.Position + new Vector2(2, 10), Tabs[t].Name, box.HasPoint(mouse) ? Ui.Gold : t == _tab ? Ui.Ink : Ui.Dim);
        }
        for (int r = 0; r < Math.Min(Rows, List.Length); r++)
        {
            int i = Top + r;
            var (kind, sub) = List[i];
            var at = new Vector2(2, Head + r * Row);
            if (i == _flash && _flashTime > 0) DrawRect(new Rect2(at, new Vector2(Size.X - 7, Row)), new Color(0.5f, 0.4f, 0.15f));
            else if (i == hover) DrawRect(new Rect2(at, new Vector2(Size.X - 7, Row)), new Color(0.2f, 0.23f, 0.34f));
            this.Text(at + new Vector2(2, 9), kind is { } k ? ItemInfo.Name(k, sub) : SpeciesInfo.Of((Species)sub).Name, i == hover ? Ui.Gold : Tint(kind));
        }
        if (List.Length > Rows)
        {
            float track = Rows * Row, bar = track * Rows / List.Length;
            DrawRect(new Rect2(Size.X - 4, Head + (track - bar) * Top / (List.Length - Rows), 2, bar), Ui.Dim);
        }
        if (hover >= 0)
        {
            Pic pic = List[hover].Kind is { } k ? SpriteBank.Icon(k, List[hover].Sub) : SpriteBank.Creature((Species)List[hover].Sub, 0, 0);
            var spot = new Vector2(-28, Math.Clamp(mouse.Y, 24, Size.Y - 24));
            DrawRect(new Rect2(spot - new Vector2(24, 24), new Vector2(48, 48)), new Color(0.05f, 0.055f, 0.09f, 0.9f));
            DrawTexture(pic.Tex, (spot - pic.Pivot).Round());
        }
        if (!new Rect2(Vector2.Zero, Size).HasPoint(mouse))
        {
            DrawTile();
            return;
        }
        foreach (Vector2 d in new[] { Vector2.Right, Vector2.Left, Vector2.Up, Vector2.Down }) DrawLine(mouse + d * 2, mouse + d * 5, new Color(1, 0.9f, 0.6f));
    }
}

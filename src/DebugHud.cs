using Bounty.Core.Net;
using Bounty.Core.Sim;
using Godot;

namespace Bounty;

/// Every item in the game in a scrolling list. The wheel scrolls and a click spawns, but only while the mouse is over it,
/// so the game stays playable with the list open.
public partial class DebugHud : Control
{
    const int Row = 11, Rows = 13, Head = 14;
    readonly GameClient _c;
    readonly ClientInput _input;
    int _top, _flash = -1;
    float _flashTime;

    public DebugHud(GameClient c, ClientInput input)
    {
        _c = c;
        _input = input;
        MouseFilter = MouseFilterEnum.Stop;
        Position = new Vector2(366, 84);
        Size = new Vector2(108, Head + Rows * Row + 3);
    }

    /// Screen position of an item's row, scrolling the list so that it shows.
    public Vector2 Reveal(int item)
    {
        _top = Math.Clamp(item, 0, ItemInfo.All.Length - Rows);
        return Position + new Vector2(30, Head + (item - _top) * Row + Row / 2);
    }

    public int Top => _top;

    int Under(Vector2 at)
    {
        int row = (int)MathF.Floor((at.Y - Head) / Row);
        return row is >= 0 and < Rows && at.X >= 0 && at.X < Size.X ? _top + row : -1;
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is not InputEventMouseButton { Pressed: true } b) return;
        AcceptEvent();
        _top = Math.Clamp(_top + ClientInput.Wheel(e) * 3, 0, ItemInfo.All.Length - Rows);
        if (b.ButtonIndex != MouseButton.Left || Under(b.Position) is not (>= 0 and var i)) return;
        _c.Spawn(ItemInfo.All[i].Kind, ItemInfo.All[i].Sub);
        (_flash, _flashTime) = (i, 0.15f);
    }

    public override void _Process(double delta)
    {
        _flashTime -= (float)delta;
        QueueRedraw();
    }

    static Color Tint(PickupKind k) => k switch
    {
        PickupKind.Weapon => Ui.Ink, PickupKind.Ability => new Color(0.8f, 0.6f, 1), PickupKind.Module => new Color(0.5f, 0.85f, 1),
        PickupKind.Medkit => new Color(1, 0.55f, 0.55f), _ => new Color(0.6f, 0.9f, 0.6f),
    };

    public override void _Draw()
    {
        Vector2 mouse = _input.Mouse - Position;
        int hover = Under(mouse);
        DrawRect(new Rect2(Vector2.Zero, Size), new Color(0.05f, 0.055f, 0.09f, 0.9f));
        DrawRect(new Rect2(Vector2.Zero, Size), Ui.Bad, false);
        this.Text(new Vector2(4, 10), "DEBUG: SPAWN", Ui.Bad);
        for (int r = 0; r < Rows; r++)
        {
            int i = _top + r;
            var (kind, sub) = ItemInfo.All[i];
            var at = new Vector2(2, Head + r * Row);
            if (i == _flash && _flashTime > 0) DrawRect(new Rect2(at, new Vector2(Size.X - 7, Row)), new Color(0.5f, 0.4f, 0.15f));
            else if (i == hover) DrawRect(new Rect2(at, new Vector2(Size.X - 7, Row)), new Color(0.2f, 0.23f, 0.34f));
            this.Text(at + new Vector2(2, 9), ItemInfo.Name(kind, sub), i == hover ? Ui.Gold : Tint(kind));
        }
        float track = Rows * Row, bar = track * Rows / ItemInfo.All.Length;
        DrawRect(new Rect2(Size.X - 4, Head + (track - bar) * _top / (ItemInfo.All.Length - Rows), 2, bar), Ui.Dim);
        if (hover >= 0)
        {
            Pic pic = SpriteBank.Icon(ItemInfo.All[hover].Kind, ItemInfo.All[hover].Sub);
            var spot = new Vector2(-28, Math.Clamp(mouse.Y, 24, Size.Y - 24));
            DrawRect(new Rect2(spot - new Vector2(24, 24), new Vector2(48, 48)), new Color(0.05f, 0.055f, 0.09f, 0.9f));
            DrawTexture(pic.Tex, (spot - pic.Pivot).Round());
        }
        if (!new Rect2(Vector2.Zero, Size).HasPoint(mouse)) return;
        foreach (Vector2 d in new[] { Vector2.Right, Vector2.Left, Vector2.Up, Vector2.Down }) DrawLine(mouse + d * 2, mouse + d * 5, new Color(1, 0.9f, 0.6f));
    }
}

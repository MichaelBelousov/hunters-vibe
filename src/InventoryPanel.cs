using Bounty.Core.Art;
using Bounty.Core.Net;
using Bounty.Core.Sim;
using Bounty.Core.World;
using Godot;

namespace Bounty;

/// Drag items between the body, the hands and the pack. Rotate with R, right click to use or equip, drop outside to
/// throw away. The server decides; this only previews with the same rules.
public partial class InventoryPanel : Control
{
    const int Cell = Models.GearCell;
    static readonly Rect2 Frame = new(14, 12, 452, 246);
    readonly GameClient _c;
    readonly List<Button> _craft = new();
    Vector2 _mouse, _pressedAt;
    int _held = -1, _rot, _version = -1;

    public InventoryPanel(GameClient c)
    {
        _c = c;
        Theme = Ui.Theme;
        MouseFilter = MouseFilterEnum.Stop;
        SetAnchorsPreset(LayoutPreset.FullRect);
        for (int i = 0; i < Recipe.All.Length; i++)
        {
            int k = i;
            Button b = Ui.Button(Recipe.All[i].Name, () => _c.Craft(k));
            AddChild(b);
            _craft.Add(b);
        }
    }

    public override void _Ready()
    {
        for (int i = 0; i < _craft.Count; i++)
        {
            _craft[i].Position = new Vector2(320, 32 + i * 30);
            _craft[i].Size = new Vector2(136, 0);
        }
    }

    public static Vector2 Origin(Zone z) => z switch { Zone.Body => new Vector2(28, 36), Zone.Hands => new Vector2(64, 220), _ => new Vector2(158, 36) };
    static Rect2 Tab(int i) => new(47 + i * 18, 203, 16, 13);
    static Rect2 Area(Zone z) => new(Origin(z), new Vector2(Inventory.Size(z).W, Inventory.Size(z).H) * Cell);
    Item? Held => _held < 0 ? null : _c.Bag.Find(_held);

    Item? Under(Vector2 at)
    {
        foreach (Zone z in Enum.GetValues<Zone>())
        {
            if (!Area(z).HasPoint(at)) continue;
            Vector2 c = (at - Origin(z)) / Cell;
            return _c.Bag.At(z, (int)c.X, (int)c.Y);
        }
        return null;
    }

    /// Grid cell the held item's corner would land on, with the item centered under the mouse.
    (Zone Zone, int X, int Y)? Target(Item i)
    {
        var (w, h) = i.Size(_rot);
        foreach (Zone z in Enum.GetValues<Zone>())
        {
            if (!Area(z).Grow(Cell / 2f).HasPoint(_mouse)) continue;
            Vector2 c = ((_mouse - Origin(z)) / Cell - new Vector2(w, h) / 2).Round();
            return (z, (int)c.X, (int)c.Y);
        }
        return null;
    }

    public override void _Input(InputEvent e)
    {
        if (_held < 0 || e is not InputEventKey { Pressed: true, PhysicalKeycode: Key.R }) return;
        _rot = (_rot + 1) & 3;
        GetViewport().SetInputAsHandled();
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is InputEventMouseMotion m) _mouse = m.Position;
        if (e is not InputEventMouseButton b) return;
        _mouse = b.Position;
        if (ClientInput.Wheel(e) is var turn && turn != 0)
        {
            _held = -1;
            _c.SelectLayout((_c.Bag.Layout + turn + Inventory.Layouts) % Inventory.Layouts);
            return;
        }
        if (b.ButtonIndex == MouseButton.Left && b.Pressed && Held == null && Enumerable.Range(0, Inventory.Layouts).FirstOrDefault(i => Tab(i).HasPoint(_mouse), -1) is var tab && tab >= 0)
        {
            _c.SelectLayout(tab);
            return;
        }
        if (b.ButtonIndex == MouseButton.Right && b.Pressed)
        {
            if (Held != null) _held = -1;
            else if (Under(_mouse) is { } i) _c.UseItem(i.Id);
        }
        if (b.ButtonIndex != MouseButton.Left) return;
        if (b.Pressed && Held == null)
        {
            if (Under(_mouse) is not { } i) return;
            (_held, _rot, _pressedAt) = (i.Id, i.Rot, _mouse);
        }
        else if (Held != null && (b.Pressed || _mouse.DistanceTo(_pressedAt) > 5)) Release(Held);
    }

    void Release(Item i)
    {
        if (Target(i) is { } t)
        {
            if (t.X >= 0 && t.Y >= 0 && _c.Bag.WouldMove(i, t.Zone, t.X, t.Y, _rot)) _c.MoveItem(i.Id, t.Zone, t.X, t.Y, _rot);
        }
        else if (!Frame.HasPoint(_mouse)) _c.Discard(i.Id);
        _held = -1;
    }

    public override void _Process(double delta)
    {
        if (_version != _c.BagVersion)
        {
            _version = _c.BagVersion;
            for (int i = 0; i < _craft.Count; i++) _craft[i].Disabled = !RoomSim.CanCraft(_c.Bag, Recipe.All[i]);
        }
        QueueRedraw();
    }

    static Color Tint(Item i) => i.Kind switch
    {
        PickupKind.Weapon => new Color(0.24f, 0.22f, 0.16f), PickupKind.Module => new Color(0.14f, 0.23f, 0.28f),
        PickupKind.Ability => new Color(0.26f, 0.17f, 0.32f), PickupKind.Medkit => new Color(0.3f, 0.15f, 0.16f), _ => new Color(0.15f, 0.22f, 0.17f),
    };

    void Grid(Zone z)
    {
        var (w, h) = Inventory.Size(z);
        for (int pass = 0; pass < 2; pass++)
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (!Inventory.Has(z, x, y)) continue;
            var r = new Rect2(Origin(z) + new Vector2(x, y) * Cell, new Vector2(Cell, Cell));
            if (pass == 0) DrawRect(r.Grow(3), new Color(0.2f, 0.24f, 0.34f));
            else
            {
                DrawRect(r, new Color(0.07f, 0.08f, 0.13f));
                DrawRect(r.Grow(-0.5f), new Color(0.16f, 0.19f, 0.28f), false, 1);
            }
        }
    }

    void DrawItem(Item i, Vector2 at, int rot, float alpha)
    {
        var cells = i.Cells(rot).ToHashSet();
        foreach (var (x, y) in cells)
        {
            var r = new Rect2(at + new Vector2(x, y) * Cell, new Vector2(Cell, Cell));
            DrawRect(r, new Color(Tint(i), alpha));
            var line = new Color(Tint(i).Lightened(0.35f), alpha);
            if (!cells.Contains((x - 1, y))) DrawRect(new Rect2(r.Position, new Vector2(1, Cell)), line);
            if (!cells.Contains((x + 1, y))) DrawRect(new Rect2(r.Position + new Vector2(Cell - 1, 0), new Vector2(1, Cell)), line);
            if (!cells.Contains((x, y - 1))) DrawRect(new Rect2(r.Position, new Vector2(Cell, 1)), line);
            if (!cells.Contains((x, y + 1))) DrawRect(new Rect2(r.Position + new Vector2(0, Cell - 1), new Vector2(Cell, 1)), line);
        }
        var (w, h) = i.Size(rot);
        Pic pic = SpriteBank.Icon(i.Kind, i.Sub);
        DrawSetTransform(at + new Vector2(w, h) * Cell / 2, rot * MathF.PI / 2);
        DrawTexture(pic.Tex, -pic.Pivot, new Color(1, 1, 1, alpha));
        DrawSetTransform(Vector2.Zero);
        if (i.Weapon is { Info.Life: > 0 } worn) Ui.Wear(this, at + new Vector2(3, h * Cell - 4), w * Cell - 6, worn.Condition, alpha);
        if (i.Count > 1) this.Text(at + new Vector2(w, h) * Cell - new Vector2(2, 2), i.Count.ToString(), Ui.Ink, HorizontalAlignment.Right);
        if (i.Level > 1) this.Text(at + new Vector2(w * Cell - 2, 8), $"+{i.Level - 1}", Ui.Gold, HorizontalAlignment.Right);
    }

    public override void _Draw()
    {
        DrawRect(Frame, new Color(0.05f, 0.055f, 0.09f, 0.95f));
        DrawRect(Frame, new Color(0.28f, 0.32f, 0.44f), false);
        this.Text(new Vector2(82, 27), "WORN", Ui.Gold, HorizontalAlignment.Center);
        for (int i = 0; i < Inventory.Layouts; i++)
        {
            bool on = i == _c.Bag.Layout;
            DrawRect(Tab(i), on ? new Color(0.34f, 0.28f, 0.12f) : new Color(0.1f, 0.12f, 0.19f));
            DrawRect(Tab(i), on ? Ui.Gold : new Color(0.28f, 0.32f, 0.44f), false);
            this.Text(Tab(i).Position + new Vector2(8, 10), $"{i + 1}", on ? Ui.Gold : _c.Bag.IsEmpty(i) ? Ui.Dim : Ui.Ink, HorizontalAlignment.Center);
        }
        this.Text(Origin(Zone.Hands) + new Vector2(-6, 13), "L", Ui.Dim, HorizontalAlignment.Right);
        this.Text(Origin(Zone.Hands) + new Vector2(Cell * 2 + 6, 13), "R", Ui.Dim);
        this.Text(new Vector2(158, 27), "PACK", Ui.Gold);
        this.Text(new Vector2(320, 27), "FABRICATE", Ui.Gold);
        for (int i = 0; i < Recipe.All.Length; i++)
        {
            float x = 322;
            foreach (var (item, n) in Recipe.All[i].Cost)
            {
                int have = _c.Bag.Count(PickupKind.Ingredient, (int)item);
                DrawTexture(SpriteBank.Pickup(PickupKind.Ingredient, (int)item).Tex, new Vector2(x, 45 + i * 30), new Color(1, 1, 1, have >= n ? 1 : 0.45f));
                this.Text(new Vector2(x + 18, 57 + i * 30), $"{have}/{n}", have >= n ? Ui.Ink : Ui.Dim);
                x += 62;
            }
        }

        foreach (Zone z in Enum.GetValues<Zone>()) Grid(z);
        Item? held = Held;
        foreach (Item i in _c.Bag.Items) DrawItem(i, Origin(i.Zone) + new Vector2(i.X, i.Y) * Cell, i.Rot, i == held ? 0.3f : 1);

        Item? about = held ?? Under(_mouse);
        if (about != null) Describe(about);
        else DescribeLayouts();
        this.Text(new Vector2(22, 252), "DRAG: MOVE   R: ROTATE   RMB: USE OR EQUIP   DRAG OUT: DROP   WHEEL: LAYOUT", Ui.Dim);
        if (held != null)
        {
            if (Target(held) is { } t)
            {
                bool ok = t.X >= 0 && t.Y >= 0 && _c.Bag.WouldMove(held, t.Zone, t.X, t.Y, _rot);
                foreach (var (x, y) in held.Cells(_rot))
                    if (Inventory.Has(t.Zone, t.X + x, t.Y + y))
                        DrawRect(new Rect2(Origin(t.Zone) + new Vector2(t.X + x, t.Y + y) * Cell, new Vector2(Cell, Cell)), ok ? new Color(0.35f, 0.9f, 0.5f, 0.4f) : new Color(1, 0.3f, 0.25f, 0.4f));
            }
            var (w, h) = held.Size(_rot);
            DrawItem(held, (_mouse - new Vector2(w, h) * Cell / 2).Round(), _rot, 0.8f);
        }
        foreach (Vector2 d in new[] { Vector2.Right, Vector2.Left, Vector2.Up, Vector2.Down }) DrawLine(_mouse + d * 2, _mouse + d * 5, new Color(1, 0.9f, 0.6f));
    }

    void DescribeLayouts()
    {
        this.Text(new Vector2(158, 180), "WEAPON LAYOUTS", Ui.Gold);
        for (int i = 0; i < Inventory.Layouts; i++)
        {
            Item? l = _c.Bag.InLayout(i, 0), r = _c.Bag.InLayout(i, 1);
            var row = new Vector2(158, 184 + i * 15);
            this.Text(row + new Vector2(0, 11), $"{i + 1}", i == _c.Bag.Layout ? Ui.Gold : Ui.Dim);
            if (l == null && r == null) this.Text(row + new Vector2(12, 11), "EMPTY", Ui.Dim);
            float x = 170;
            foreach (Item w in new[] { l, r == l ? null : r }.OfType<Item>())
            {
                string name = w.Weapon!.Info.Name;
                this.Text(new Vector2(x, row.Y + 11), w.Weapon.Big || name.Length <= 12 ? name : name.Split(' ')[0], Ui.Ink);
                x += 76;
            }
        }
    }

    void Describe(Item i)
    {
        const int width = 26;
        var at = new Vector2(158, 180);
        this.Text(at, ItemInfo.Name(i.Kind, i.Sub) + (i.Level > 1 ? $" +{i.Level - 1}" : ""), Ui.Gold);
        string line = "";
        foreach (string word in (ItemInfo.Hint(i.Kind, i.Sub) + (ItemInfo.IsBound(i.Kind, i.Sub) ? ". bound to you" : "")).ToUpperInvariant().Split(' ').Append(null!))
        {
            if (word != null && line.Length + word.Length < width)
            {
                line += (line.Length > 0 ? " " : "") + word;
                continue;
            }
            at.Y += 11;
            this.Text(at, line, Ui.Ink);
            line = word ?? "";
        }
        if (i.Weapon is not { Info.Life: > 0 } worn) return;
        this.Text(at + new Vector2(0, 11), $"CONDITION {MathF.Ceiling(worn.Condition * 100)}%", Ui.WearColor(worn.Condition));
    }
}

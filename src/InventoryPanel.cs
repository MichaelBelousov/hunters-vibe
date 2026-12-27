using Bounty.Core.Art;
using Bounty.Core.Net;
using Bounty.Core.Native;
using Bounty.Core.Sim;
using Bounty.Core.World;
using Godot;

namespace Bounty;

/// Drag items between the body, the hands and the pack. Rotate with R, right click to use or equip, drop outside to
/// throw away. The server decides; this only previews with the same rules.
public partial class InventoryPanel : Control
{
    const int Cell = Models.GearCell;
    static readonly Zone[] Grids = { Zone.Hands, Zone.Body, Zone.Pack };
    public static readonly Rect2 Frame = new(14, 12, 452, 246);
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
            Button b = Ui.Button(Recipe.All[i].Name, () => _c.Craft(k), sound: "craft");
            AddChild(b);
            _craft.Add(b);
        }
    }

    public override void _Ready()
    {
        for (int i = 0; i < _craft.Count; i++)
        {
            _craft[i].Position = new Vector2(336, 36 + i * 29);
            _craft[i].Size = new Vector2(124, 0);
        }
    }

    public static Vector2 Origin(Zone z) => z switch { Zone.Body => new Vector2(28, 36), Zone.Hands => new Vector2(40, 222), _ => new Vector2(148, 36) };
    /// Loadouts are set apart, with the number that selects each in between.
    const int Gap = 14;
    public static Vector2 CellAt(Zone z, int x, int y) => Origin(z) + new Vector2(x * Cell + (z == Zone.Hands ? x / 2 * Gap : 0), y * Cell);
    static Rect2 Tab(int i) => new(CellAt(Zone.Hands, i * 2, 0) - new Vector2(12, 0), new Vector2(12, Cell));
    static Rect2 Area(Zone z) => new(Origin(z), CellAt(z, Inventory.Grid(z).W - 1, Inventory.Grid(z).H - 1) + new Vector2(Cell, Cell) - Origin(z));
    Item? Held => _held < 0 ? null : _c.Bag.Find(_held);

    /// Ingredients are above what they are for, keycards and their pieces above the pack.
    Vector2 Corner(Item i)
    {
        if (i.Zone != Zone.Pouch) return CellAt(i.Zone, i.X, i.Y);
        if (i.Kind == PickupKind.Ingredient) return new Vector2(338 + i.Sub * 24, 14);
        int before = _c.Bag.Items.Count(o => o.Zone == Zone.Pouch && o.Kind != PickupKind.Ingredient && KeyOrder(o) < KeyOrder(i));
        return new Vector2(184 + before * Cell, 14);
    }

    static int KeyOrder(Item i) => i.Kind == PickupKind.Part ? (int)ItemInfo.KeyOf(i.Sub) * 16 + i.Sub : i.Sub * 16;

    Item? Under(Vector2 at)
    {
        if (_c.Bag.Items.Find(i => i.Zone == Zone.Pouch && new Rect2(Corner(i), new Vector2(Cell, Cell)).HasPoint(at)) is { } loose) return loose;
        foreach (Zone z in Grids)
        {
            var (_, w, h) = Inventory.Grid(z);
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (new Rect2(CellAt(z, x, y), new Vector2(Cell, Cell)).HasPoint(at)) return _c.Bag.At(z, x, y);
        }
        return null;
    }

    /// Grid cell the held item's corner would land on, with the item centered under the mouse.
    (Zone Zone, int X, int Y)? Target(Item i)
    {
        var (_, w, h) = i.Shape(_rot);
        foreach (Zone z in Grids)
        {
            if (!Area(z).Grow(Cell / 2f).HasPoint(_mouse)) continue;
            Vector2 corner = _mouse - new Vector2(w, h) * Cell / 2;
            if (z == Zone.Hands)
                return (z, Enumerable.Range(0, Inventory.Grid(z).W).Where(x => w == 1 || x % 2 == 0).MinBy(x => MathF.Abs(CellAt(z, x, 0).X - corner.X)), 0);
            Vector2 c = ((corner - Origin(z)) / Cell).Round();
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

    void Drop(Action order)
    {
        Sounds.Play(this, "drop");
        order();
    }

    void Release(Item i)
    {
        if (Target(i) is { } t)
        {
            if (t.X >= 0 && t.Y >= 0 && _c.Bag.WouldMove(i, t.Zone, t.X, t.Y, _rot)) Drop(() => _c.MoveItem(i.Id, t.Zone, t.X, t.Y, _rot));
        }
        else if (!Frame.HasPoint(_mouse)) Drop(() => _c.Discard(i.Id));
        _held = -1;
    }

    public override void _Process(double delta)
    {
        if (_version != _c.BagVersion)
        {
            _version = _c.BagVersion;
            for (int i = 0; i < _craft.Count; i++) _craft[i].Disabled = !_c.Bag.CanCraft(i);
        }
        QueueRedraw();
    }

    static Color Tint(Item i) => i.Kind switch
    {
        PickupKind.Weapon => new Color(0.24f, 0.22f, 0.16f), PickupKind.Module => new Color(0.14f, 0.23f, 0.28f),
        PickupKind.Ability => new Color(0.26f, 0.17f, 0.32f), PickupKind.Medkit => new Color(0.3f, 0.15f, 0.16f), PickupKind.Part => new Color(0.26f, 0.17f, 0.32f), _ => new Color(0.15f, 0.22f, 0.17f),
    };

    void Grid(Zone z)
    {
        var (_, w, h) = Inventory.Grid(z);
        for (int pass = 0; pass < 2; pass++)
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (!Inventory.Grid(z).Has(x, y)) continue;
            var r = new Rect2(CellAt(z, x, y), new Vector2(Cell, Cell));
            if (pass == 0) DrawRect(r.Grow(z == Zone.Hands ? 1 : 3), z == Zone.Hands && x / 2 == _c.Bag.Layout ? Ui.Gold : new Color(0.2f, 0.24f, 0.34f));
            else
            {
                DrawRect(r, new Color(0.07f, 0.08f, 0.13f));
                DrawRect(r.Grow(-0.5f), new Color(0.16f, 0.19f, 0.28f), false, 1);
                if (z == Zone.Hands) this.Text(r.Position + new Vector2(Cell / 2, 13), x % 2 == 0 ? "L" : "R", new Color(Ui.Dim, 0.45f), HorizontalAlignment.Center);
            }
        }
    }

    void DrawItem(Item i, Vector2 at, int rot, float alpha)
    {
        Outline shape = i.Shape(rot);
        foreach (var (x, y) in shape.Cells())
        {
            var r = new Rect2(at + new Vector2(x, y) * Cell, new Vector2(Cell, Cell));
            DrawRect(r, new Color(Tint(i), alpha));
            var line = new Color(Tint(i).Lightened(0.35f), alpha);
            if (!shape.Has(x - 1, y)) DrawRect(new Rect2(r.Position, new Vector2(1, Cell)), line);
            if (!shape.Has(x + 1, y)) DrawRect(new Rect2(r.Position + new Vector2(Cell - 1, 0), new Vector2(1, Cell)), line);
            if (!shape.Has(x, y - 1)) DrawRect(new Rect2(r.Position, new Vector2(Cell, 1)), line);
            if (!shape.Has(x, y + 1)) DrawRect(new Rect2(r.Position + new Vector2(0, Cell - 1), new Vector2(Cell, 1)), line);
        }
        var (_, w, h) = shape;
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
        this.Text(new Vector2(82, 27), "WORN", Ui.Gold, HorizontalAlignment.Center);
        for (int i = 0; i < Inventory.Layouts; i++)
        {
            bool on = i == _c.Bag.Layout;
            this.Text(Tab(i).Position + new Vector2(6, 13), $"{i + 1}", on ? Ui.Gold : _c.Bag.IsEmpty(i) ? Ui.Dim : Ui.Ink, HorizontalAlignment.Center);
        }
        this.Text(new Vector2(22, 216), "LOADOUTS", Ui.Gold);
        this.Text(new Vector2(148, 27), "PACK", Ui.Gold);
        for (int i = 0; i < Recipe.All.Length; i++)
        {
            float x = 338;
            foreach (var (item, n) in Recipe.All[i].Cost)
            {
                int have = _c.Bag.Count(PickupKind.Ingredient, (int)item);
                DrawTexture(SpriteBank.Pickup(PickupKind.Ingredient, (int)item).Tex, new Vector2(x, 49 + i * 29), new Color(1, 1, 1, have >= n ? 1 : 0.45f));
                this.Text(new Vector2(x + 18, 61 + i * 29), $"{have}/{n}", have >= n ? Ui.Ink : Ui.Dim);
                x += 62;
            }
        }

        foreach (Zone z in Grids) Grid(z);
        Item? held = Held;
        foreach (Item i in _c.Bag.Items) DrawItem(i, Corner(i), i.Rot, i == held ? 0.3f : 1);

        Item? about = held ?? Under(_mouse);
        if (about != null) Describe(about);
        else DescribeLayouts();
        this.Text(new Vector2(22, 253), "DRAG: MOVE   R: ROTATE   RMB: USE OR EQUIP   DRAG OUT: DROP   WHEEL: LOADOUT", Ui.Dim);
        if (held != null)
        {
            if (Target(held) is { } t)
            {
                bool ok = t.X >= 0 && t.Y >= 0 && _c.Bag.WouldMove(held, t.Zone, t.X, t.Y, _rot);
                foreach (var (x, y) in held.Shape(_rot).Cells())
                    if (Inventory.Grid(t.Zone).Has(t.X + x, t.Y + y))
                        DrawRect(new Rect2(CellAt(t.Zone, t.X + x, t.Y + y), new Vector2(Cell, Cell)), ok ? new Color(0.35f, 0.9f, 0.5f, 0.4f) : new Color(1, 0.3f, 0.25f, 0.4f));
            }
            var (_, w, h) = held.Shape(_rot);
            DrawItem(held, (_mouse - new Vector2(w, h) * Cell / 2).Round(), _rot, 0.8f);
        }
    }

    void DescribeLayouts()
    {
        string[] lines = { "CLICK A LOADOUT'S NUMBER TO", "HOLD IT. NEW WEAPONS FILL", "THEM IN ORDER. DRAG TO PAIR", "ONE-HANDED ONES." };
        for (int i = 0; i < lines.Length; i++) this.Text(new Vector2(148, 176 + i * 11), lines[i], Ui.Dim);
    }

    void Describe(Item i)
    {
        var at = new Vector2(148, 176);
        this.Text(at, ItemInfo.Name(i.Kind, i.Sub) + (i.Level > 1 ? $" +{i.Level - 1}" : ""), Ui.Gold);
        string about = ItemInfo.Hint(i.Kind, i.Sub) + (ItemInfo.IsBound(i.Kind, i.Sub) ? ". bound to you" : "");
        foreach (string line in PixelFont.Wrap(about.ToUpperInvariant(), 176)) this.Text(at += new Vector2(0, 11), line, Ui.Ink);
        if (i.Weapon is not { Info.Life: > 0 } worn) return;
        this.Text(new Vector2(326, 176), $"{MathF.Ceiling(worn.Condition * 100)}%", Ui.WearColor(worn.Condition), HorizontalAlignment.Right);
    }
}

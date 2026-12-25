using Bounty.Core.Art;
using Bounty.Core.Net;
using Bounty.Core.Sim;
using Bounty.Core.World;
using Godot;
using Side = Bounty.Core.World.Side;
using RoomTheme = Bounty.Core.World.Theme;

namespace Bounty;

public partial class Hud : Control
{
    readonly GameClient _c;
    readonly WorldView _view;
    readonly List<(string Text, float Age)> _toasts = new();
    const float GainTime = 1.6f;
    readonly List<(PickupKind Kind, int Sub, int Count, float Age)> _gains = new();
    float _time;
    public bool BigMap { get; set; }

    public Hud(GameClient c, WorldView view)
    {
        _c = c;
        _view = view;
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
    }

    public override void _Process(double delta)
    {
        _time += (float)delta;
        foreach (string t in _c.Toasts) _toasts.Add((t, 0));
        _c.Toasts.Clear();
        for (int i = _toasts.Count - 1; i >= 0; i--)
        {
            _toasts[i] = (_toasts[i].Text, _toasts[i].Age + (float)delta);
            if (_toasts[i].Age > 5) _toasts.RemoveAt(i);
        }
        if (_toasts.Count > 5) _toasts.RemoveAt(0);
        foreach (var (kind, sub, count) in _c.Gained)
        {
            int i = _gains.FindIndex(g => g.Kind == kind && g.Sub == sub);
            if (i < 0) _gains.Add((kind, sub, count, 0));
            else _gains[i] = (kind, sub, _gains[i].Count + count, 0);
        }
        _c.Gained.Clear();
        for (int i = _gains.Count - 1; i >= 0; i--)
        {
            _gains[i] = _gains[i] with { Age = _gains[i].Age + (float)delta };
            if (_gains[i].Age > GainTime) _gains.RemoveAt(i);
        }
        QueueRedraw();
    }

    public IEnumerable<string> Gains => _gains.Select(g => $"+{g.Count} {ItemInfo.Name(g.Kind, g.Sub)}");

    void DrawGains()
    {
        Vector2 at = (_view.SelfPos - _view.CameraOrigin).Round() - new Vector2(0, 16);
        int line = 0;
        foreach (string text in Gains)
        {
            float age = _gains[line].Age;
            this.Text(at - new Vector2(0, line * 10), text, new Color(Ui.Ink, Math.Clamp((GainTime - age) * 2.5f, 0, 1)), HorizontalAlignment.Center);
            line++;
        }
    }

    void Meter(Vector2 at, Vector2 size, float k, Color c)
    {
        DrawRect(new Rect2(at - Vector2.One, size + new Vector2(2, 2)), new Color(0.02f, 0.02f, 0.05f, 0.85f));
        DrawRect(new Rect2(at, new Vector2(MathF.Round(size.X * Math.Clamp(k, 0, 1)), size.Y)), c);
        DrawRect(new Rect2(at, new Vector2(MathF.Round(size.X * Math.Clamp(k, 0, 1)), 1)), c.Lightened(0.35f));
    }

    public override void _Draw()
    {
        if (_c.Room == null)
        {
            this.Text(new Vector2(240, 130), _c.Link == LinkState.Connecting ? "CONNECTING..." : _c.LinkError, Ui.Ink, HorizontalAlignment.Center);
            return;
        }
        Meter(new Vector2(8, 8), new Vector2(90, 6), _c.Hp / _c.MaxHp, _c.Hp < _c.MaxHp * 0.3f ? new Color(1, 0.3f, 0.25f) : new Color(0.35f, 0.85f, 0.5f));
        this.Text(new Vector2(103, 15), $"{MathF.Ceiling(_c.Hp)}", Ui.Ink);
        if (_c.Breath < 0.999f && _c.Alive)
        {
            Meter(new Vector2(8, 17), new Vector2(90, 4), _c.Breath, _c.Breath < 0.3f ? Ui.Bad : new Color(0.45f, 0.8f, 1));
            this.Text(new Vector2(103, 24), _c.Breath > 0 ? "BREATH" : "DROWNING", _c.Breath < 0.3f ? Ui.Bad : Ui.Ink);
        }
        for (int a = 1; a < (int)Ability.RedKey; a++)
        {
            int level = PlayerMove.Level(_c.Abilities, (Ability)a);
            bool have = level > 0;
            Color col = SpriteBank.Col(Models.GateRamp((Ability)a).C[3]);
            var at = new Vector2(8 + (a - 1) * 11, 25);
            DrawRect(new Rect2(at, new Vector2(8, 8)), new Color(0.05f, 0.05f, 0.08f, 0.8f));
            // The jetpack shows what fuel is left.
            float full = !have ? 0 : a == (int)Ability.Jetpack ? _c.Move.Fuel / PlayerMove.JetTime(_c.Abilities) : 1;
            DrawRect(new Rect2(at + new Vector2(0, 8 * (1 - full)), new Vector2(8, 8 * full)), col);
            for (int i = 0; i < level && level > 1; i++) DrawRect(new Rect2(at + new Vector2(i * 3, 10), new Vector2(2, 1)), col);
            DrawRect(new Rect2(at, new Vector2(8, 8)), new Color(col, have ? 1 : 0.35f), false);
        }
        bool two = _c.LeftWeapon != WeaponType.None && WeaponInfo.Of(_c.LeftWeapon).Hands == 2;
        for (int i = 0; i < Inventory.Layouts; i++) Loadout(new Vector2(244 + i * 46, 246), i);
        Hand(new Vector2(8, 242), _c.LeftWeapon, _c.LeftHand, _c.Bag.Hand(0), two ? "L+R" : "L");
        if (!two) Hand(new Vector2(118, 242), _c.RightWeapon, _c.RightHand, _c.Bag.Hand(1), "R");
        float kx = 66;
        for (int a = (int)Ability.RedKey; a <= (int)Ability.WhiteKey; a++)
        {
            int pieces = _c.Bag.Items.Count(i => i.Kind == PickupKind.Part && ItemInfo.KeyOf(i.Sub) == (Ability)a);
            bool whole = PlayerMove.Has(_c.Abilities, (Ability)a);
            if (!whole && pieces == 0) continue;
            DrawTexture(SpriteBank.Pickup(PickupKind.Ability, a).Tex, new Vector2(kx, 21), new Color(1, 1, 1, whole ? 1 : 0.35f));
            kx += 17;
            if (whole) continue;
            this.Text(new Vector2(kx, 32), $"{pieces}/3", Ui.Ink);
            kx += 20;
        }
        int kits = _c.Bag.Count(PickupKind.Medkit, 0);
        DrawTexture(SpriteBank.Pickup(PickupKind.Medkit, 0).Tex, new Vector2(4, 34), new Color(1, 1, 1, kits > 0 ? 1 : 0.35f));
        this.Text(new Vector2(22, 46), kits > 0 ? $"{kits} [{Controls.Hint("heal")}]" : "0", kits > 0 ? Ui.Ink : Ui.Dim);

        if (!BigMap) DrawMap(new Rect2(392, 8, 80, 50), false);
        RosterEntry host = _c.Roster.FirstOrDefault(r => r.Home == _c.Room.World);
        if (host.Name != null && host.Id != _c.Session) this.Text(new Vector2(472, 70), $"{host.Name}'S WORLD", Ui.Bad, HorizontalAlignment.Right);

        for (int i = 0; i < _toasts.Count; i++)
        {
            var (t, age) = _toasts[i];
            this.Text(new Vector2(240, (_c.Room.Kind == RoomKind.Core || _c.Room.Ghosts.Values.Any(g => g.Kind == EntKind.Lock || (g.Kind == EntKind.Creature && (Species)g.Sub == Species.Unoxcyte)) ? 42 : 24) + i * 11), t, new Color(Ui.Gold, Math.Clamp(5 - age, 0, 1)), HorizontalAlignment.Center);
        }
        if (_c.Alive) DrawGains();
        Prompt();
        BossBar();
        if (_c.KilledBy is { } by)
        {
            this.Text(new Vector2(240, 124), $"CLAIMED BY {by}", Ui.Bad, HorizontalAlignment.Center);
            this.Text(new Vector2(240, 137), "THIS WORLD IS LOST. OPENING ANOTHER...", Ui.Dim, HorizontalAlignment.Center);
        }
        if (_c.Victor is { } v)
        {
            DrawRect(new Rect2(0, 98, 480, 44), new Color(0.03f, 0.02f, 0.06f, 0.85f));
            this.Text(new Vector2(240, 116), v.Id == _c.Session ? "THE LEDGER IS CLOSED. YOU WIN" : $"{v.Name} REACHED THE CORE FIRST", Ui.Gold, HorizontalAlignment.Center);
            this.Text(new Vector2(240, 131), "NEW WORLDS SOON", Ui.Dim, HorizontalAlignment.Center);
        }
        if (BigMap)
        {
            DrawRect(new Rect2(Vector2.Zero, WorldView.View), new Color(0.02f, 0.02f, 0.05f, 0.88f));
            DrawMap(new Rect2(20, 26, 440, 222), true);
            this.Text(new Vector2(240, 18), "SURVEY MAP", Ui.Gold, HorizontalAlignment.Center);
            this.Text(new Vector2(240, 262), "P PORTAL  G GENERATOR  S SECURITY  V VAULT  C CACHE  GOLD: UNTRIED DOOR", Ui.Dim, HorizontalAlignment.Center);
        }
        DrawCross();
    }

    void DrawCross()
    {
        Vector2 m = _view.Mouse.Round();
        foreach (Vector2 d in new[] { Vector2.Right, Vector2.Left, Vector2.Up, Vector2.Down }) DrawLine(m + d * 3, m + d * 6, new Color(1, 0.9f, 0.6f, 0.9f));
    }

    void Hand(Vector2 at, WeaponType w, HandView h, Weapon? held, string key)
    {
        DrawRect(new Rect2(at, new Vector2(104, 24)), new Color(0.03f, 0.03f, 0.06f, 0.75f));
        this.Text(at + new Vector2(4, 9), key, Ui.Dim);
        int level = held?.Level ?? 1;
        WeaponInfo info = WeaponInfo.Of(w);
        this.Text(at + new Vector2(key.Length * 6 + 8, 9), info.Name + (level > 1 ? $"+{level - 1}" : ""), w == WeaponType.None ? Ui.Dim : Ui.Ink);
        var bar = at + new Vector2(4, 14);
        if (WeaponInfo.Heats(w)) Meter(bar, new Vector2(96, 3), h.Heat, h.Overheated ? Ui.Bad : WeaponInfo.Kind(w) == WeaponType.Laser ? new Color(1, 0.6f, 0.3f) : new Color(0.6f, 0.9f, 1));
        else if (info.Mag > 0 && h.Reload > 0) Meter(bar, new Vector2(96, 3), h.Reload, Ui.Dim);
        else if (info.Mag > 0) Meter(bar, new Vector2(96, 3), h.Mag / (float)info.Mag, Ui.Gold);
        if (held != null && info.Life > 0) Ui.Wear(this, bar + new Vector2(0, 5), 96, held.Condition);
    }

    void Loadout(Vector2 at, int layout)
    {
        const int cell = Models.GearCell;
        bool on = layout == _c.Bag.Layout, empty = _c.Bag.IsEmpty(layout);
        string key = Controls.Hint($"layout_{layout + 1}");
        this.Text(at + new Vector2(-2, 13), key.Length == 1 ? key : $"{layout + 1}", on ? Ui.Gold : empty ? new Color(Ui.Dim, 0.5f) : Ui.Dim, HorizontalAlignment.Right);
        var box = new Rect2(at, new Vector2(cell * 2, cell));
        DrawRect(box, on ? new Color(0.24f, 0.2f, 0.1f, 0.85f) : new Color(0.03f, 0.03f, 0.06f, 0.75f));
        for (int h = 0; h < 2; h++)
        {
            if (_c.Bag.InLayout(layout, h) is not { Weapon: { } w } i || (h == 1 && w.Big)) continue;
            Pic pic = SpriteBank.Icon(i.Kind, i.Sub);
            float wide = w.Big ? cell * 2 : cell;
            DrawTexture(pic.Tex, (at + new Vector2(h * cell + wide / 2, cell / 2f) - pic.Pivot).Round(), new Color(1, 1, 1, on ? 1 : 0.6f));
            if (w.Info.Life > 0) Ui.Wear(this, at + new Vector2(2, cell - 3), wide - 4, w.Condition);
        }
        DrawRect(box, on ? Ui.Gold : new Color(0.28f, 0.32f, 0.44f, 0.6f), false);
    }

    void Prompt()
    {
        if (!_c.Alive) return;
        Ghost? best = null;
        float bd = float.PositiveInfinity;
        var self = _c.Move.Pos;
        foreach (Ghost g in _c.Room!.Ghosts.Values)
        {
            if (WorldView.Owned(_c, g) || Interact.UseDistance(g.Kind, g.Sub, g.Pos, self) is not { } d) continue;
            if (d < bd) (best, bd) = (g, d);
        }
        string? text = null, sub = null;
        string use = $"[{Controls.Hint("interact")}]";
        if (best != null)
        {
            text = best.Kind switch
            {
                EntKind.Portal => (PortalState)best.Sub switch
                {
                    PortalState.Open => $"{use} ENTER PORTAL",
                    PortalState.Searching => "PORTAL SEARCHING FOR ANOTHER WORLD",
                    _ => "PORTAL HAS NO POWER",
                },
                EntKind.Generator => best.Sub == 0 ? $"{use} START GENERATOR" : "GENERATOR RUNNING",
                EntKind.Terminal => $"{use} READ SURVEY",
                _ => (PickupKind)best.Sub == PickupKind.Weapon ? $"{use} {WeaponInfo.Of((WeaponType)best.A).Name}" : $"{use} {ItemInfo.Name((PickupKind)best.Sub, best.A)}",
            };
            if (best.Kind == EntKind.Portal && (PortalState)best.Sub == PortalState.Off) sub = "FIND THE GENERATOR ROOM";
            if (best.Kind == EntKind.Generator && best.Sub == 0) sub = "OPENS THE CORE DOOR AND YOUR PORTALS. HUNTERS CAN COME THROUGH";
            if (best.Kind == EntKind.Pickup && (PickupKind)best.Sub == PickupKind.Weapon)
            {
                WeaponInfo w = WeaponInfo.Of((WeaponType)best.A);
                sub = $"{w.Hands}-HANDED. {w.Hint}".ToUpperInvariant();
            }
        }
        bool gated = false, shut = false;
        foreach (Gate g in _c.Room.Gates)
            if (g.Overlaps(self, new System.Numerics.Vector2(26, 20)) && !PlayerMove.Has(_c.Abilities, g.Ability))
            {
                if (g.Ability == Ability.Clearance)
                {
                    shut = true;
                    continue;
                }
                gated = true;
                text = $"LOCKED: NEEDS {AbilityInfo.Name(g.Ability)}";
                if (g.Ability == Ability.CorePower) text = "CORE DOOR LOCKED: NO POWER";
                sub = g.Ability == Ability.CorePower ? "START THE GENERATOR, FAR AROUND THE OUTER RING" : "MADE OF THREE PIECES. TERMINALS SHOW WHERE THEY ARE";
            }
        if (shut && !gated)
        {
            text = "DOOR SHUT: LOCKDOWN";
            sub = "DESTROY THE SECURITY TERMINALS";
        }
        if (_c.Move.Held)
        {
            text = _time % 0.4f < 0.28f ? "HELD FAST" : "";
            sub = "KEEP ATTACKING TO BREAK FREE";
        }
        if (text != null) this.Text(new Vector2(240, 218), text, Ui.Ink, HorizontalAlignment.Center);
        if (sub != null) this.Text(new Vector2(240, 228), sub, Ui.Dim, HorizontalAlignment.Center);
    }

    void BossBar()
    {
        int locks = _c.Room!.Ghosts.Values.Count(g => g.Kind == EntKind.Lock);
        if (locks > 0) this.Text(new Vector2(240, 12), $"LOCKDOWN: {locks} TERMINAL{(locks == 1 ? "" : "S")} LEFT", Ui.Bad, HorizontalAlignment.Center);
        if (_c.Room.Ghosts.Values.FirstOrDefault(g => g.Kind == EntKind.Creature && (Species)g.Sub == Species.Unoxcyte) is { } blob)
        {
            float y = locks > 0 ? 24 : 12;
            this.Text(new Vector2(240, y), "UNOXCYTE", Ui.Bad, HorizontalAlignment.Center);
            Meter(new Vector2(150, y + 4), new Vector2(180, 4), blob.Hp, new Color(0.85f, 0.3f, 0.34f));
        }
        Ghost? b = _c.Room.Ghosts.Values.FirstOrDefault(g => g.Kind == EntKind.Boss);
        if (b == null) return;
        bool asleep = b.Anim == (int)BossMove.Dormant;
        this.Text(new Vector2(240, 12), asleep ? "THE LEDGER (DORMANT)" : "THE LEDGER", Ui.Bad, HorizontalAlignment.Center);
        Meter(new Vector2(150, 16), new Vector2(180, 4), b.Hp, (b.B & 1) != 0 ? new Color(1, 0.35f, 0.25f) : new Color(0.4f, 0.42f, 0.5f));
    }

    static Color RoomColor(RoomView r) => r.Kind switch
    {
        RoomKind.Portal => new Color(0.5f, 0.32f, 0.8f),
        RoomKind.Security => new Color(0.6f, 0.3f, 0.4f),
        RoomKind.Generator => new Color(0.25f, 0.55f, 0.6f),
        RoomKind.Vault => new Color(0.75f, 0.6f, 0.2f),
        RoomKind.Cache => new Color(0.65f, 0.4f, 0.25f),
        RoomKind.Core => new Color(0.85f, 0.25f, 0.22f),
        _ => SpriteBank.Col(new Ramp(TerrainPainter.RockHue(r.Theme), r.Theme == RoomTheme.Base ? 0.1f : 0.35f, 0.42f).C[2]),
    };

    void DrawMap(Rect2 area, bool big)
    {
        DrawRect(area, new Color(0.03f, 0.03f, 0.06f, big ? 0.6f : 0.75f));
        if (!_c.Maps.TryGetValue(_c.Room!.World, out var rooms) || !rooms.TryGetValue(_c.Room.Id, out RoomView? here)) return;
        var self = _c.Move.Pos;
        var cellPos = new Vector2(here.X + self.X / 512, here.Y + self.Y / 288);
        Vector2 cell = new(11, 7), focus = cellPos;
        if (big)
        {
            var lo = new Vector2(rooms.Values.Min(r => r.X), rooms.Values.Min(r => r.Y));
            var hi = new Vector2(rooms.Values.Max(r => r.X + r.CW), rooms.Values.Max(r => r.Y + r.CH));
            float unit = MathF.Floor(Math.Clamp(MathF.Min(area.Size.X / (hi.X - lo.X + 1) / 2, area.Size.Y / (hi.Y - lo.Y + 1)), 6, 16));
            (cell, focus) = (new Vector2(unit * 2, unit), (lo + hi) / 2);
        }
        Vector2 origin = (area.GetCenter() - focus * cell).Round();
        foreach (RoomView r in rooms.Values)
        {
            var rect = new Rect2(origin + new Vector2(r.X, r.Y) * cell + Vector2.One, new Vector2(r.CW, r.CH) * cell - new Vector2(2, 2)).Intersection(area);
            if (!rect.HasArea()) continue;
            Color c = RoomColor(r);
            DrawRect(rect, r.Id == here.Id ? c.Lightened(0.25f) : c);
            string mark = r.Kind switch
            {
                RoomKind.Portal => "P", RoomKind.Vault => "V", RoomKind.Generator => "G", RoomKind.Security => "S", RoomKind.Cache => "C", RoomKind.Core => "!", _ => "",
            };
            if (big) this.Text(rect.GetCenter() + new Vector2(0, 4), mark, Colors.White, HorizontalAlignment.Center);
        }
        foreach (RoomView r in rooms.Values)
            foreach (ExitView e in r.Exits)
            {
                Vector2 c = origin + (new Vector2(e.X, e.Y) + new Vector2(0.5f, 0.5f)) * cell;
                bool side = e.Side is Side.Left or Side.Right;
                c += e.Side switch { Side.Left => new Vector2(-cell.X / 2, 0), Side.Right => new Vector2(cell.X / 2, 0), Side.Up => new Vector2(0, -cell.Y / 2), _ => new Vector2(0, cell.Y / 2) };
                if (!area.Grow(-1).HasPoint(c)) continue;
                Color col = e.Gate != Ability.None ? SpriteBank.Col(Models.GateRamp(e.Gate).C[4]) : e.Used ? new Color(0.6f, 0.64f, 0.72f) : Ui.Gold;
                Vector2 size = (side ? new Vector2(2, 3) : new Vector2(3, 2)) * (big && cell.Y > 9 ? 2 : 1);
                DrawRect(new Rect2((c - size / 2).Round(), size), col);
            }
        if (_c.Markers.TryGetValue(_c.Room.World, out var marks))
            foreach (var (x, y, kind) in marks)
            {
                Vector2 c = origin + (new Vector2(x, y) + new Vector2(0.5f, 0.5f)) * cell;
                if (area.Grow(-3).HasPoint(c)) DrawColoredPolygon(new[] { c + Vector2.Up * 3, c + Vector2.Right * 3, c + Vector2.Down * 3, c + Vector2.Left * 3 }, kind switch { RoomKind.Vault => Ui.Gold, RoomKind.Security => Ui.Ink, _ => new Color(0.75f, 0.5f, 1) });
            }
        foreach (var (who, x, y) in _c.Radar)
        {
            Vector2 c = (origin + new Vector2(x, y) * cell).Clamp(area.Position + new Vector2(3, 3), area.End - new Vector2(3, 3)).Round();
            Color col = who == 0 ? new Color(1, 0.35f, 0.4f) : new Color(1, 0.72f, 0.25f);
            DrawArc(c, 2 + _time % 1 * 5, 0, MathF.Tau, 12, new Color(col, 1 - _time % 1));
            DrawRect(new Rect2(c - (who == 0 ? new Vector2(2, 2) : Vector2.One), who == 0 ? new Vector2(4, 4) : new Vector2(3, 3)), col);
        }
        Vector2 me = (origin + cellPos * cell).Round();
        if (_time % 0.8f < 0.55f) DrawRect(new Rect2(me - Vector2.One, new Vector2(3, 3)), Colors.White);
        DrawRect(area, new Color(0.28f, 0.32f, 0.44f), false);
    }
}

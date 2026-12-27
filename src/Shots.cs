using Bounty.Core;
using Bounty.Core.Net;
using Bounty.Core.Sim;
using Bounty.Core.World;
using Godot;
using Side = Bounty.Core.World.Side;
using Theme = Bounty.Core.World.Theme;
using V2 = System.Numerics.Vector2;

namespace Bounty;

/// Developer tool: stages scenes against a local server and saves PNGs to shots/. Also renders a sheet of every sprite.
public partial class Shots : Node
{
    const int Port = 27955;
    ServerNode _server = null!;
    ClientNode _client = null!;

    /// The only player.
    const uint Me = 0;
    LocalServer Game => _server.Game!;
    LocalServer.PlayerInfo S => Game.Player(Me);

    public override async void _Ready()
    {
        try
        {
            await Sheet();
            await Scenes();
        }
        catch (Exception e)
        {
            GD.PrintErr(e);
        }
        GetTree().Quit();
    }

    async Task Frames(int n)
    {
        for (int i = 0; i < n; i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
    }

    async Task Save(string name)
    {
        await ToSignal(RenderingServer.Singleton, RenderingServerInstance.SignalName.FramePostDraw);
        GetViewport().GetTexture().GetImage().SavePng($"res://shots/{name}.png");
        GD.Print("saved ", name);
    }

    async Task Sheet()
    {
        var pics = new List<Pic>();
        for (int c = 0; c < 4; c++) pics.Add(SpriteBank.Player(c, 0, 0));
        for (int f = 0; f < 6; f++) pics.Add(SpriteBank.Player(0, 1, f / 12f + 0.01f));
        for (int f = 0; f < 6; f++) pics.Add(SpriteBank.Player(0, 6, f / 12f + 0.01f));
        for (int a = 2; a < 5; a++) pics.Add(SpriteBank.Player(1, a, 0));
        for (int s = 0; s < (int)Species.Count; s++)
            foreach (int st in new[] { 0, (int)AiState.Attack }) pics.Add(SpriteBank.Creature((Species)s, st, 0.13f));
        for (int w = 1; w < (int)WeaponType.Count; w++) pics.Add(SpriteBank.Weapon((WeaponType)w, 0, 0, false));
        for (int i = 0; i < (int)Flora.Count; i++) pics.Add(SpriteBank.Flora((Flora)i, i));
        foreach (EntKind k in new[] { EntKind.Crate, EntKind.Lamp, EntKind.Terminal, EntKind.Portal, EntKind.Bank, EntKind.Generator }) pics.Add(SpriteBank.Prop(k, 0));
        for (int i = 0; i < 5; i++) pics.Add(SpriteBank.Pickup(PickupKind.Ingredient, i));
        pics.Add(SpriteBank.Pickup(PickupKind.Module, 1));
        pics.Add(SpriteBank.Pickup(PickupKind.Medkit, 0));
        for (int i = 1; i <= (int)Ability.WhiteKey; i++) pics.Add(SpriteBank.Pickup(PickupKind.Ability, i));
        for (int i = 0; i < ItemInfo.Parts; i++) pics.Add(SpriteBank.Pickup(PickupKind.Part, i));
        for (int i = 0; i < 16; i++) pics.Add(SpriteBank.Shot((ShotKind)i));
        var img = Image.CreateEmpty(640, 420, false, Image.Format.Rgba8);
        img.Fill(new Color(0.2f, 0.21f, 0.27f));
        int x = 4, y = 4, row = 0;
        foreach (Pic p in pics)
        {
            Image i = p.Tex.GetImage();
            if (x + i.GetWidth() > 636) (x, y, row) = (4, y + row + 3, 0);
            img.BlendRect(i, new Rect2I(0, 0, i.GetWidth(), i.GetHeight()), new Vector2I(x, y));
            x += i.GetWidth() + 3;
            row = Math.Max(row, i.GetHeight());
        }
        Image boss = SpriteBank.Boss(true, 2).Tex.GetImage();
        img.BlendRect(boss, new Rect2I(0, 0, boss.GetWidth(), boss.GetHeight()), new Vector2I(505, 265));
        img.Resize(1280, 840, Image.Interpolation.Nearest);
        img.SavePng("res://shots/sheet.png");
        await Frames(1);
    }

    void Warp(V2 at)
    {
        Game.Warp(Me, at);
        Game.SetBody(Me, 100, 1000);
    }

    void Give(PickupKind kind, int sub, int count = 1, int level = 1, float condition = 1) => Game.Give(Me, kind, sub, count, level, condition);

    async Task<bool> GoTo(Func<LocalServer.RoomInfo, bool> want)
    {
        int id = Game.Rooms(Me).ToList().FindIndex(r => want(r));
        return id >= 0 && await Enter(id);
    }

    async Task<bool> Enter(int room)
    {
        Game.Place(Me, room);
        await Frames(40);
        Game.SetBody(Me, 100, 1000);
        return S.Room == room;
    }

    void Arm(params WeaponType[] w) => Arm(1, w);

    void Arm(float condition, params WeaponType[] w)
    {
        Game.EmptyBag(Me);
        foreach (WeaponType t in w) Give(PickupKind.Weapon, (int)t, condition: condition);
    }

    void Key(string action, bool down)
    {
        InputEvent e = (InputEvent)InputMap.ActionGetEvents(action)[0].Duplicate();
        if (e is InputEventKey k) k.Pressed = down;
        if (e is InputEventMouseButton m) (m.Pressed, m.Position) = (down, _client.Input_.Mouse);
        GetViewport().PushInput(e, true);
    }

    void Aim(float x, float y) => GetViewport().PushInput(new InputEventMouseMotion { Position = new Vector2(x, y) }, true);
    void Click(bool down) => GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = down, Position = _client.Input_.Mouse }, true);

    /// Next to an exit of the room the player is in.
    void WarpTo(LocalServer.ExitInfo e, float dx, float dy) =>
        Warp(new V2(e.X * 8 + (e.Side == Side.Left ? dx : e.Side == Side.Right ? -dx : 0), e.Y * 8 + dy));

    async Task SpawnList()
    {
        _client.ToggleDebug();
        _client.Game.Gained.Add((PickupKind.Ingredient, 0, 3));
        _client.Game.Gained.Add((PickupKind.Medkit, 0, 1));
        Aim(200, 203);
        await Frames(10);
        await Save("debug_tile");
        Aim(400, 150);
        await Frames(10);
        await Save("debug_hud");
        foreach (string tab in new[] { "WEAPONS", "ABILITIES", "ENEMIES" })
        {
            Vector2 at = _client.Debug!.TabAt(tab);
            Aim(at.X, at.Y);
            Key("fire_left", true);
            await Frames(3);
            Key("fire_left", false);
            Aim(400, 150);
            await Frames(10);
            await Save("debug_" + tab.ToLowerInvariant());
        }
        _client.ToggleDebug();
    }

    /// Both sides of one door for every pair of biomes that meet, and of one hatch.
    async Task Doors()
    {
        var rooms = Game.Rooms(Me).ToList();
        var seen = new HashSet<(Theme, Theme, bool)>();
        for (int id = 0; id < rooms.Count; id++)
        {
            foreach (LocalServer.ExitInfo e in Game.Exits(Me, id))
            {
                (Theme here, Theme there) = (rooms[id].Theme, rooms[e.Neighbor].Theme);
                bool hatch = e.Side is Side.Up or Side.Down;
                if (e.Secret || here >= there || e.Side is Side.Left or Side.Up || !seen.Add((here, there, hatch))) continue;
                foreach ((int room, int other, string side) in new[] { (id, (int)e.Neighbor, "a"), (e.Neighbor, id, "b") })
                {
                    if (!await Enter(room)) continue;
                    Game.ClearCreatures(Me);
                    WarpTo(Game.Exits(Me, room).First(o => o.Neighbor == other), 24, hatch && side == "a" ? -40 : 0);
                    await Frames(12);
                    await Save($"door_{here}_{there}_{(hatch ? "hatch" : "side")}_{side}");
                }
            }
        }
    }

    async Task CoreDoor(string name)
    {
        int core = Game.Rooms(Me).ToList().FindIndex(r => r.Kind == RoomKind.Core);
        if (!await Enter(Game.Exits(Me, core)[0].Neighbor)) return;
        Give(PickupKind.Ability, (int)Ability.WhiteKey);
        WarpTo(Game.Exits(Me, S.Room).First(e => e.Neighbor == core), 24, -2);
        await Frames(30);
        await Save("core_door_" + name);
    }

    /// Lives of dummies start here, well away from those of players.
    const uint FirstDummy = 1000;

    async Task Arsenal()
    {
        await GoTo(n => n.Kind == RoomKind.Gate);
        Arm(WeaponType.Sidearm);
        Warp(new V2(256, 200));
        await Frames(50);
        V2 at = S.Pos;
        for (int page = 0; page * 10 + 1 < (int)WeaponType.Count; page++)
        {
            int count = Math.Min(10, (int)WeaponType.Count - page * 10 - 1);
            for (int i = 0; i < count; i++) Game.AddDummy(Me, FirstDummy + (uint)i, 2 + i % 5, (WeaponType)(page * 10 + i + 1), at + new V2((i - 4.5f) * 46, 0));
            // Nothing else happens here, so updates are rare.
            await Frames(40);
            await Save($"arsenal_{page}");
            for (int i = 0; i < count; i++) Game.RemoveDummy(Me, FirstDummy + (uint)i);
        }
        foreach (WeaponType w in new[] { WeaponType.FreezeRay, WeaponType.FlameThrower, WeaponType.Ricochet, WeaponType.WallGun, WeaponType.Mines, WeaponType.Grenades, WeaponType.Swapper })
        {
            Warp(at);
            Game.AddDummy(Me, FirstDummy, 3, WeaponType.Shotgun, at + new V2(110, 0));
            Arm(w);
            Aim(400, w is WeaponType.Grenades or WeaponType.Mines ? 120 : 150);
            await Frames(5);
            Key("fire_left", true);
            await Frames(w == WeaponType.FreezeRay ? 62 : w is WeaponType.WallGun or WeaponType.Swapper ? 24 : 45);
            await Save($"new_{w}");
            Key("fire_left", false);
            Game.RemoveDummy(Me, FirstDummy);
            await Frames(40);
        }
    }

    /// Keycard pieces that lie out of reach.
    async Task PlayerList()
    {
        var hidden = new SubViewport { Size = new Vector2I(480, 270) };
        AddChild(hidden);
        var others = new[] { "PREY", "SOMEONE WITH A LONG NAME" }.Select(n => new ClientNode("127.0.0.1", Port, n)).ToArray();
        foreach (ClientNode other in others) hidden.AddChild(other);
        await Frames(60);
        Game.Hurt(others[0].Game.Slot, 999, Me);
        await Frames(80);
        foreach (string tab in new[] { "players", "settings" })
        {
            Key("players", true);
            await Frames(5);
            if (tab != "players") _client.FindChildren("*", "Button", true, false).Cast<Button>().First(b => b.Text == tab.ToUpperInvariant()).EmitSignal(BaseButton.SignalName.Pressed);
            await Frames(15);
            await Save("list_" + tab);
            Key("players", true);
        }
        foreach (ClientNode other in others) other.QueueFree();
    }

    async Task Bag()
    {
        await GoTo(n => n.Kind == RoomKind.Normal);
        Game.ClearCreatures(Me);
        Game.SetBody(Me, 100, 1000);
        Arm(WeaponType.Saber, WeaponType.Bombs, WeaponType.Sniper);
        for (int i = 0; i < (int)Ingredient.Count; i++) Give(PickupKind.Ingredient, i, 3 + i * 12);
        for (int i = 0; i < (int)Module.Count; i++) Give(PickupKind.Module, i);
        foreach (int part in new[] { 0, 1, 3 }) Give(PickupKind.Part, part);
        Give(PickupKind.Ability, (int)Ability.WhiteKey);
        Give(PickupKind.Medkit, 0, 4);
        Key("inventory", true);
        Aim(345, 30);
        await Frames(20);
        await Save("bag_0");
        Aim(440, 262);
        await Frames(10);
        await Save("bag_1");
        Key("inventory", true);
        Game.Summon(Me, _client.Game.Move.Pos - new V2(130, 0));
        await Frames(60);
        await Save("bag_blob");
    }

    async Task Cliffs()
    {
        int[] rooms = Game.Rooms(Me).Select((r, i) => (r, i)).Where(p => p.r.Kind == RoomKind.Normal).Select(p => p.i).ToArray();
        int found = 0;
        foreach (int room in rooms)
        {
            if (found == 3 || !await Enter(room)) continue;
            var ghosts = _client.Game.Room!.Ghosts.Values;
            Ghost? part = ghosts.FirstOrDefault(g => g.Kind == EntKind.Pickup && (PickupKind)g.Sub == PickupKind.Part);
            if (part == null || !ghosts.Any(g => g.Kind == EntKind.Lamp && MathF.Abs(g.Pos.X - part.Pos.X) < 3 && MathF.Abs(g.Pos.Y - part.Pos.Y) < 24)) continue;
            Game.ClearCreatures(Me);
            float middle = MathF.Floor(part.Pos.X / 512) * 512 + 256;
            Warp(new V2(middle, 200));
            await Frames(60);
            await Save($"cliff_{found++}");
        }
    }

    async Task Portals()
    {
        await GoTo(n => n.Kind == RoomKind.Portal);
        V2 at = Game.Find(Me, EntKind.Portal)!.Value.Pos;
        Warp(at + new V2(50, 20));
        await Frames(40);
        foreach (PortalState state in Enum.GetValues<PortalState>())
        {
            Game.SetSub(Me, EntKind.Portal, (int)state);
            await Frames(90);
            await Save($"portal_{state}");
        }
        Game.SetSub(Me, EntKind.Portal, 0);

        var other = new ClientNode("127.0.0.1", Port, "PREY");
        var hidden = new SubViewport { Size = new Vector2I(480, 270) };
        AddChild(hidden);
        hidden.AddChild(other);
        await Frames(60);
        Game.SetBody(other.Game.Slot, 1e6f, 1e6f);
        Game.OpenPortal(Me);
        await Frames(10);
        Warp(at);
        Key("interact", true);
        await Frames(60);
        Key("interact", false);
        await Frames(40);
        await Save("portal_hunting");
        Game.Place(other.Game.Slot, S.Room);
        await Frames(60);
        await Save("portal_prey_near");
        int slot = (int)other.Game.Slot;
        await GoHome();
        Game.Place((uint)slot, 0);
        await Frames(40);
        await Save("portal_home");
        hidden.QueueFree();
        await Frames(20);
    }

    async Task GoHome()
    {
        Warp(Game.Find(Me, EntKind.Portal)!.Value.Pos);
        await Frames(10);
        Key("interact", true);
        await Frames(10);
        Key("interact", false);
        await Frames(60);
    }

    async Task Abilities()
    {
        await GoTo(n => n.Kind == RoomKind.Gate);
        Game.EmptyBag(Me);
        Give(PickupKind.Ability, (int)Ability.PhaseDash);
        Give(PickupKind.Ability, (int)Ability.RocketJump, 2);
        Give(PickupKind.Ability, (int)Ability.PowerJump, 3);
        Give(PickupKind.Ability, (int)Ability.Jetpack, 2);
        Give(PickupKind.Part, 0);
        Give(PickupKind.Part, 1);
        Give(PickupKind.Ability, (int)Ability.GreenKey);
        Warp(new V2(256, 200));
        await Frames(60);
        Key("jump", true);
        await Frames(8);
        await Save("power_jump");
        for (int i = 0; i < 3; i++)
        {
            Key("jump", false);
            await Frames(6);
            Key("jump", true);
            await Frames(i == 2 ? 22 : 6);
            if (i != 1) await Save(i == 0 ? "rocket_jump" : "jetpack");
        }
        Key("jump", false);
        await Frames(60);
        Key("inventory", true);
        await Frames(10);
        await Save("abilities");
        Key("inventory", true);
        await Frames(10);
    }

    /// Shardbacks from up close, on the ground and up walls, with where they are on screen.
    async Task Crawl()
    {
        int seen = 0;
        for (int id = 0; id < Game.Rooms(Me).Count() && seen < 4; id++)
        {
            var n = Game.Rooms(Me).ElementAt(id);
            if (n.Kind != RoomKind.Normal || n.Theme is not (Theme.Cavern or Theme.Ice) || !await Enter(id)) continue;
            if (_client.Game.Room!.Ghosts.Values.FirstOrDefault(g => g.Kind == EntKind.Creature && (Species)g.Sub == Species.Shardback) is not { } g) continue;
            Warp(g.Pos + new V2(60, -30));
            for (int i = 0, flat = 0, up = 0; i < 700 && (flat < 6 || up < 6); i++)
            {
                await Frames(1);
                bool climbs = !g.Has(EntFlags.Ground) && g.Vel.Y < 0;
                if (i % 8 != 0 || (climbs ? up : flat) >= 6 || !climbs && i % 24 != 0) continue;
                Vector2 at = new Vector2(g.Pos.X, g.Pos.Y) - _client.View.CameraOrigin;
                if (!new Rect2(40, 40, 400, 190).HasPoint(at)) continue;
                string name = climbs ? $"crawl_{seen}_up_{up++}" : $"crawl_{seen}_flat_{flat++}";
                GD.Print($"at {name} {(int)at.X} {(int)at.Y}");
                await Save(name);
            }
            seen++;
        }
    }

    /// The scanner, what it writes down, every tab of the menu, and a shardback in a few rooms.
    async Task Scanning()
    {
        Arm(WeaponType.Scanner);
        Vector2 On(V2 pos) => new Vector2(pos.X, pos.Y) - _client.View.CameraOrigin;
        async Task Read(Func<Ghost, bool> which, string? name, int side = 60)
        {
            if (_client.Game.Room!.Ghosts.Values.FirstOrDefault(which) is not { } g) return;
            Warp(g.Pos + new V2(side, -4));
            await Frames(50);
            for (int i = 0; i < 140; i++)
            {
                Vector2 at = On(g.Pos);
                Aim(at.X, at.Y);
                if (i == 3) Click(true);
                if (i == 85 && name != null) await Save(name);
                await Frames(1);
            }
            Click(false);
            await Frames(5);
        }
        await Read(g => g.Kind == EntKind.Crate, "scan_crate");
        await Read(g => g.Kind == EntKind.Portal, "scan_portal", 80);
        Arm(WeaponType.Bombs);
        Aim(400, 120);
        Click(true);
        await Frames(3);
        Click(false);
        await Frames(80);
        Arm(WeaponType.Scanner);
        await Read(g => g.Kind == EntKind.Shot, "scan_bomb", 40);
        for (int id = 0, seen = 0; id < Game.Rooms(Me).Count() && seen < 3; id++)
        {
            var n = Game.Rooms(Me).ElementAt(id);
            if (n.Kind != RoomKind.Normal || n.Theme is not (Theme.Cavern or Theme.Ice) || !await Enter(id)) continue;
            if (!_client.Game.Room!.Ghosts.Values.Any(Is)) continue;
            Ghost g = _client.Game.Room.Ghosts.Values.First(Is);
            Warp(g.Pos + new V2(70, -20));
            for (int i = 0; i < 5; i++)
            {
                await Frames(35);
                await Save($"shardback_{seen}_{i}");
            }
            await Read(Is, $"scan_shardback_{seen}");
            await Read(g => g.Kind == EntKind.Flora, null, 30);
            seen++;
        }
        static bool Is(Ghost g) => g.Kind == EntKind.Creature && (Species)g.Sub == Species.Shardback;
        Key("inventory", true);
        foreach (string tab in GameMenu.Tabs)
        {
            Button b = _client.FindChildren("*", "Button", true, false).Cast<Button>().First(b => b.Text == tab.ToUpperInvariant());
            b.EmitSignal(BaseButton.SignalName.Pressed);
            await Frames(10);
            await Save("menu_" + tab);
        }
        Key("inventory", true);
    }

    async Task Feeding()
    {
        for (int id = 0; id < Game.Rooms(Me).Count(); id++)
        {
            if (Game.Rooms(Me).ElementAt(id).Kind != RoomKind.Normal || !await Enter(id)) continue;
            // Something on foot, and not in a corner behind the HUD.
            if (Game.Find(Me, EntKind.Creature) is not { } beast || (Species)beast.Sub is not (Species.Skitter or Species.Mosshorn)) continue;
            TileGrid tiles = _client.Game.Room!.Grid;
            if (beast.Pos.Y < 150 || beast.Pos.X < 100 || beast.Pos.X > tiles.W * 8 - 150) continue;
            Game.EmptyBag(Me);
            Give(PickupKind.Ingredient, (int)Ingredient.Biomass, 3);
            Warp(beast.Pos - new V2(20, 4));
            await Frames(20);
            if (_client.Game.Bag.Items.Count == 0) continue;
            _client.Game.Discard(_client.Game.Bag.Items[0].Id);
            await Frames(150);
            if (!_client.Game.Room!.Ghosts.Values.Any(g => g.Has(EntFlags.Fed))) continue;
            await Save("feeding");
            return;
        }
    }

    async Task Hunt()
    {
        Arm(WeaponType.Shotgun);
        for (int id = 0; id < Game.Rooms(Me).Count(); id++)
        {
            var info = Game.Rooms(Me).ElementAt(id);
            if (info.Kind != RoomKind.Normal || info.Theme != Theme.UnoxVein || !await Enter(id)) continue;
            Game.ClearCreatures(Me);
            if (!Game.Summon(Me, _client.Game.Move.Pos - new V2(130, 0))) continue;
            Aim(120, 130);
            var seen = new HashSet<bool>();
            // It arrives either way by chance.
            for (int i = 0; i < 16 && seen.Count < 2; i++)
            {
                Game.Summon(Me, _client.Game.Move.Pos - new V2(i % 2 == 0 ? 170 : -170, i / 2 % 2 * 60));
                await Frames(45);
                bool floor = false;
                for (int k = 0; k < 60 && !floor; k++)
                {
                    await Frames(1);
                    floor = Blob(g => g.Has(EntFlags.Ground));
                }
                if (floor) await Frames(20);
                if (!seen.Add(floor)) continue;
                for (int k = 0; k < 3; k++)
                {
                    await Save($"unoxcyte_{(floor ? "floor" : "wall")}_{k}");
                    await Frames(14);
                }
            }
            Game.SetBody(Me, 100, 0);
            for (int i = 0; i < 900 && !Blob(g => (AiState)g.Anim == AiState.Attack); i++) await Frames(1);
            await Frames(8);
            await Save("unoxcyte_pull");
            for (int i = 0; i < 900 && !_client.Game.Move.Held; i++) await Frames(1);
            Game.SetBody(Me, 60, 0);
            await Frames(40);
            await Save("unoxcyte_grip");
            Game.SetBody(Me, 100, 1000);
            Arm(WeaponType.Sidearm, WeaponType.Radar);
            await Frames(40);
            await Save("radar");
            break;
        }
        Arm(WeaponType.Sidearm, WeaponType.Radar);
        for (int id = 0; id < Game.Rooms(Me).Count(); id++)
        {
            var info = Game.Rooms(Me).ElementAt(id);
            if (info.Kind != RoomKind.Normal || info.Theme != Theme.Base || !await Enter(id)) continue;
            if (!_client.Game.Room!.Gates.Any(g => g.Ability == Ability.Clearance)) continue;
            Game.ClearCreatures(Me);
            TileGrid grid = _client.Game.Room.Grid;
            for (int x = 10; x < grid.W - 10 && Game.Find(Me, EntKind.Lock) == null; x += 6)
            {
                Warp(new V2(x * 8, 25 * 8));
                await Frames(12);
            }
            if (Game.Find(Me, EntKind.Lock) is not { } first) continue;
            Warp(first.Pos + new V2(first.Pos.X < grid.W * 4 ? 40 : -40, 0));
            await Frames(16);
            await Save("lockdown");
            await Frames(60);
            await Save("lockdown_up");
            Gate door = _client.Game.Room.Gates.Where(g => g.Ability == Ability.Clearance).MaxBy(g => g.Y1 - g.Y0);
            Warp(new V2(door.X0 < 100 ? door.X1 + 20 : door.X0 - 20, door.Y1 - 12));
            await Frames(40);
            await Save("lockdown_door");
            break;
        }
    }

    /// Walks about at a high frame rate and counts how often what should glide goes back and forth on the screen.
    async Task Motion()
    {
        Engine.MaxFps = 144;
        int[] bases = Game.Rooms(Me).Select((r, i) => (r, i)).Where(p => p.r.Kind == RoomKind.Normal && p.r.Theme == Theme.Base).Select(p => p.i).ToArray();
        float? start = null;
        for (int i = 0; i < bases.Length && start == null; i++)
            if (await Enter(bases[i])) start = LevelStretch(_client.Game.Room!.Grid);
        if (start == null) return;
        Game.ClearCreatures(Me);
        Warp(new V2(start.Value, 200));
        await Frames(60);
        foreach (string way in new[] { "right", "left" })
        {
            Key(way, true);
            await Frames(45);
            var body = new List<float>();
            var ground = new List<float>();
            var shown = new List<float>();
            ulong end = Time.GetTicksMsec() + 1500;
            for (int i = 0; i < 2000 && Time.GetTicksMsec() < end; i++)
            {
                await ToSignal(RenderingServer.Singleton, RenderingServerInstance.SignalName.FramePostDraw);
                body.Add(_client.View.SelfPixel.X);
                ground.Add(_client.View.Position.X);
                shown.Add(_client.View.SelfPos.X);
            }
            Key(way, false);
            await Frames(30);
            GD.Print($"motion {way}: {body.Count} frames, body on screen moved {Steps(body)} times and turned {Turns(body)}, ground turned {Turns(ground)}, player still in {body.Count - 1 - Steps(shown)} frames, x {shown[0]:0} to {shown[^1]:0}");
        }
    }

    /// Where a walk of 20 tiles to the right goes over level ground while the camera follows.
    public static float? LevelStretch(TileGrid g)
    {
        const int length = 22, floor = 27, half = 30;
        for (int x = half; x + length + half < g.W; x++)
        {
            bool level = Enumerable.Range(x, length).All(i => g.Solid(i, floor) && Enumerable.Range(1, 4).All(up => !g.Solid(i, floor - up)));
            if (level) return (x + 1) * TileGrid.Tile;
        }
        return null;
    }

    static int Steps(List<float> v) => v.Zip(v.Skip(1)).Count(p => p.First != p.Second);

    static int Turns(List<float> v)
    {
        float[] steps = v.Zip(v.Skip(1)).Select(p => p.Second - p.First).Where(d => d != 0).ToArray();
        return steps.Zip(steps.Skip(1)).Count(p => p.First > 0 != p.Second > 0);
    }

    bool Blob(Func<Ghost, bool> when) => _client.Game.Room!.Ghosts.Values.Any(g => g.Kind == EntKind.Creature && (Species)g.Sub == Species.Unoxcyte && when(g));

    async Task Scenes()
    {
        _server = new ServerNode();
        AddChild(_server);
        _server.Start(Port, new ServerConfig { Seed = 12, Cheats = true }, out _);
        _client = new ClientNode("127.0.0.1", Port, "SHOT");
        AddChild(_client);
        await Frames(60);
        Aim(330, 130);
        await Frames(30);
        await Save("start");
        if (OS.GetCmdlineUserArgs().Contains("--players"))
        {
            await PlayerList();
            return;
        }
        if (OS.GetCmdlineUserArgs().Contains("--bag"))
        {
            await Bag();
            return;
        }
        if (OS.GetCmdlineUserArgs().Contains("--cliff"))
        {
            await Cliffs();
            return;
        }
        if (OS.GetCmdlineUserArgs().Contains("--portal"))
        {
            await Portals();
            return;
        }
        if (OS.GetCmdlineUserArgs().Contains("--motion"))
        {
            await Motion();
            return;
        }
        if (OS.GetCmdlineUserArgs().Contains("--debug"))
        {
            await SpawnList();
            return;
        }
        if (OS.GetCmdlineUserArgs().Contains("--crawl"))
        {
            await Crawl();
            return;
        }
        if (OS.GetCmdlineUserArgs().Contains("--scan"))
        {
            await Scanning();
            return;
        }
        if (OS.GetCmdlineUserArgs().Contains("--doors"))
        {
            await Doors();
            return;
        }
        await Hunt();
        if (OS.GetCmdlineUserArgs().Contains("--hunt")) return;
        await Feeding();
        await Abilities();
        if (OS.GetCmdlineUserArgs().Contains("--feeding")) return;
        await CoreDoor("off");
        if (await GoTo(n => n.Kind == RoomKind.Generator))
        {
            Warp(Game.Find(Me, EntKind.Generator)!.Value.Pos + new V2(24, 0));
            await Frames(20);
            await Save("generator_off");
            Game.PowerOn(Me);
            await Frames(20);
            await Save("generator_on");
            await CoreDoor("on");
        }
        await Portals();
        Arm(WeaponType.Saber, WeaponType.Bombs, WeaponType.Sniper);
        for (int i = 0; i < 4; i++) Give(PickupKind.Ingredient, i, 3 + i * 3);
        foreach (Module m in new[] { Module.Plating, Module.Servo, Module.Loader }) Give(PickupKind.Module, (int)m);
        Key("inventory", true);
        Aim(100, 110);
        await Frames(20);
        await Save("inventory_small");
        Key("inventory", true);
        Arm(WeaponType.Smg, WeaponType.Swapper, WeaponType.MineLauncher, WeaponType.FrostPistol, WeaponType.Saber, WeaponType.SwapCannon);
        await Frames(10);
        _client.Game.SelectLayout(1);
        await Frames(20);
        await Save("layouts_hud");
        Key("inventory", true);
        Aim(440, 250);
        await Frames(15);
        await Save("layouts");
        Key("inventory", true);
        await Arsenal();
        Key("console", true);
        await Frames(10);
        await Save("console");
        Key("console", true);
        await SpawnList();
        if (await GoTo(n => n.Kind == RoomKind.Security)) await Save("security");
        if (await GoTo(n => n.Kind == RoomKind.Vault))
        {
            WarpTo(Game.Exits(Me, S.Room)[0], 40, -4);
            await Frames(20);
            await Save("locked");
        }

        foreach (Theme t in OS.GetCmdlineUserArgs().Contains("--vein") ? new[] { Theme.UnoxVein } : Enum.GetValues<Theme>())
        {
            if (!await GoTo(n => n.Kind == RoomKind.Normal && n.Theme == t)) continue;
            Arm(WeaponType.MachineGun);
            await Frames(40);
            await Save($"room_{t}");
            TileGrid tiles = _client.Game.Room!.Grid;
            int rung = Array.FindIndex(tiles.Cells, c => c.Mat == Mat.Ladder);
            for (int i = 0; i < 9 && tiles.At(rung % tiles.W, rung / tiles.W + 1).Mat == Mat.Ladder; i++) rung += tiles.W;
            if (rung >= 0)
            {
                Warp(new V2((rung % tiles.W + 1) * 8, rung / tiles.W * 8));
                Key("up", true);
                await Frames(14);
                Key("up", false);
                await Frames(20);
                await Save($"climb_{t}");
            }
            if (t != Theme.UnoxVein) continue;
            await Frames(24);
            await Save("living_later");
            Arm(WeaponType.MachineGun);
            Aim(420, 170);
            Key("fire_right", true);
            Key("fire_left", true);
            await Frames(110);
            await Save("living_cut");
            Key("fire_right", false);
            Key("fire_left", false);
        }
        if (OS.GetCmdlineUserArgs().Contains("--vein")) return;
        Key("map", true);
        Key("map", false);
        await Frames(10);
        await Save("map");
        Key("map", true);
        Key("map", false);

        if (await GoTo(n => n.Kind == RoomKind.Vault))
        {
            foreach (WeaponType gun in new[] { WeaponType.Shotgun, WeaponType.Laser, WeaponType.Lightning, WeaponType.Missiles })
            {
                Arm(gun switch { WeaponType.Shotgun => 0.9f, WeaponType.Laser => 0.55f, WeaponType.Lightning => 0.3f, _ => 0.08f }, gun);
                Aim(420, 150);
                await Frames(10);
                Key("fire_left", true);
                await Frames(6);
                await Save($"gun_{gun}");
                Key("fire_left", false);
            }
            Arm(WeaponType.Saber, WeaponType.Nunchuks);
            Key("fire_left", true);
            Key("fire_right", true);
            await Frames(25);
            await Save("vault_dual");
            Key("fire_left", false);
            Key("fire_right", false);
            Arm(WeaponType.Napalm);
            Aim(400, 120);
            Key("fire_left", true);
            await Frames(75);
            await Save("napalm");
            Key("fire_left", false);
        }
        if (await GoTo(n => n.Kind == RoomKind.Core))
        {
            Arm(WeaponType.Halberd);
            Warp(new V2(110, 180));
            for (int i = 0; i < 6; i++)
            {
                await Frames(95);
                await Save($"boss_{i}");
            }
        }
        Arm(WeaponType.Saber, WeaponType.Bombs);
        Give(PickupKind.Weapon, (int)WeaponType.Sniper, condition: 0.12f);
        for (int i = 0; i < 5; i++) Give(PickupKind.Ingredient, i, 3 + i * 3);
        for (int i = 0; i < (int)Module.Count; i++) Give(PickupKind.Module, i);
        for (int i = 1; i <= (int)Ability.WhiteKey; i++) Give(PickupKind.Ability, i, i < (int)Ability.ThermalShell ? i % 3 + 1 : 1);
        Give(PickupKind.Medkit, 0, 2);
        Give(PickupKind.Weapon, (int)WeaponType.Shotgun, 1, 3, 0.45f);
        Key("inventory", true);
        Aim(200, 60);
        await Frames(20);
        await Save("inventory");
        Key("inventory", true);
        await Frames(5);
    }
}

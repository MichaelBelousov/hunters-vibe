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
        for (int i = 1; i < 4; i++) pics.Add(SpriteBank.Pickup(PickupKind.Ability, i));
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

    /// Next to an exit of the room the player is in.
    void WarpTo(LocalServer.ExitInfo e, float dx, float dy) =>
        Warp(new V2(e.X * 8 + (e.Side == Side.Left ? dx : e.Side == Side.Right ? -dx : 0), e.Y * 8 + dy));

    async Task CoreDoor(string name)
    {
        int core = Game.Rooms(Me).ToList().FindIndex(r => r.Kind == RoomKind.Core);
        if (!await Enter(Game.Exits(Me, core)[0].Neighbor)) return;
        Give(PickupKind.Ability, (int)Ability.ThermalShell);
        WarpTo(Game.Exits(Me, S.Room).First(e => e.Neighbor == core), 24, -2);
        await Frames(30);
        await Save("core_door_" + name);
    }

    /// Lives of dummies start here, well away from those of players.
    const uint FirstDummy = 1000;

    async Task Arsenal()
    {
        await GoTo(n => n.Kind == RoomKind.Portal);
        Arm(WeaponType.Sidearm);
        Warp(new V2(1300, 480));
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
        await Save("portal");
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
        foreach (PortalState state in new[] { PortalState.Searching, PortalState.Open })
        {
            await GoTo(n => n.Kind == RoomKind.Portal);
            Game.SetSub(Me, EntKind.Portal, (int)state);
            await Frames(30);
            await Save($"portal_{state}");
        }
        await GoTo(n => n.Kind == RoomKind.Portal);
        foreach (var (name, x) in new[] { ("gallery", 300), ("floor", 1300) })
        {
            Warp(new V2(x, name == "gallery" ? 200 : 480));
            await Frames(50);
            await Save("portal_" + name);
        }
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
        _client.ToggleDebug();
        _client.Game.Gained.Add((PickupKind.Ingredient, 0, 3));
        _client.Game.Gained.Add((PickupKind.Medkit, 0, 1));
        Aim(200, 203);
        await Frames(10);
        await Save("debug_tile");
        Aim(400, 150);
        await Frames(10);
        await Save("debug_hud");
        _client.ToggleDebug();
        if (OS.GetCmdlineUserArgs().Contains("--portal")) return;
        if (await GoTo(n => n.Kind == RoomKind.Security)) await Save("security");
        if (await GoTo(n => n.Kind == RoomKind.Vault))
        {
            WarpTo(Game.Exits(Me, S.Room)[0], 40, -4);
            await Frames(20);
            await Save("locked");
        }

        foreach (Theme t in OS.GetCmdlineUserArgs().Contains("--living") ? new[] { Theme.Living } : Enum.GetValues<Theme>())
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
            if (t != Theme.Living) continue;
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
        if (OS.GetCmdlineUserArgs().Contains("--living")) return;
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
        for (int i = 1; i <= 6; i++) Give(PickupKind.Ability, i);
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

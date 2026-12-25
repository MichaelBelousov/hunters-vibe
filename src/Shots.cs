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

    Session S => _server.Game!.Sessions.First();
    GameServer Game => _server.Game!;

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

    void Warp(RoomSim room, V2 at)
    {
        PlayerEnt p = S.Ent;
        p.M.Pos = p.Pos = at;
        p.M.Vel = V2.Zero;
        p.Hp = p.MaxHp = 100;
    }

    /// Walks the server's player into a room of the wanted sort by exploring its world breadth first.
    async Task<bool> GoTo(Func<RoomNode, bool> want)
    {
        WorldMap map = S.World.Map;
        for (int i = 0; i < map.Rooms.Count && i < 400; i++)
        {
            RoomNode n = map.Rooms[i];
            if (!want(n)) continue;
            Game.Place(S, S.World, n.Id, null);
            await Frames(40);
            S.Ent.Invuln = 1000;
            return S.Room?.Node == n;
        }
        return false;
    }

    void Arm(params WeaponType[] w)
    {
        S.Ent.Bag.Items.Clear();
        foreach (WeaponType t in w) S.Ent.Give(PickupKind.Weapon, (int)t);
        S.InvDirty = true;
    }

    void Key(string action, bool down)
    {
        InputEvent e = (InputEvent)InputMap.ActionGetEvents(action)[0].Duplicate();
        if (e is InputEventKey k) k.Pressed = down;
        if (e is InputEventMouseButton m) (m.Pressed, m.Position) = (down, _client.Input_.Mouse);
        GetViewport().PushInput(e, true);
    }

    void Aim(float x, float y) => GetViewport().PushInput(new InputEventMouseMotion { Position = new Vector2(x, y) }, true);

    async Task CoreDoor(string name)
    {
        WorldMap map = S.World.Map;
        RoomNode core = map.Rooms.First(r => r.Kind == RoomKind.Core);
        if (!await GoTo(n => n.Id == core.Exits[0].Neighbor)) return;
        S.Ent.Give(PickupKind.Ability, (int)Ability.ThermalShell);
        S.InvDirty = true;
        Exit e = S.Room!.Node.Exits.First(e => e.Neighbor == core.Id);
        var (x, y) = RoomBuilder.DoorTile(S.Room.Node, e);
        Warp(S.Room, new V2(x * 8 + (e.Side == Side.Left ? 24 : -24), (y + 1) * 8 - 10));
        await Frames(30);
        await Save("core_door_" + name);
    }

    PlayerEnt Dummy(WeaponType w, V2 at, int color)
    {
        var p = new PlayerEnt { Kind = EntKind.Player, Sub = (byte)color, Half = PlayerMove.Half, Hp = 100, MaxHp = 100 };
        p.Give(PickupKind.Weapon, (int)w);
        p.M.Pos = p.Pos = at;
        S.Room!.Enter(p);
        return p;
    }

    async Task Arsenal()
    {
        await GoTo(n => n.Kind == RoomKind.Portal);
        Arm(WeaponType.Sidearm);
        Warp(S.Room!, new V2(1300, 480));
        await Frames(50);
        V2 at = S.Ent.Pos;
        for (int page = 0; page * 10 + 1 < (int)WeaponType.Count; page++)
        {
            var crowd = Enumerable.Range(0, 10).Where(i => page * 10 + i + 1 < (int)WeaponType.Count)
                .Select(i => Dummy((WeaponType)(page * 10 + i + 1), at + new V2((i - 4.5f) * 46, 0), 2 + i % 5)).ToList();
            await Frames(10);
            await Save($"arsenal_{page}");
            foreach (PlayerEnt p in crowd) S.Room!.Leave(p);
        }
        foreach (WeaponType w in new[] { WeaponType.FreezeRay, WeaponType.FlameThrower, WeaponType.Ricochet, WeaponType.WallGun, WeaponType.Mines, WeaponType.Grenades, WeaponType.Swapper })
        {
            Warp(S.Room!, at);
            PlayerEnt foe = Dummy(WeaponType.Shotgun, at + new V2(110, 0), 3);
            Arm(w);
            Aim(400, w is WeaponType.Grenades or WeaponType.Mines ? 120 : 150);
            await Frames(5);
            Key("fire_left", true);
            await Frames(w == WeaponType.FreezeRay ? 62 : w is WeaponType.WallGun or WeaponType.Swapper ? 24 : 45);
            await Save($"new_{w}");
            Key("fire_left", false);
            S.Room!.Leave(foe);
            await Frames(40);
        }
    }

    async Task Scenes()
    {
        _server = new ServerNode();
        AddChild(_server);
        _server.Start(Port, new ServerConfig { Seed = 12, Cheats = true });
        _client = new ClientNode("127.0.0.1", Port, "SHOT");
        AddChild(_client);
        await Frames(60);
        Aim(330, 130);
        await Frames(30);
        await Save("portal");
        await CoreDoor("off");
        if (await GoTo(n => n.Kind == RoomKind.Generator))
        {
            Warp(S.Room!, S.Room!.Ents.First(e => e.Kind == EntKind.Generator).Pos + new V2(24, 0));
            await Frames(20);
            await Save("generator_off");
            _server.Game!.PowerOn(S.World);
            await Frames(20);
            await Save("generator_on");
            await CoreDoor("on");
        }
        foreach (PortalState state in new[] { PortalState.Searching, PortalState.Open })
        {
            await GoTo(n => n.Kind == RoomKind.Portal);
            S.Room!.Portal!.Sub = (byte)state;
            await Frames(30);
            await Save($"portal_{state}");
        }
        await GoTo(n => n.Kind == RoomKind.Portal);
        foreach (var (name, x) in new[] { ("gallery", 300), ("floor", 1300) })
        {
            Warp(S.Room!, new V2(x, name == "gallery" ? 200 : 480));
            await Frames(50);
            await Save("portal_" + name);
        }
        Arm(WeaponType.Saber, WeaponType.Bombs, WeaponType.Sniper);
        for (int i = 0; i < 4; i++) S.Ent.Give(PickupKind.Ingredient, i, 3 + i * 3);
        foreach (Module m in new[] { Module.Plating, Module.Servo, Module.Loader }) S.Ent.Give(PickupKind.Module, (int)m);
        S.InvDirty = true;
        Key("inventory", true);
        Aim(100, 110);
        await Frames(20);
        await Save("inventory_small");
        Key("inventory", true);
        Arm(WeaponType.Smg, WeaponType.Swapper, WeaponType.MineLauncher, WeaponType.FrostPistol, WeaponType.Saber, WeaponType.SwapCannon);
        S.Ent.Bag.SetLayout(1, S.Ent.Bag.Items[2], S.Ent.Bag.Items[2]);
        S.Ent.Bag.SetLayout(2, S.Ent.Bag.Items[3], S.Ent.Bag.Items[4]);
        await Frames(10);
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
        Aim(400, 150);
        await Frames(10);
        await Save("debug_hud");
        _client.ToggleDebug();
        if (OS.GetCmdlineUserArgs().Contains("--portal")) return;
        if (await GoTo(n => n.Kind == RoomKind.Security)) await Save("security");
        if (await GoTo(n => n.Kind == RoomKind.Vault))
        {
            Exit e = S.Room!.Node.Exits[0];
            var (dx, dy) = RoomBuilder.DoorTile(S.Room.Node, e);
            Warp(S.Room, new V2(dx * 8 + (e.Side == Side.Left ? 40 : e.Side == Side.Right ? -40 : 0), dy * 8 - 4));
            await Frames(20);
            await Save("locked");
        }

        foreach (Theme t in OS.GetCmdlineUserArgs().Contains("--living") ? new[] { Theme.Living } : Enum.GetValues<Theme>())
        {
            if (!await GoTo(n => n.Kind == RoomKind.Normal && n.Theme == t)) continue;
            Arm(WeaponType.MachineGun);
            await Frames(40);
            await Save($"room_{t}");
            TileGrid tiles = S.Room!.Grid;
            int rung = Array.FindIndex(tiles.Cells, c => c.Mat == Mat.Ladder);
            for (int i = 0; i < 9 && tiles.At(rung % tiles.W, rung / tiles.W + 1).Mat == Mat.Ladder; i++) rung += tiles.W;
            if (rung >= 0)
            {
                Warp(S.Room, new V2((rung % tiles.W + 1) * 8, rung / tiles.W * 8));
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
                Arm(gun);
                S.Ent.Left_!.Condition = gun switch { WeaponType.Shotgun => 0.9f, WeaponType.Laser => 0.55f, WeaponType.Lightning => 0.3f, _ => 0.08f };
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
            Warp(S.Room!, new V2(110, 180));
            for (int i = 0; i < 6; i++)
            {
                await Frames(95);
                await Save($"boss_{i}");
            }
        }
        Arm(WeaponType.Saber, WeaponType.Bombs, WeaponType.Sniper);
        for (int i = 0; i < 5; i++) S.Ent.Give(PickupKind.Ingredient, i, 3 + i * 3);
        for (int i = 0; i < (int)Module.Count; i++) S.Ent.Give(PickupKind.Module, i);
        for (int i = 1; i <= 6; i++) S.Ent.Give(PickupKind.Ability, i);
        S.Ent.Give(PickupKind.Medkit, 0, 2);
        S.Ent.Give(PickupKind.Weapon, (int)WeaponType.Shotgun, 1, 3, 0.45f);
        S.Ent.Weapons.First(w => w.Type == WeaponType.Sniper).Condition = 0.12f;
        S.InvDirty = true;
        Key("inventory", true);
        Aim(200, 60);
        await Frames(20);
        await Save("inventory");
        Key("inventory", true);
        await Frames(5);
    }
}

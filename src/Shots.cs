using Bounty.Core;
using Bounty.Core.Net;
using Bounty.Core.Sim;
using Bounty.Core.World;
using Godot;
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
        for (int a = 2; a < 5; a++) pics.Add(SpriteBank.Player(1, a, 0));
        for (int s = 0; s < (int)Species.Count; s++)
            foreach (int st in new[] { 0, (int)AiState.Attack }) pics.Add(SpriteBank.Creature((Species)s, st, 0.13f));
        for (int w = 1; w < (int)WeaponType.Count; w++) pics.Add(SpriteBank.Weapon((WeaponType)w, 0, 0, false));
        for (int i = 0; i < (int)Flora.Count; i++) pics.Add(SpriteBank.Flora((Flora)i, i));
        foreach (EntKind k in new[] { EntKind.Crate, EntKind.Lamp, EntKind.Terminal, EntKind.Portal, EntKind.Bank }) pics.Add(SpriteBank.Prop(k, 0));
        for (int i = 0; i < 5; i++) pics.Add(SpriteBank.Pickup(PickupKind.Ingredient, i));
        pics.Add(SpriteBank.Pickup(PickupKind.Module, 1));
        pics.Add(SpriteBank.Pickup(PickupKind.Medkit, 0));
        for (int i = 1; i < 4; i++) pics.Add(SpriteBank.Pickup(PickupKind.Ability, i));
        for (int i = 0; i < 10; i++) pics.Add(SpriteBank.Shot((ShotKind)i));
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
            map.Realize(n.Id);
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
        PlayerEnt p = S.Ent;
        p.Weapons.Clear();
        foreach (WeaponType t in w) p.Weapons.Add(new Weapon(t));
        p.L = 0;
        p.R = p.Weapons[0].Info.Hands == 2 ? 0 : p.Weapons.Count > 1 ? 1 : -1;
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

    async Task Scenes()
    {
        _server = new ServerNode();
        AddChild(_server);
        _server.Start(Port, new ServerConfig { Seed = 12 });
        _client = new ClientNode("127.0.0.1", Port, "SHOT");
        AddChild(_client);
        await Frames(60);
        Aim(330, 130);
        await Frames(30);
        await Save("portal");

        foreach (Theme t in Enum.GetValues<Theme>())
        {
            if (!await GoTo(n => n.Kind == RoomKind.Normal && n.Theme == t)) continue;
            Arm(WeaponType.MachineGun, WeaponType.Shotgun);
            await Frames(40);
            await Save($"room_{t}");
        }
        Key("map", true);
        Key("map", false);
        await Frames(10);
        await Save("map");
        Key("map", true);
        Key("map", false);

        if (await GoTo(n => n.Kind == RoomKind.Vault))
        {
            Arm(WeaponType.Laser, WeaponType.Lightning);
            Aim(420, 150);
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
        for (int r = 0; r < WorldMap.RingCount; r++)
            foreach (RoomNode n in S.World.Map.Rooms.ToArray()) S.World.Map.Realize(n.Id);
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
        for (int i = 0; i < 5; i++) S.Ent.Ingredients[i] = 3;
        Key("inventory", true);
        await Frames(20);
        await Save("inventory");
    }
}

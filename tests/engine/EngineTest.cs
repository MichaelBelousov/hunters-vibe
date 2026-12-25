using Bounty.Core.Net;
using Bounty.Core.Sim;
using Bounty.Core.World;
using GdUnit4;
using Godot;
using static GdUnit4.Assertions;
using Side = Bounty.Core.World.Side;
using V2 = System.Numerics.Vector2;

namespace Bounty.Tests;

/// Real server and clients over ENet on localhost, driven by gdUnit4's scene runner. Each client sits in its own
/// viewport and is played with key and mouse events pushed into that viewport.
[TestSuite, RequireGodotRuntime]
public class EngineTest
{
    static int _port = 28100 + System.Environment.ProcessId % 500;

    sealed class Rig : IDisposable
    {
        public readonly ISceneRunner Runner;
        public readonly ServerNode Server = new();
        public readonly List<ClientNode> Clients = new();
        readonly List<SubViewport> _views = new();

        public Rig(int clients)
        {
            int port = _port++;
            var root = new Node();
            Runner = ISceneRunner.Load(root, autoFree: true);
            root.AddChild(Server);
            AssertThat(Server.Start(port, new ServerConfig { Seed = 21, RespawnSeconds = 0.5f, Cheats = true })).IsEqual(Error.Ok);
            for (int i = 0; i < clients; i++)
            {
                var v = new SubViewport { Size = new Vector2I(480, 270), HandleInputLocally = true };
                var c = new ClientNode("127.0.0.1", port, "BOT" + i);
                root.AddChild(v);
                v.AddChild(c);
                _views.Add(v);
                Clients.Add(c);
            }
        }

        public Session S(int i) => Server.Game!.Sessions.First(s => s.Id == Clients[i].Game.Session);

        public async Task Until(Func<bool> done, string what, int ticks = 600)
        {
            for (int i = 0; i < ticks; i++)
            {
                if (done()) return;
                await Runner.Scene().ToSignal(Runner.Scene().GetTree(), SceneTree.SignalName.PhysicsFrame);
            }
            AssertBool(false).OverrideFailureMessage("timed out waiting for: " + what).IsTrue();
        }

        public async Task Ticks(int n)
        {
            for (int i = 0; i < n; i++) await Runner.Scene().ToSignal(Runner.Scene().GetTree(), SceneTree.SignalName.PhysicsFrame);
        }

        public Task Joined() => Until(() => Clients.All(c => c.Game?.Alive == true), "clients to join");

        public void Press(int i, Key k, bool down = true) => _views[i].PushInput(new InputEventKey { PhysicalKeycode = k, Keycode = k, Pressed = down }, true);

        public void Type(int i, char ch)
        {
            foreach (bool down in new[] { true, false }) _views[i].PushInput(new InputEventKey { Unicode = ch, Pressed = down }, true);
        }

        public async Task Tap(int i, Key k)
        {
            Press(i, k);
            await Ticks(4);
            Press(i, k, false);
            await Ticks(2);
        }

        public void Aim(int i, Vector2 at) => _views[i].PushInput(new InputEventMouseMotion { Position = at, GlobalPosition = at }, true);

        public void Click(int i, MouseButton b, bool down)
        {
            Vector2 at = Clients[i].Input_.Mouse;
            _views[i].PushInput(new InputEventMouseButton { ButtonIndex = b, Pressed = down, Position = at, GlobalPosition = at }, true);
        }

        public void AimAt(int i, V2 world)
        {
            ClientNode c = Clients[i];
            Aim(i, new Vector2(world.X, world.Y) - c.View.CameraOrigin);
        }

        public void Dispose() => Runner.Dispose();
    }

    [TestCase]
    public async Task EnteringNewRoomsDoesNotStall()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        Session s = rig.S(0);
        GameClient c = rig.Clients[0].Game;
        WorldMap map = s.World.Map;
        var waits = new List<int>();
        for (int i = 1; i <= 20; i++)
        {
            rig.Server.Game!.Place(s, s.World, map.Rooms[i].Id, null);
            s.Ent.Hp = 1e6f;
            int t = 0;
            for (; t < 120 && !(c.Room!.Serial == s.Serial && c.Alive); t++) await rig.Ticks(1);
            waits.Add(t);
            await rig.Ticks(6);
        }
        AssertInt(waits.Max()).OverrideFailureMessage("ticks to enter each room: " + string.Join(" ", waits)).IsLess(16);
    }

    [TestCase]
    public async Task ClientsJoinAndGetTheirOwnWorlds()
    {
        using var rig = new Rig(2);
        await rig.Joined();
        AssertInt(rig.Server.Game!.Worlds.Count).IsEqual(2);
        AssertInt(rig.Clients[0].Game.Room!.World).IsNotEqual(rig.Clients[1].Game.Room!.World);
        AssertInt(rig.Clients[0].Game.Roster.Count).IsEqual(2);
    }

    [TestCase]
    public async Task KeysMoveOnlyTheClientThatPressedThem()
    {
        using var rig = new Rig(2);
        await rig.Joined();
        await rig.Ticks(20);
        float a = rig.S(0).Ent.Pos.X, b = rig.S(1).Ent.Pos.X;
        rig.Press(0, Key.A);
        await rig.Ticks(30);
        rig.Press(0, Key.A, false);
        await rig.Ticks(20);
        AssertFloat(a - rig.S(0).Ent.Pos.X).IsGreater(30);
        AssertFloat(MathF.Abs(b - rig.S(1).Ent.Pos.X)).IsLess(1);
        AssertFloat(V2.Distance(rig.Clients[0].Game.Move.Pos, rig.S(0).Ent.Pos)).IsLess(1);

        float floor = rig.S(1).Ent.Pos.Y, top = floor;
        rig.Press(1, Key.Space);
        for (int i = 0; i < 25; i++)
        {
            await rig.Ticks(1);
            top = MathF.Min(top, rig.S(1).Ent.Pos.Y);
        }
        rig.Press(1, Key.Space, false);
        AssertFloat(floor - top).IsGreater(30);
    }

    /// The whole loop by hand: start both generators, walk to the portal, step through, hunt the other player, take the loot.
    [TestCase]
    public async Task APlayerInvadesThroughThePortalAndWinsAFight()
    {
        using var rig = new Rig(2);
        await rig.Joined();
        for (int i = 0; i < 2; i++)
        {
            Session s = rig.S(i);
            WorldMap map = s.World.Map;
            rig.Server.Game!.Place(s, s.World, map.Rooms.First(r => r.Kind == RoomKind.Generator).Id, null);
            s.Ent.M.Pos = s.Room!.Ents.First(e => e.Kind == EntKind.Generator).Pos;
            await rig.Ticks(10);
            await rig.Tap(i, Key.E);
            AssertBool(s.World.Powered).IsTrue();
            rig.Server.Game.Place(s, s.World, map.Start.Id, null);
        }
        await rig.Ticks(10);
        float portal = rig.S(0).Room!.Portal!.Pos.X;
        rig.Press(0, Key.D);
        await rig.Until(() => MathF.Abs(rig.S(0).Ent.Pos.X - portal) < 12, "walking to the portal");
        rig.Press(0, Key.D, false);
        await rig.Ticks(10);
        await rig.Tap(0, Key.E);
        await rig.Until(() => rig.S(0).Room == rig.S(1).Room && rig.S(0).Room != null, "arriving in the other world");
        AssertInt(rig.S(0).Room!.Portal!.Tally).IsEqual(1);

        rig.Press(1, Key.D);
        await rig.Ticks(45);
        rig.Press(1, Key.D, false);
        await rig.Until(() => rig.S(1).Ent.Invuln <= 0 && rig.Clients[0].Game.Alive, "spawn protection to end");
        int kills = rig.S(0).Ent.Kills;
        PlayerEnt target = rig.S(1).Ent;
        rig.Click(0, MouseButton.Left, true);
        for (int i = 0; i < 900 && rig.S(0).Ent.Kills == kills; i++)
        {
            rig.AimAt(0, target.Pos);
            await rig.Ticks(1);
        }
        rig.Click(0, MouseButton.Left, false);
        AssertInt(rig.S(0).Ent.Kills).IsEqual(kills + 1);
        await rig.Until(() => rig.Clients[0].Game.Room!.Ghosts.Values.Count(g => g.Kind == EntKind.Pickup) > 5, "loot to appear");
        await rig.Until(() => rig.S(1).Room != null, "the victim to respawn");
    }

    [TestCase]
    public async Task BothMouseButtonsFireTheirOwnHand()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        PlayerEnt p = rig.S(0).Ent;
        p.Give(PickupKind.Weapon, (int)WeaponType.Bombs);
        rig.Aim(0, new Vector2(400, 100));
        rig.Click(0, MouseButton.Right, true);
        await rig.Ticks(6);
        rig.Click(0, MouseButton.Right, false);
        await rig.Ticks(6);
        AssertInt(p.Weapons[1].Mag).IsEqual(3);
        AssertInt(p.Weapons[0].Mag).IsEqual(12);
        rig.Click(0, MouseButton.Left, true);
        await rig.Ticks(6);
        rig.Click(0, MouseButton.Left, false);
        AssertInt(p.Weapons[0].Mag).IsLess(12);
    }

    [TestCase]
    public async Task TheConsoleOpensADebugListThatSpawnsItems()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        ClientNode c = rig.Clients[0];
        async Task Type(string text)
        {
            foreach (char ch in text) rig.Type(0, ch);
            await rig.Ticks(2);
            await rig.Tap(0, Key.Enter);
        }

        await rig.Tap(0, Key.Quoteleft);
        AssertBool(c.ConsoleOpen).IsTrue();
        float x = rig.S(0).Ent.Pos.X;
        rig.Press(0, Key.D);
        await rig.Ticks(20);
        rig.Press(0, Key.D, false);
        await rig.Tap(0, Key.I);
        AssertFloat(MathF.Abs(rig.S(0).Ent.Pos.X - x)).IsLess(1);
        AssertString(c.PanelName).IsEmpty();
        await rig.Tap(0, Key.Quoteleft);
        AssertBool(c.ConsoleOpen).IsFalse();

        await rig.Tap(0, Key.Quoteleft);
        await Type("/debug");
        AssertBool(c.ConsoleOpen).IsFalse();
        AssertObject(c.Debug).IsNotNull();
        await rig.Ticks(3);

        rig.Aim(0, c.Debug!.Reveal(0));
        rig.Click(0, MouseButton.WheelDown, true);
        rig.Click(0, MouseButton.WheelDown, false);
        AssertInt(c.Debug.Top).IsEqual(3);
        foreach (var item in new[] { (PickupKind.Weapon, (int)WeaponType.DiscCannon), (PickupKind.Ability, (int)Ability.PhaseDash), (PickupKind.Medkit, 0) })
        {
            rig.Aim(0, c.Debug.Reveal(Array.IndexOf(ItemInfo.All, item)));
            rig.Click(0, MouseButton.Left, true);
            await rig.Ticks(3);
            rig.Click(0, MouseButton.Left, false);
            await rig.Until(() => c.Game.Bag.Carries(item.Item1, item.Item2), item.ToString());
        }
        AssertInt(rig.S(0).Ent.Weapons[0].Mag).IsEqual(12);

        await rig.Tap(0, Key.Quoteleft);
        await Type("/debug");
        AssertObject(c.Debug).IsNull();
    }

    [TestCase]
    public async Task TheWheelSwitchesLayouts()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        PlayerEnt p = rig.S(0).Ent;
        GameClient c = rig.Clients[0].Game;
        p.Give(PickupKind.Weapon, (int)WeaponType.Shotgun);
        rig.S(0).InvDirty = true;
        await rig.Until(() => c.Bag.Items.Count == 2, "the shotgun");
        void Notch(MouseButton b)
        {
            rig.Click(0, b, true);
            rig.Click(0, b, false);
        }

        await rig.Tap(0, Key.I);
        Notch(MouseButton.WheelDown);
        await rig.Until(() => c.Bag.Layout == 1 && c.LeftWeapon == WeaponType.None, "an empty second layout");
        c.UseItem(c.Bag.Items.Find(i => i.Sub == (int)WeaponType.Shotgun)!.Id);
        await rig.Until(() => c.LeftWeapon == WeaponType.Shotgun, "the shotgun in hand");
        await rig.Tap(0, Key.I);
        await rig.Ticks(4);
        Notch(MouseButton.WheelDown);
        await rig.Until(() => c.LeftWeapon == WeaponType.Sidearm && p.Bag.Layout == 0, "the first layout");
        Notch(MouseButton.WheelUp);
        await rig.Until(() => c.LeftWeapon == WeaponType.Shotgun && c.RightWeapon == WeaponType.Shotgun, "the second layout");
    }

    [TestCase]
    public async Task WalkingOutOfARoomExploresTheNextOne()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        RoomNode start = rig.S(0).Room!.Node;
        Exit? side = start.Exits.Find(e => e.Gate == Ability.None && e.Side is Side.Left or Side.Right && e.Gate == Ability.None);
        if (side != null) rig.Press(0, side.Side == Side.Left ? Key.A : Key.D);
        else
        {
            rig.S(0).Ent.M.Pos.X = 32 * 8;
            rig.Press(0, Key.S);
        }
        for (int i = 0; i < 60 && rig.S(0).Room?.Node == start; i++)
        {
            await rig.Tap(0, Key.Space);
            await rig.Ticks(8);
        }
        await rig.Until(() => rig.Clients[0].Game.Room!.Id != start.Id, "the client to change rooms");
        AssertInt(rig.Clients[0].Game.Maps.Values.First().Values.Count).IsEqual(2);
    }

    [TestCase]
    public async Task MenusOpenAndBlockShooting()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        await rig.Tap(0, Key.I);
        AssertString(rig.Clients[0].PanelName).IsEqual("inventory");
        rig.Click(0, MouseButton.Left, true);
        await rig.Ticks(10);
        rig.Click(0, MouseButton.Left, false);
        AssertInt(rig.S(0).Ent.Weapons[0].Mag).IsEqual(12);
        await rig.Tap(0, Key.Escape);
        AssertString(rig.Clients[0].PanelName).IsEmpty();
        await rig.Tap(0, Key.M);
        AssertBool(rig.Clients[0].Hud.BigMap).IsTrue();
    }

    [TestCase]
    public async Task ItemsCanBeDraggedAndRotated()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        Session s = rig.S(0);
        s.Ent.Give(PickupKind.Module, (int)Module.Plating);
        s.InvDirty = true;
        await rig.Until(() => rig.Clients[0].Game.Bag.Items.Count == 2, "the plate to arrive");
        Item plate = s.Ent.Bag.Items[1];
        await rig.Tap(0, Key.I);
        const int cell = Bounty.Core.Art.Models.GearCell;
        Vector2 Center(Zone z, float x, float y) => InventoryPanel.Origin(z) + new Vector2(x, y) * cell;
        rig.Aim(0, Center(Zone.Body, plate.X + 1, plate.Y + 1.5f));
        await rig.Ticks(2);
        rig.Click(0, MouseButton.Left, true);
        await rig.Ticks(2);
        await rig.Tap(0, Key.R);
        rig.Aim(0, Center(Zone.Pack, 4.5f, 3));
        await rig.Ticks(2);
        rig.Click(0, MouseButton.Left, false);
        await rig.Until(() => plate.Zone == Zone.Pack, "the plate to reach the pack");
        AssertThat((plate.X, plate.Y, plate.Rot)).IsEqual((3, 2, 1));
        rig.Click(0, MouseButton.Right, true);
        await rig.Until(() => plate.Zone == Zone.Body, "right click to wear it");
    }

    [TestCase]
    public async Task ServerNoticesAClientLeaving()
    {
        using var rig = new Rig(2);
        await rig.Joined();
        rig.Clients[1].QueueFree();
        await rig.Until(() => rig.Server.Game!.Sessions.Count == 1, "the server to drop the client");
        AssertInt(rig.Server.Game!.Worlds.Count).IsEqual(1);
    }
}

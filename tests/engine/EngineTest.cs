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
            AssertThat(Server.Start(port, new ServerConfig { Seed = 21, RespawnSeconds = 0.5f })).IsEqual(Error.Ok);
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

    /// The whole loop by hand: walk to the portal, use it, pick a destination, hunt the other player, take the loot.
    [TestCase]
    public async Task APlayerInvadesThroughThePortalAndWinsAFight()
    {
        using var rig = new Rig(2);
        await rig.Joined();
        float portal = rig.S(0).Room!.Portal!.Pos.X;
        rig.Press(0, Key.A);
        await rig.Until(() => MathF.Abs(rig.S(0).Ent.Pos.X - portal) < 12, "walking to the portal");
        rig.Press(0, Key.A, false);
        await rig.Ticks(10);
        await rig.Tap(0, Key.E);
        await rig.Until(() => rig.Clients[0].PanelName == "portal", "the portal menu");

        Button go = rig.Clients[0].FindChildren("*", "Button", true, false).Cast<Button>().First(b => b.Text.StartsWith("BOT1"));
        await rig.Ticks(3);
        rig.Aim(0, go.GetGlobalRect().GetCenter());
        await rig.Ticks(2);
        rig.Click(0, MouseButton.Left, true);
        await rig.Ticks(2);
        rig.Click(0, MouseButton.Left, false);
        await rig.Until(() => rig.S(0).Room == rig.S(1).Room && rig.S(0).Room != null, "arriving in the other world");
        AssertInt(rig.S(0).Room!.Portal!.Tally).IsEqual(1);
        AssertString(rig.Clients[0].PanelName).IsEmpty();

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
        p.Weapons.Add(new Weapon(WeaponType.Shotgun));
        p.R = 1;
        rig.Aim(0, new Vector2(400, 100));
        rig.Click(0, MouseButton.Right, true);
        await rig.Ticks(6);
        rig.Click(0, MouseButton.Right, false);
        await rig.Ticks(6);
        AssertInt(p.Weapons[1].Mag).IsEqual(4);
        AssertInt(p.Weapons[0].Mag).IsEqual(12);
        rig.Click(0, MouseButton.Left, true);
        await rig.Ticks(6);
        rig.Click(0, MouseButton.Left, false);
        AssertInt(p.Weapons[0].Mag).IsLess(12);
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
        AssertInt(rig.Clients[0].Game.Maps.Values.First().Values.Count(r => r.Seen)).IsEqual(2);
    }

    [TestCase]
    public async Task MenusOpenAndBlockShooting()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        await rig.Tap(0, Key.Tab);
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
    public async Task ServerNoticesAClientLeaving()
    {
        using var rig = new Rig(2);
        await rig.Joined();
        rig.Clients[1].QueueFree();
        await rig.Until(() => rig.Server.Game!.Sessions.Count == 1, "the server to drop the client");
        AssertInt(rig.Server.Game!.Worlds.Count).IsEqual(1);
    }
}

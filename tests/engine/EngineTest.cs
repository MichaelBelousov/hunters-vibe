using Bounty.Core.Net;
using Bounty.Core.Sim;
using Bounty.Core.World;
using GdUnit4;
using Godot;
using static GdUnit4.Assertions;
using Side = Bounty.Core.World.Side;
using V2 = System.Numerics.Vector2;

namespace Bounty.Tests;

/// Real server and clients over UDP on localhost, driven by gdUnit4's scene runner. Each client sits in its own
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
            AssertBool(Server.Start(port, new ServerConfig { Seed = 21, RespawnSeconds = 0.5f, GraceSeconds = 0, Cheats = true }, out _)).IsTrue();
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

        public LocalServer Game => Server.Game!;
        public uint Slot(int i) => Clients[i].Game.Slot;
        public LocalServer.PlayerInfo S(int i) => Game.Player(Slot(i));
        public int RoomOf(int i, RoomKind kind) => Game.Rooms(Slot(i)).ToList().FindIndex(r => r.Kind == kind);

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
        GameClient c = rig.Clients[0].Game;
        var waits = new List<int>();
        for (int i = 1; i <= 20; i++)
        {
            AssertBool(rig.Game.Place(c.Slot, i)).IsTrue();
            rig.Game.SetBody(c.Slot, 1e6f, 2);
            int t = 0;
            for (; t < 120 && !(c.Room!.Serial == rig.S(0).Serial && c.Alive); t++) await rig.Ticks(1);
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
        AssertInt(rig.S(0).Worlds).IsEqual(2);
        AssertInt(rig.Clients[0].Game.Room!.World).IsNotEqual(rig.Clients[1].Game.Room!.World);
        AssertInt(rig.Clients[0].Game.Roster.Count).IsEqual(2);
    }

    [TestCase]
    public async Task WalkingDoesNotShakeTheBodyOnTheScreen()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        WorldView view = rig.Clients[0].View;
        uint slot = rig.Clients[0].Game.Slot;
        rig.Game.ClearCreatures(slot);
        float? start = null;
        int[] bases = rig.Game.Rooms(slot).Select((r, i) => (r, i)).Where(p => p.r.Kind == RoomKind.Normal && p.r.Theme == Bounty.Core.World.Theme.Base).Select(p => p.i).ToArray();
        for (int i = 0; i < bases.Length && start == null; i++)
        {
            rig.Game.Place(slot, bases[i]);
            await rig.Until(() => rig.Clients[0].Game.Room!.Id == bases[i], "the room");
            start = Shots.LevelStretch(rig.Clients[0].Game.Room!.Grid);
        }
        rig.Game.ClearCreatures(slot);
        rig.Game.Warp(slot, new V2(start!.Value, 200));
        await rig.Ticks(60);
        rig.Press(0, Key.D);
        await rig.Ticks(60);
        float from = view.SelfPos.X, was = 0, way = 0;
        int frames = 0, turns = 0;
        for (; frames < 2000 && view.SelfPos.X < from + 120; frames++)
        {
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            float at = view.SelfPixel.X;
            if (frames > 0 && at != was)
            {
                if (way != 0 && MathF.Sign(at - was) != way) turns++;
                way = MathF.Sign(at - was);
            }
            was = at;
        }
        rig.Press(0, Key.D, false);
        AssertFloat(view.SelfPos.X).IsGreater(from + 100);
        AssertInt(turns).OverrideFailureMessage($"went back and forth {turns} times in {frames} frames").IsLess(4);
    }

    [TestCase]
    public async Task KeysMoveOnlyTheClientThatPressedThem()
    {
        using var rig = new Rig(2);
        await rig.Joined();
        await rig.Ticks(20);
        float a = rig.S(0).Pos.X, b = rig.S(1).Pos.X;
        rig.Press(0, Key.A);
        await rig.Ticks(30);
        rig.Press(0, Key.A, false);
        await rig.Ticks(20);
        AssertFloat(a - rig.S(0).Pos.X).IsGreater(30);
        AssertFloat(MathF.Abs(b - rig.S(1).Pos.X)).IsLess(1);
        AssertFloat(V2.Distance(rig.Clients[0].Game.Move.Pos, rig.S(0).Pos)).IsLess(1);

        float floor = rig.S(1).Pos.Y, top = floor;
        rig.Press(1, Key.Space);
        for (int i = 0; i < 25; i++)
        {
            await rig.Ticks(1);
            top = MathF.Min(top, rig.S(1).Pos.Y);
        }
        rig.Press(1, Key.Space, false);
        AssertFloat(floor - top).IsGreater(30);
    }

    /// The whole loop by hand: switch on a portal, step through, hunt the other player, take the loot.
    [TestCase]
    public async Task APlayerInvadesThroughThePortalAndWinsAFight()
    {
        using var rig = new Rig(2);
        await rig.Joined();
        rig.Game.Place(rig.Slot(0), rig.RoomOf(0, RoomKind.Portal));
        rig.Game.ClearCreatures(rig.Slot(0));
        rig.Game.Warp(rig.Slot(0), rig.Game.Find(rig.Slot(0), EntKind.Portal)!.Value.Pos);
        PortalState State() => (PortalState)(rig.Clients[0].Game.Room!.Ghosts.Values.FirstOrDefault(g => g.Kind == EntKind.Portal)?.Sub ?? 0);
        await rig.Ticks(20);
        AssertThat(State()).IsEqual(PortalState.Off);
        await rig.Tap(0, Key.E);
        await rig.Until(() => State() == PortalState.Searching, "the portal to search");
        await rig.Until(() => State() == PortalState.Open, "the portal to open");
        await rig.Tap(0, Key.E);
        await rig.Until(() => rig.S(0).World == rig.S(1).World, "arriving in the other world");
        await rig.Until(() => rig.Clients[1].Game.Hunters == 1, "the other player to be told");
        rig.Game.Place(rig.Slot(1), rig.S(0).Room);
        for (int i = 0; i < 2; i++) rig.Game.ClearCreatures(rig.Slot(i));
        await rig.Until(() => rig.Clients[0].Game.Room!.World == rig.S(1).World && rig.Clients[0].Game.Alive, "the client to follow");
        AssertInt(rig.Clients[0].Game.Room!.Ghosts.Values.Single(g => g.Kind == EntKind.Portal).A).IsEqual(1);

        rig.Press(1, Key.D);
        await rig.Ticks(45);
        rig.Press(1, Key.D, false);
        await rig.Until(() => rig.S(1).Invuln <= 0 && rig.Clients[0].Game.Alive, "spawn protection to end");
        int kills = rig.S(0).Kills;
        rig.Click(0, MouseButton.Left, true);
        for (int i = 0; i < 900 && rig.S(0).Kills == kills; i++)
        {
            if (rig.S(1).Alive) rig.AimAt(0, rig.S(1).Pos);
            await rig.Ticks(1);
        }
        rig.Click(0, MouseButton.Left, false);
        AssertInt(rig.S(0).Kills).IsEqual(kills + 1);
        await rig.Until(() => rig.Clients[0].Game.Room!.Ghosts.Values.Count(g => g.Kind == EntKind.Pickup) > 0, "loot to appear");
        await rig.Until(() => rig.S(1).Alive, "the victim to respawn");
    }

    [TestCase]
    public async Task BothMouseButtonsFireTheirOwnHand()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        GameClient c = rig.Clients[0].Game;
        rig.Game.Give(c.Slot, PickupKind.Weapon, (int)WeaponType.Bombs);
        await rig.Until(() => c.RightWeapon == WeaponType.Bombs, "the bombs");
        rig.Aim(0, new Vector2(400, 100));
        rig.Click(0, MouseButton.Right, true);
        await rig.Ticks(6);
        rig.Click(0, MouseButton.Right, false);
        await rig.Ticks(6);
        AssertInt(c.RightHand.Mag).IsEqual(3);
        AssertInt(c.LeftHand.Mag).IsEqual(12);
        rig.Click(0, MouseButton.Left, true);
        await rig.Ticks(6);
        rig.Click(0, MouseButton.Left, false);
        AssertInt(c.LeftHand.Mag).IsLess(12);
    }

    [TestCase]
    public async Task TheConsoleBringsTheUnoxcyte()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        ClientNode c = rig.Clients[0];
        c.Hosted = rig.Game;
        await rig.Tap(0, Key.Quoteleft);
        foreach (char ch in "/meatballs") rig.Type(0, ch);
        await rig.Ticks(2);
        await rig.Tap(0, Key.Enter);
        AssertBool(c.ConsoleOpen).IsFalse();
        await rig.Until(() => c.Game.Room!.Ghosts.Values.Any(g => g.Kind == EntKind.Creature && (Species)g.Sub == Species.Unoxcyte), "the unoxcyte to show up");
    }

    [TestCase]
    public async Task TheConsoleOpensThePortal()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        ClientNode c = rig.Clients[0];
        c.Hosted = rig.Game;
        await rig.Tap(0, Key.Quoteleft);
        foreach (char ch in "/opensesame") rig.Type(0, ch);
        await rig.Ticks(2);
        rig.Game.Place(rig.Slot(0), rig.RoomOf(0, RoomKind.Portal));
        await rig.Tap(0, Key.Enter);
        AssertBool(c.ConsoleOpen).IsFalse();
        await rig.Until(() => c.Game.Room!.Ghosts.Values.Any(g => g.Kind == EntKind.Portal && (PortalState)g.Sub == PortalState.Open), "the portal to open");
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
        float x = rig.S(0).Pos.X;
        rig.Press(0, Key.D);
        await rig.Ticks(20);
        rig.Press(0, Key.D, false);
        await rig.Tap(0, Key.I);
        AssertFloat(MathF.Abs(rig.S(0).Pos.X - x)).IsLess(1);
        AssertString(c.PanelName).IsEmpty();
        await rig.Tap(0, Key.Quoteleft);
        AssertBool(c.ConsoleOpen).IsFalse();

        await rig.Tap(0, Key.Quoteleft);
        await Type("/debug");
        AssertBool(c.ConsoleOpen).IsFalse();
        AssertObject(c.Debug).IsNotNull();
        await rig.Ticks(3);

        TileGrid grid = c.Game.Room!.Grid;
        Vector2 foot = c.View.SelfPos - c.View.CameraOrigin + new Vector2(0, 14);
        rig.Aim(0, foot);
        await rig.Ticks(3);
        Vector2 tile = ((c.View.Mouse + c.View.CameraOrigin) / TileGrid.Tile).Floor();
        Mat under = grid.At((int)tile.X, (int)tile.Y).Mat;
        AssertString(c.Debug!.TileUnder().Name).Contains(under == Mat.Empty ? "OPEN" : under.ToString().ToUpperInvariant());

        async Task Click(Vector2 at)
        {
            rig.Aim(0, at);
            rig.Click(0, MouseButton.Left, true);
            await rig.Ticks(3);
            rig.Click(0, MouseButton.Left, false);
        }

        await Click(c.Debug!.TabAt("WEAPONS"));
        AssertString(c.Debug.Tab).IsEqual("WEAPONS");
        rig.Aim(0, c.Debug.Reveal(PickupKind.Weapon, 1));
        rig.Click(0, MouseButton.WheelDown, true);
        rig.Click(0, MouseButton.WheelDown, false);
        AssertInt(c.Debug.Top).IsEqual(3);
        foreach (var item in new[] { ("WEAPONS", PickupKind.Weapon, (int)WeaponType.DiscCannon), ("ABILITIES", PickupKind.Ability, (int)Ability.PhaseDash), ("ITEMS", PickupKind.Medkit, 0) })
        {
            await Click(c.Debug.TabAt(item.Item1));
            await Click(c.Debug.Reveal(item.Item2, item.Item3));
            await rig.Until(() => c.Game.Bag.Carries(item.Item2, item.Item3), item.ToString());
        }
        await Click(c.Debug.TabAt("ENEMIES"));
        await Click(c.Debug.Reveal(null, (int)Species.Bulwark));
        await rig.Until(() => c.Game.Room!.Ghosts.Values.Any(g => g.Kind == EntKind.Creature && (Species)g.Sub == Species.Bulwark), "the bulwark");
        AssertInt(rig.Clients[0].Game.LeftHand.Mag).IsEqual(12);

        await rig.Tap(0, Key.Quoteleft);
        await Type("/debug");
        AssertObject(c.Debug).IsNull();
    }

    [TestCase]
    public async Task EverySoundHasItsFilesAndIsCredited()
    {
        await Task.CompletedTask;
        string credits = System.IO.File.ReadAllText(ProjectSettings.GlobalizePath("res://ATTRIBUTION.md"));
        string[] names = Sounds.Cues.SelectMany(c => Enumerable.Range(1, c.Value.Takes).Select(i => $"{c.Key}_{i}")).Concat(Sounds.Loops.Keys).ToArray();
        foreach (string name in names)
        {
            AssertObject(GD.Load<AudioStream>(Sounds.Path(name))).OverrideFailureMessage(name).IsNotNull();
            AssertBool(credits.Contains($"| {name}.ogg |")).OverrideFailureMessage(name + " is not in ATTRIBUTION.md").IsTrue();
        }
        AssertThat(DirAccess.GetFilesAt("res://sounds").Where(f => f.EndsWith(".ogg")).Select(f => f[..^4]).Order().ToArray()).IsEqual(names.Order().ToArray());
    }

    [TestCase]
    public async Task ThingsThatHappenAreHeard()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        ClientNode c = rig.Clients[0];
        var heard = new HashSet<string>();
        c.Sounds.Played += name => heard.Add(name);
        Task Hear(string name) => rig.Until(() => heard.Contains(name), name);
        await rig.Until(() => c.Game.Move.Ground, "the player to land");
        await rig.Ticks(30);
        AssertBool(heard.Contains("hurt")).IsFalse();

        rig.Click(0, MouseButton.Left, true);
        await Hear("pistol");
        rig.Click(0, MouseButton.Left, false);
        await rig.Tap(0, Key.Space);
        await Hear("jump");
        await Hear("land");
        rig.Press(0, Key.A);
        await rig.Ticks(40);
        rig.Press(0, Key.A, false);
        rig.Press(0, Key.D);
        await Hear("step");
        rig.Press(0, Key.D, false);
        rig.Game.SetBody(c.Game.Slot, 100, 0);
        rig.Game.Hurt(c.Game.Slot, 20);
        await Hear("hurt");
        rig.Game.Give(c.Game.Slot, PickupKind.Weapon, (int)WeaponType.Laser);
        await rig.Tap(0, Key.Key2);
        await Hear("draw");
        rig.Click(0, MouseButton.Left, true);
        await Hear("laser_loop");
        rig.Click(0, MouseButton.Left, false);
        rig.Game.Give(c.Game.Slot, PickupKind.Weapon, (int)WeaponType.DiscCannon);
        await rig.Tap(0, Key.Key3);
        rig.Click(0, MouseButton.Left, true);
        await Hear("disc");
        rig.Click(0, MouseButton.Left, false);
    }

    [TestCase]
    public async Task TheWheelAndNumberKeysSwitchLoadouts()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        GameClient c = rig.Clients[0].Game;
        AssertThat((c.Bag.Layout, c.LeftWeapon, c.RightWeapon)).IsEqual((0, WeaponType.Sidearm, WeaponType.None));
        rig.Game.Give(c.Slot, PickupKind.Weapon, (int)WeaponType.Shotgun);
        await rig.Until(() => c.Bag.Items.Count == 2, "the shotgun");
        void Notch(MouseButton b)
        {
            rig.Click(0, b, true);
            rig.Click(0, b, false);
        }

        await rig.Tap(0, Key.Key2);
        await rig.Until(() => c.LeftWeapon == WeaponType.Shotgun && c.RightWeapon == WeaponType.Shotgun, "the second loadout");
        await rig.Tap(0, Key.Key5);
        await rig.Until(() => c.Bag.Layout == 4 && c.LeftWeapon == WeaponType.None, "an empty loadout");
        Notch(MouseButton.WheelDown);
        await rig.Until(() => c.Bag.Layout == 0 && c.LeftWeapon == WeaponType.Sidearm, "the first loadout");
        Notch(MouseButton.WheelUp);
        await rig.Until(() => c.Bag.Layout == 1 && c.LeftWeapon == WeaponType.Shotgun, "the second loadout again");
    }

    [TestCase]
    public async Task WeaponsCanBeDraggedBetweenLoadouts()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        GameClient c = rig.Clients[0].Game;
        rig.Game.Give(c.Slot, PickupKind.Weapon, (int)WeaponType.Saber);
        await rig.Until(() => c.RightWeapon == WeaponType.Saber, "the saber beside the sidearm");
        await rig.Tap(0, Key.I);
        await rig.Ticks(3);
        Vector2 half = new(9, 9);
        rig.Aim(0, GameMenu.Shift + InventoryPanel.CellAt(Zone.Hands, 1, 0) + half);
        rig.Click(0, MouseButton.Left, true);
        await rig.Ticks(3);
        rig.Aim(0, GameMenu.Shift + InventoryPanel.CellAt(Zone.Hands, 6, 0) + half);
        await rig.Ticks(3);
        rig.Click(0, MouseButton.Left, false);
        await rig.Until(() => c.Bag.InLayout(3, 0)?.Weapon?.Type == WeaponType.Saber && c.RightWeapon == WeaponType.None, "the saber in the fourth loadout");
        await rig.Tap(0, Key.Key4);
        await rig.Until(() => c.LeftWeapon == WeaponType.Saber, "the saber in hand");
    }

    [TestCase]
    public async Task WalkingOutOfARoomExploresTheNextOne()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        int start = rig.S(0).Room;
        LocalServer.ExitInfo side = rig.Game.Exits(rig.Slot(0), start).FirstOrDefault(e => e.Gate == Ability.None && !e.Secret && e.Side is Side.Left or Side.Right);
        if (side.Neighbor != 0) rig.Press(0, side.Side == Side.Left ? Key.A : Key.D);
        else
        {
            rig.Game.Warp(rig.Slot(0), rig.S(0).Pos with { X = 32 * 8 });
            rig.Press(0, Key.S);
        }
        for (int i = 0; i < 60 && rig.S(0).Room == start; i++)
        {
            await rig.Tap(0, Key.Space);
            await rig.Ticks(8);
        }
        await rig.Until(() => rig.Clients[0].Game.Room!.Id != start, "the client to change rooms");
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
        AssertInt(rig.Clients[0].Game.LeftHand.Mag).IsEqual(12);
        await rig.Tap(0, Key.Escape);
        AssertString(rig.Clients[0].PanelName).IsEmpty();
        foreach (string tab in GameMenu.Tabs)
        {
            await rig.Tap(0, Key.I);
            Button b = rig.Clients[0].FindChildren("*", "Button", true, false).Cast<Button>().First(b => b.Text == tab.ToUpperInvariant());
            rig.Aim(0, b.GetGlobalRect().GetCenter());
            rig.Click(0, MouseButton.Left, true);
            await rig.Ticks(2);
            rig.Click(0, MouseButton.Left, false);
            await rig.Ticks(3);
            AssertString(rig.Clients[0].PanelName).IsEqual(tab);
            await rig.Tap(0, Key.Escape);
            AssertString(rig.Clients[0].PanelName).IsEmpty();
        }
        await rig.Tap(0, Key.M);
        AssertBool(rig.Clients[0].Hud.BigMap).IsTrue();
    }

    [TestCase]
    public async Task HoldingAScannerOnSomethingLogsItOnce()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        ClientNode c = rig.Clients[0];
        rig.Game.Give(c.Game.Slot, PickupKind.Weapon, (int)WeaponType.Scanner);
        await rig.Until(() => c.Game.RightWeapon == WeaponType.Scanner, "the scanner in the right hand");
        await rig.Ticks(60);
        Ghost crate = c.Game.Room!.Ghosts.Values.Where(g => g.Kind == EntKind.Crate).MaxBy(g => g.Pos.Y)!;
        rig.Game.Warp(c.Game.Slot, crate.Pos + new System.Numerics.Vector2(-40, -4));
        await rig.Ticks(40);
        for (int pass = 0; pass < 2; pass++)
        {
            Vector2 at = new Vector2(crate.Pos.X, crate.Pos.Y) - c.View.CameraOrigin;
            rig.Aim(0, at);
            await rig.Ticks(20);
            rig.Aim(0, new Vector2(crate.Pos.X, crate.Pos.Y) - c.View.CameraOrigin);
            rig.Click(0, MouseButton.Right, true);
            await rig.Ticks(150);
            rig.Click(0, MouseButton.Right, false);
            await rig.Ticks(10);
        }
        AssertInt(c.Game.Logs.Count).IsEqual(1);
        AssertThat(c.Game.Logs[0].Kind).IsEqual(EntKind.Crate);
    }

    [TestCase]
    public async Task PausingHoldsTheCameraAndKeysCanBeRebound()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        ClientNode c = rig.Clients[0];
        async Task ClickOn(string text, int nth = 0)
        {
            Button b = c.FindChildren("*", "Button", true, false).Cast<Button>().Where(b => b.IsVisibleInTree() && b.Text == text).ElementAt(nth);
            rig.Aim(0, b.GetGlobalRect().GetCenter());
            rig.Click(0, MouseButton.Left, true);
            await rig.Ticks(2);
            rig.Click(0, MouseButton.Left, false);
            await rig.Ticks(3);
        }
        rig.Aim(0, new Vector2(240, 135));
        await rig.Ticks(60);
        try
        {
            await rig.Tap(0, Key.Escape);
            Vector2 cam = c.View.CameraOrigin;
            rig.Aim(0, new Vector2(470, 10));
            await rig.Ticks(30);
            AssertThat(c.View.CameraOrigin).IsEqual(cam);

            AssertString(c.PanelName).IsEqual("settings");
            await ClickOn("SPACE");
            await rig.Tap(0, Key.Escape);
            AssertString(c.PanelName).IsEqual("settings");
            AssertInt(Controls.Get("jump", 0)).IsEqual((int)Key.Space);
            await ClickOn("SPACE");
            await rig.Tap(0, Key.E);
            AssertInt(Controls.Get("jump", 0)).IsEqual((int)Key.E);
            AssertInt(Controls.Get("interact", 0)).IsEqual(0);
            await rig.Tap(0, Key.Escape);
            AssertString(c.PanelName).IsEmpty();

            await rig.Until(() => c.Game.Move.Ground, "the player to land");
            rig.Press(0, Key.Space);
            await rig.Ticks(6);
            AssertBool(c.Game.Move.Ground).IsTrue();
            rig.Press(0, Key.Space, false);
            rig.Press(0, Key.E);
            await rig.Until(() => !c.Game.Move.Ground, "the new key to jump", 30);
            rig.Press(0, Key.E, false);
            rig.Aim(0, new Vector2(470, 10));
            await rig.Ticks(30);
            AssertBool(c.View.CameraOrigin.DistanceTo(cam) > 5).IsTrue();
        }
        finally
        {
            Controls.Reset();
        }
        AssertInt(Controls.Get("interact", 0)).IsEqual((int)Key.E);
    }

    [TestCase]
    public async Task ItemsCanBeDraggedAndRotated()
    {
        using var rig = new Rig(1);
        await rig.Joined();
        Inventory bag = rig.Clients[0].Game.Bag;
        rig.Game.Give(rig.Slot(0), PickupKind.Module, (int)Module.Plating);
        await rig.Until(() => bag.Items.Count == 2, "the plate to arrive");
        // The bag is read anew with every change.
        Item Plate() => bag.Items.First(i => i.Kind == PickupKind.Module);
        Item plate = Plate();
        await rig.Tap(0, Key.I);
        const int cell = Bounty.Core.Art.Models.GearCell;
        Vector2 Center(Zone z, float x, float y) => GameMenu.Shift + InventoryPanel.Origin(z) + new Vector2(x, y) * cell;
        rig.Aim(0, Center(Zone.Body, plate.X + 1, plate.Y + 1.5f));
        await rig.Ticks(2);
        rig.Click(0, MouseButton.Left, true);
        await rig.Ticks(2);
        await rig.Tap(0, Key.R);
        rig.Aim(0, Center(Zone.Pack, 4.5f, 3));
        await rig.Ticks(2);
        rig.Click(0, MouseButton.Left, false);
        await rig.Until(() => Plate().Zone == Zone.Pack, "the plate to reach the pack");
        plate = Plate();
        AssertThat((plate.X, plate.Y, plate.Rot)).IsEqual((3, 2, 1));
        rig.Click(0, MouseButton.Right, true);
        await rig.Until(() => Plate().Zone == Zone.Body, "right click to wear it");
    }

    [TestCase]
    public async Task ServerNoticesAClientLeaving()
    {
        using var rig = new Rig(2);
        await rig.Joined();
        rig.Clients[1].QueueFree();
        await rig.Until(() => rig.Game.Online == 1, "the server to drop the client");
        AssertInt(rig.S(0).Worlds).IsEqual(1);
    }
}

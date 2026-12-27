using System.Numerics;
using Bounty.Core.Net;
using Bounty.Core.Sim;
using Bounty.Core.World;
using GdUnit4;
using static GdUnit4.Assertions;

namespace Bounty.Tests;

/// The game's client against the real server, over a network that can be made bad. What the server does by itself is
/// tested in server/src/server_test.zig.
[TestSuite]
public class NetTest
{
    sealed class Network
    {
        sealed class End : ILink
        {
            readonly Network _net;
            readonly Peer _self;
            public readonly PriorityQueue<byte[], int> Inbox = new();

            public End(Network net, ushort port) { _net = net; _self = new Peer { Port = port }; }

            public void Send(ReadOnlySpan<byte> data)
            {
                if (!_net.Lost) _net._toServer.Enqueue((_self, data.ToArray()), _net.Arrival);
            }

            public bool TryReceive(out ArraySegment<byte> data)
            {
                data = default;
                if (!Inbox.TryPeek(out _, out int due) || due > _net._now) return false;
                data = Inbox.Dequeue();
                return true;
            }

            public void Close() { }
        }

        readonly LocalServer _server;
        readonly List<End> _ends = new();
        readonly PriorityQueue<(Peer From, byte[] Data), int> _toServer = new();
        readonly Random _random = new(5);
        int _now;
        /// Ticks each way, and up to so many more at random, which also changes the order.
        public int Latency, Jitter;
        public float Loss;

        public Network(LocalServer server) => _server = server;

        bool Lost => _random.NextSingle() < Loss;
        int Arrival => _now + Latency + _random.Next(Jitter + 1);

        public ILink Connect()
        {
            _ends.Add(new End(this, (ushort)_ends.Count));
            return _ends[^1];
        }

        public void Tick()
        {
            _now++;
            while (_toServer.TryPeek(out var p, out int due) && due <= _now)
            {
                _toServer.Dequeue();
                _server.Receive(p.From, p.Data);
            }
            _server.Tick();
            while (_server.TryTake(out Peer to, out ArraySegment<byte> data))
                if (!Lost) _ends[to.Port].Inbox.Enqueue(data.ToArray(), Arrival);
        }
    }

    sealed class Rig : IDisposable
    {
        public readonly LocalServer Server;
        public readonly Network Net;
        public readonly List<GameClient> Clients = new();
        public readonly List<Btn> Held = new();

        public Rig(int clients, int latency = 0, float loss = 0, int jitter = 0, ServerConfig? cfg = null)
        {
            Server = new LocalServer(cfg ?? new ServerConfig { Seed = 9, RespawnSeconds = 0.5f });
            Net = new Network(Server) { Latency = latency, Loss = loss, Jitter = jitter };
            for (int i = 0; i < clients; i++)
            {
                Clients.Add(new GameClient(Net.Connect(), "p" + i));
                Held.Add(Btn.None);
                for (int k = 0; k < 600 && Clients[i].Link != LinkState.Joined; k++) Run(1);
            }
            Run(60 + latency * 4);
        }

        public void Run(int ticks)
        {
            for (int i = 0; i < ticks; i++)
            {
                for (int c = 0; c < Clients.Count; c++) Clients[c].Tick(Held[c], 0);
                Net.Tick();
            }
        }

        public LocalServer.PlayerInfo S(int i) => Server.Player(Clients[i].Slot);

        public void Through(int i)
        {
            uint slot = Clients[i].Slot;
            Server.Warp(slot, Server.Find(slot, EntKind.Portal)!.Value.Pos);
            Held[i] = Btn.Interact;
            Run(10);
            Held[i] = Btn.None;
            Run(20 + Net.Latency * 4);
        }

        /// Has the first player invade the second, who waits at the portal.
        public void Meet()
        {
            uint slot = Clients[0].Slot;
            Server.Place(slot, Server.Rooms(slot).ToList().FindIndex(r => r.Kind == RoomKind.Portal));
            AssertInt(Server.OpenPortal(slot)).IsEqual(1);
            Run(30 + Net.Latency * 4);
            Through(0);
            Server.Place(Clients[1].Slot, S(0).Room);
            Run(30 + Net.Latency * 4);
        }

        public void Dispose() => Server.Dispose();
    }

    [TestCase]
    public void RadarFindsTheUnoxcyteAndItsGripReachesTheClient()
    {
        using var rig = new Rig(1);
        GameClient c = rig.Clients[0];
        rig.Server.Give(c.Slot, PickupKind.Weapon, (int)WeaponType.Radar);
        AssertBool(rig.Server.Summon(c.Slot, c.Move.Pos + new Vector2(60, 0))).IsTrue();
        rig.Run(40);
        AssertInt(c.Radar.Count).IsEqual(1);
        var (who, x, y) = c.Radar[0];
        RoomView room = c.Maps[c.Room!.World][c.Room.Id];
        AssertInt(who).IsEqual(0);
        AssertBool(x >= room.X && x <= room.X + room.CW && y >= room.Y && y <= room.Y + room.CH).IsTrue();
        Ghost blob = c.Room.Ghosts.Values.Single(g => g.Kind == EntKind.Creature && (Species)g.Sub == Species.Unoxcyte);
        AssertBool(blob.A > 0 && blob.B > 0).IsTrue();
        bool held = false;
        for (int i = 0; i < 900 && !held; i++)
        {
            rig.Run(1);
            held = c.Move.Held;
        }
        AssertBool(held).IsTrue();
    }

    [TestCase(0, 0)]
    [TestCase(4, 0)]
    public void OthersMoveAtAnEvenPace(int latency, int jitter)
    {
        using var rig = new Rig(1, latency, 0, jitter);
        GameClient c = rig.Clients[0];
        rig.Server.ClearCreatures(c.Slot);
        rig.Held[0] = Btn.Right;
        rig.Run(40);
        // The player's own ghost comes from the server like anyone else's.
        Ghost self = c.Room!.Ghosts[c.Room.SelfId];
        var steps = new List<float>();
        for (int i = 0; i < 60; i++)
        {
            float x = self.Pos.X;
            rig.Run(1);
            steps.Add(self.Pos.X - x);
        }
        AssertFloat(steps.Average()).IsGreater(1);
        AssertFloat(steps.Max() - steps.Min()).OverrideFailureMessage(string.Join(" ", steps.Select(s => s.ToString("0.00")))).IsLess(0.4f);
    }

    [TestCase]
    public void EachPlayerStartsInTheirOwnWorld()
    {
        using var rig = new Rig(3);
        AssertInt(rig.Clients.Select(c => c.Room!.World).Distinct().Count()).IsEqual(3);
        AssertBool(rig.Clients.All(c => c.Room!.Kind == RoomKind.Gate && c.Alive)).IsTrue();
        AssertInt(rig.Clients[0].Roster.Count).IsEqual(3);
        AssertString(rig.Clients[0].Roster[2].Name).IsEqual("P2");
        AssertInt(rig.Clients[0].Session).IsEqual(1);
        AssertThat(rig.Clients[0].LeftWeapon).IsEqual(WeaponType.Sidearm);
        AssertInt(rig.Clients[0].LeftHand.Mag).IsEqual(12);
    }

    [TestCase(0, 0f, 0)]
    [TestCase(6, 0f, 0)]
    [TestCase(6, 0.15f, 0)]
    [TestCase(4, 0.1f, 6)]
    public void PredictionAgreesWithTheServer(int latency, float loss, int jitter)
    {
        using var rig = new Rig(1, latency, loss, jitter);
        GameClient c = rig.Clients[0];
        float start = c.Move.Pos.X;
        Btn[] script = { Btn.Right, Btn.Right | Btn.Jump, Btn.Left, Btn.Left | Btn.Jump, Btn.Jump };
        float worst = 0, far = 0;
        for (int i = 0; i < 40; i++)
        {
            rig.Held[0] = script[i % script.Length];
            rig.Run(13);
            worst = MathF.Max(worst, c.Smoothing.Length());
            far = MathF.Max(far, MathF.Abs(c.Move.Pos.X - start));
        }
        rig.Held[0] = Btn.None;
        rig.Run(120);
        AssertFloat(Vector2.Distance(c.Move.Pos, rig.S(0).Pos)).IsLess(0.5f);
        AssertFloat(far).IsGreater(20);
        if (loss == 0 && jitter == 0) AssertFloat(worst).IsLess(1);
    }

    [TestCase]
    public void EverythingArrivesOverABadConnection()
    {
        using var rig = new Rig(2, 5, 0.25f, 8);
        rig.Run(60);
        rig.Meet();
        uint slot = rig.Clients[1].Slot;
        rig.Server.SetTile(slot, 30, 15, Mat.Ice);
        rig.Server.SetTile(slot, 33, 26, Mat.Empty, Fluid.Water, 8);
        rig.Server.Give(slot, PickupKind.Module, (int)Module.Servo);
        foreach (GameClient c in rig.Clients) c.UseItem(c.Bag.Items[0].Id);
        rig.Run(500);
        Cell[] truth = rig.Server.Tiles(slot);
        foreach (GameClient c in rig.Clients)
        {
            AssertInt(c.Room!.World).IsEqual(rig.S(1).Home);
            for (int i = 0; i < truth.Length; i++)
            {
                AssertThat(c.Room.Grid.Cells[i].Mat).IsEqual(truth[i].Mat);
                AssertInt(c.Room.Grid.Cells[i].Level).IsEqual(truth[i].Level);
            }
            // Sent many times over, but carried out once.
            AssertThat(c.LeftWeapon).IsEqual(WeaponType.None);
        }
        AssertInt(rig.Clients[1].Bag.Items.Count).IsEqual(2);
    }

    [TestCase]
    public void PortalsShowTheirTallyAndWhoElseIsThere()
    {
        using var rig = new Rig(2);
        rig.Meet();
        AssertInt(rig.Clients[0].Room!.World).IsEqual(rig.S(1).Home);
        AssertInt(rig.Clients[1].Hunters).IsEqual(1);
        AssertInt(rig.Clients[0].Hunters).IsEqual(0);
        AssertBool(rig.Clients[1].Prey == null).IsTrue();
        RoomView room = rig.Clients[0].Maps[rig.Clients[0].Room!.World][rig.Clients[0].Room!.Id];
        var (px, py) = rig.Clients[0].Prey!.Value;
        AssertBool(px >= room.X && px <= room.X + 1 && py >= room.Y && py <= room.Y + 1).IsTrue();
        foreach (GameClient c in rig.Clients)
        {
            Ghost portal = c.Room!.Ghosts.Values.Single(g => g.Kind == EntKind.Portal);
            AssertInt(portal.A).IsEqual(1);
            AssertThat((PortalState)portal.Sub).IsEqual(PortalState.Used);
            AssertInt(c.Room!.Ghosts.Values.Count(g => g.Kind == EntKind.Player)).IsEqual(2);
        }
        rig.Through(0);
        AssertInt(rig.Clients[0].Room!.World).IsEqual(rig.S(0).Home);
        AssertInt(rig.Clients[1].Room!.Ghosts.Values.Count(g => g.Kind == EntKind.Player)).IsEqual(1);
    }

    [TestCase]
    public void HealthBarsMoveSmoothlyToWhereTheServerSays()
    {
        using var rig = new Rig(1);
        GameClient c = rig.Clients[0];
        AssertBool(c.SpraySeed != 0).IsTrue();
        AssertFloat(c.ShownHp).IsEqual(1);
        rig.Server.SetBody(c.Slot, 40, 0);
        float before = c.ShownHp;
        for (int i = 0; i < 60; i++)
        {
            rig.Run(1);
            AssertBool(c.ShownHp <= before && before - c.ShownHp < 0.13f).IsTrue();
            before = c.ShownHp;
        }
        AssertFloat(c.ShownHp).IsEqualApprox(0.4f, 0.01f);
        AssertFloat(c.Room!.Ghosts[c.Room.SelfId].ShownHp).IsEqualApprox(0.4f, 0.01f);
    }

    [TestCase]
    public void DeathIsShownAndStartsOver()
    {
        using var rig = new Rig(2);
        GameClient c = rig.Clients[0];
        rig.Meet();
        rig.Server.Give(c.Slot, PickupKind.Ability, (int)Ability.PhaseDash);
        rig.Server.Give(c.Slot, PickupKind.Weapon, (int)WeaponType.Saber);
        rig.Run(5);
        AssertInt(c.Abilities & 1 << (int)Ability.PhaseDash).IsNotEqual(0);
        int lost = rig.S(0).Home;
        rig.Server.Hurt(c.Slot, 999, rig.Clients[1].Slot);
        rig.Run(10);
        AssertBool(c.Alive).IsFalse();
        AssertString(c.KilledBy!).IsEqual("P1");
        AssertBool(rig.Clients[1].Toasts.Contains("P0 WAS CLAIMED BY P1")).IsTrue();
        AssertInt(rig.S(1).Kills).IsEqual(1);
        AssertThat(c.Roster.Select(r => (r.Kills, r.Deaths)).ToArray()).ContainsExactly((0u, 1u), (1u, 0u));
        AssertInt(rig.Clients[1].Room!.Ghosts.Values.Count(g => g.Kind == EntKind.Pickup)).IsGreater(0);
        rig.Run(60);
        AssertBool(c.Alive).IsTrue();
        AssertObject(c.KilledBy).IsNull();
        AssertInt(c.Room!.World).IsNotEqual(lost);
        AssertInt(c.Abilities).IsEqual(1 << (int)Ability.Clearance);
        AssertInt(c.Bag.Items.Count).IsEqual(1);
        AssertInt(c.Maps.Count).IsEqual(1);
    }

    [TestCase]
    public void InventoryMovesGoThroughTheServer()
    {
        using var rig = new Rig(1, 3);
        GameClient c = rig.Clients[0];
        rig.Server.Give(c.Slot, PickupKind.Module, (int)Module.Servo);
        rig.Run(20);
        Item servo = c.Bag.Items.Find(i => i.Kind == PickupKind.Module)!;
        c.MoveItem(servo.Id, Zone.Pack, 2, 3, 1);
        rig.Run(20);
        servo = c.Bag.Find(servo.Id)!;
        AssertThat((servo.Zone, servo.X, servo.Y, servo.Rot)).IsEqual((Zone.Pack, 2, 3, 1));
        c.MoveItem(servo.Id, Zone.Hands, 0, 0, 0);
        c.MoveItem(200, Zone.Pack, 0, 0, 0);
        c.MoveItem(servo.Id, (Zone)9, 0, 0, 0);
        rig.Run(20);
        AssertThat(c.Bag.Find(servo.Id)!.Zone).IsEqual(Zone.Pack);
        c.Discard(servo.Id);
        rig.Run(20);
        AssertObject(c.Bag.Find(servo.Id)).IsNull();
    }

    [TestCase]
    public void EveryItemCanBeSpawnedButOnlyWithCheatsOn()
    {
        using var off = new Rig(1);
        off.Clients[0].Spawn(PickupKind.Weapon, (int)WeaponType.Laser);
        off.Run(10);
        AssertInt(off.Clients[0].Bag.Items.Count).IsEqual(1);
        AssertBool(off.Clients[0].Toasts.Exists(t => t.Contains("CHEATS ARE OFF"))).IsTrue();

        using var on = new Rig(1, cfg: new ServerConfig { Seed = 9, Cheats = true });
        GameClient c = on.Clients[0];
        foreach (var (kind, sub) in ItemInfo.All)
        {
            on.Server.EmptyBag(c.Slot);
            c.Spawn(kind, sub);
            on.Run(10);
            AssertBool(c.Bag.Carries(kind, sub)).OverrideFailureMessage($"{kind} {sub}").IsTrue();
        }
    }

    [TestCase]
    public void ManyCommandsAtOnceAllArriveInOrder()
    {
        using var rig = new Rig(1, 4, 0.2f, 4, new ServerConfig { Seed = 9, Cheats = true });
        GameClient c = rig.Clients[0];
        for (int i = 0; i < 40; i++) c.Spawn(PickupKind.Ingredient, i % 4);
        c.SelectLayout(1);
        rig.Run(400);
        AssertInt(c.Bag.Layout).IsEqual(1);
        AssertInt(c.Bag.Items.Where(i => i.Kind == PickupKind.Ingredient).Sum(i => i.Count)).IsGreater(100);
    }

    [TestCase]
    public void WinningIsAnnouncedAndANewRoundBegins()
    {
        using var rig = new Rig(2, cfg: new ServerConfig { Seed = 4, RoundResetSeconds = 1 });
        int world = rig.S(0).Home;
        rig.Server.Win(rig.Clients[0].Slot);
        rig.Run(10);
        AssertBool(rig.Clients.All(c => c.Victor?.Name == "P0")).IsTrue();
        rig.Run(90);
        AssertInt(rig.S(0).Home).IsNotEqual(world);
        AssertBool(rig.Clients.All(c => c.Victor == null && c.Alive)).IsTrue();
    }

    [TestCase]
    public void FullServersRefuseAndSilentOnesAreGivenUpOn()
    {
        using var rig = new Rig(2, cfg: new ServerConfig { MaxPlayers = 1 });
        AssertThat(rig.Clients[1].Link).IsEqual(LinkState.Refused);
        AssertString(rig.Clients[1].LinkError).IsEqual("SERVER FULL");
        AssertThat(rig.Clients[0].Link).IsEqual(LinkState.Joined);
        rig.Net.Loss = 1;
        rig.Run(700);
        AssertThat(rig.Clients[0].Link).IsEqual(LinkState.Lost);
        AssertInt(rig.Server.Online).IsEqual(0);
    }

    [TestCase]
    public void LeavingIsNoticedAtOnce()
    {
        using var rig = new Rig(2);
        rig.Clients[1].Close();
        rig.Clients.RemoveAt(1);
        rig.Run(5);
        AssertInt(rig.Server.Online).IsEqual(1);
        AssertInt(rig.S(0).Worlds).IsEqual(1);
        AssertInt(rig.Clients[0].Roster.Count).IsEqual(1);
    }

    [TestCase]
    public void NonsenseFromAServerIsIgnored()
    {
        using var rig = new Rig(1);
        var link = new Junk();
        var c = new GameClient(link, "x");
        for (int i = 0; i < 20_000; i++) c.Tick(Btn.None, 0);
        AssertThat(c.Link).IsEqual(LinkState.Connecting);
    }

    sealed class Junk : ILink
    {
        readonly Random _random = new(3);
        public void Send(ReadOnlySpan<byte> data) { }
        public void Close() { }

        public bool TryReceive(out ArraySegment<byte> data)
        {
            var bytes = new byte[_random.Next(40)];
            _random.NextBytes(bytes);
            if (bytes.Length > 0) bytes[0] %= 6;
            data = bytes;
            return _random.Next(3) > 0;
        }
    }
}

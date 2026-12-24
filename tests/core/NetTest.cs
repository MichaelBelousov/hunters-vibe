using System.Numerics;
using Bounty.Core.Net;
using Bounty.Core.Sim;
using Bounty.Core.World;
using GdUnit4;
using static GdUnit4.Assertions;

namespace Bounty.Tests;

[TestSuite]
public class NetTest
{
    sealed class Rig
    {
        public readonly LoopbackNetwork Net = new();
        public readonly GameServer Server;
        public readonly List<GameClient> Clients = new();
        public readonly List<Btn> Held = new();

        public Rig(int clients, int latency = 0, float loss = 0, ServerConfig? cfg = null)
        {
            Net.Latency = latency;
            Net.Loss = loss;
            Server = new GameServer(Net.Server, cfg ?? new ServerConfig { Seed = 9, RespawnSeconds = 0.5f });
            for (int i = 0; i < clients; i++)
            {
                Clients.Add(new GameClient(Net.Connect(), "p" + i));
                Held.Add(Btn.None);
            }
            Run(60 + latency * 4);
        }

        public void Run(int ticks)
        {
            for (int i = 0; i < ticks; i++)
            {
                for (int c = 0; c < Clients.Count; c++) Clients[c].Tick(Held[c], 0);
                Server.Tick();
            }
        }

        public Session S(int i) => Server.Sessions.First(s => s.Id == Clients[i].Session);

        public void Warp(int i, Vector2 at)
        {
            S(i).Ent.M.Pos = S(i).Ent.Pos = at;
            S(i).Ent.M.Vel = Vector2.Zero;
        }

        public void ToPortal(int i) => Warp(i, S(i).Room!.Portal!.Pos + new Vector2(0, 14));

        public void Visit(int i, int worldOf)
        {
            ToPortal(i);
            Held[i] = Btn.Interact;
            Run(30);
            Held[i] = Btn.None;
            Run(30);
            PortalEntry e = Clients[i].PortalMenu!.First(p => p.World == S(worldOf).Home);
            Clients[i].Travel(e.World, e.Room);
            Run(60);
        }
    }

    [TestCase]
    public void EachPlayerStartsInTheirOwnWorld()
    {
        var rig = new Rig(3);
        AssertInt(rig.Clients.Select(c => c.Room!.World).Distinct().Count()).IsEqual(3);
        AssertBool(rig.Clients.All(c => c.Room!.Kind == RoomKind.Portal && c.Alive)).IsTrue();
        AssertInt(rig.Clients[0].Roster.Count).IsEqual(3);
    }

    [TestCase(0, 0f)]
    [TestCase(6, 0f)]
    [TestCase(6, 0.15f)]
    public void PredictionAgreesWithTheServer(int latency, float loss)
    {
        var rig = new Rig(1, latency, loss);
        float start = rig.Clients[0].Move.Pos.X;
        Btn[] script = { Btn.Right, Btn.Right | Btn.Jump, Btn.Left, Btn.Left | Btn.Jump, Btn.Jump };
        float worst = 0;
        for (int i = 0; i < 40; i++)
        {
            rig.Held[0] = script[i % script.Length];
            rig.Run(13);
            worst = MathF.Max(worst, rig.Clients[0].Smoothing.Length());
        }
        rig.Held[0] = Btn.None;
        rig.Run(120);
        AssertFloat(Vector2.Distance(rig.Clients[0].Move.Pos, rig.S(0).Ent.Pos)).IsLess(0.5f);
        AssertFloat(MathF.Abs(rig.Clients[0].Move.Pos.X - start) + 1).IsGreater(1);
        if (loss == 0) AssertFloat(worst).IsLess(1);
    }

    [TestCase]
    public void PortalsCrossWorldsAndKeepATally()
    {
        var rig = new Rig(2);
        rig.Visit(0, 1);
        AssertInt(rig.Clients[0].Room!.World).IsEqual(rig.S(1).Home);
        AssertObject(rig.S(0).Room).IsEqual(rig.S(1).Room!);
        AssertBool(rig.Clients[1].Toasts.Any(t => t.Contains("TALLY"))).IsTrue();
        foreach (GameClient c in rig.Clients)
            AssertInt(c.Room!.Ghosts.Values.Single(g => g.Kind == EntKind.Portal).A).IsEqual(1);
        AssertInt(rig.Clients[1].Room!.Ghosts.Values.Count(g => g.Kind == EntKind.Player)).IsEqual(2);
        rig.Visit(0, 0);
        AssertInt(rig.Clients[0].Room!.World).IsEqual(rig.S(0).Home);
        AssertInt(rig.S(1).World.Tally.Values.Sum()).IsEqual(2);
    }

    [TestCase]
    public void TravelNeedsAPortalNearby()
    {
        var rig = new Rig(2);
        rig.Warp(0, new Vector2(400, 200));
        rig.Clients[0].Travel(rig.S(1).Home, 0);
        rig.Run(20);
        AssertInt(rig.S(0).World.Id).IsEqual(rig.S(0).Home);
    }

    [TestCase]
    public void WalkingThroughADoorBuildsTheNextRoomAndUpdatesTheMap()
    {
        var rig = new Rig(1);
        RoomSim room = rig.S(0).Room!;
        Exit e = room.Node.Exits.First(x => x.Gate == Ability.None);
        var (x, y) = RoomBuilder.DoorTile(room.Node, e);
        AssertInt(rig.S(0).World.Rooms.Count).IsEqual(1);
        rig.Warp(0, new Vector2(x * 8 + 8, y * 8 - 4));
        rig.Held[0] = e.Side switch { Side.Left => Btn.Left, Side.Right => Btn.Right, Side.Up => Btn.Jump, _ => Btn.Down | Btn.Jump };
        rig.Run(40);
        AssertInt(rig.S(0).Room!.Node.Id).IsEqual(e.Neighbor);
        AssertInt(rig.S(0).World.Rooms.Count).IsEqual(2);
        AssertInt(rig.Clients[0].Room!.Id).IsEqual(e.Neighbor);
        AssertInt(rig.Clients[0].Maps[rig.S(0).Home].Values.Count(r => r.Seen)).IsEqual(2);
    }

    /// Uses every open door of many rooms with real physics, climbing the shaft from the floor for upward exits.
    [TestCase]
    public void EveryDoorWorksInPractice()
    {
        var tried = new int[4];
        for (ulong seed = 0; seed < 6; seed++)
        {
            var rig = new Rig(1, cfg: new ServerConfig { Seed = seed });
            Session s = rig.S(0);
            for (int hop = 0; hop < 14; hop++)
            {
                RoomSim room = s.Room!;
                room.Ents.RemoveAll(e => e is CreatureEnt);
                s.Ent.Hp = 1e6f;
                Exit e = room.Node.Exits.Where(x => x.Gate == Ability.None).OrderBy(x => tried[(int)x.Side]).ThenByDescending(x => x.Neighbor).First();
                tried[(int)e.Side]++;
                var (x, y) = RoomBuilder.DoorTile(room.Node, e);
                if (e.Side == Side.Up) y += RoomBuilder.FloorRow - 3;
                rig.Warp(0, new Vector2(e.Side is Side.Up or Side.Down ? x * 8 + 16 : x * 8 + 8, (y + 1) * 8 - 10));
                rig.Run(5);
                for (int i = 0; i < 90 && s.Room == room; i++)
                {
                    rig.Held[0] = e.Side switch { Side.Left => Btn.Left, Side.Right => Btn.Right, Side.Up => Btn.Jump, _ => Btn.Down | Btn.Jump };
                    rig.Run(14);
                    rig.Held[0] = Btn.None;
                    rig.Run(6);
                }
                string where = $"seed {seed} room {room.Node.Id} {room.Node.Theme} going {e.Side}";
                AssertInt(s.Room!.Node.Id).OverrideFailureMessage($"{where}: never left").IsEqual(e.Neighbor);
                s.Room.Ents.RemoveAll(c => c is CreatureEnt);
                rig.Held[0] = Btn.None;
                rig.Run(60);
                AssertInt(s.Room!.Node.Id).OverrideFailureMessage($"{where}: fell back").IsEqual(e.Neighbor);
            }
        }
        foreach (int n in tried) AssertInt(n).IsGreater(5);
    }

    [TestCase]
    public void DeathStartsOverInANewWorld()
    {
        var rig = new Rig(2);
        rig.Visit(0, 1);
        PlayerEnt a = rig.S(0).Ent, b = rig.S(1).Ent;
        a.Invuln = b.Invuln = 0;
        a.Abilities = 2;
        a.Kills = 3;
        int lost = rig.S(0).Home;
        a.Weapons.Add(new Weapon(WeaponType.Saber));
        rig.S(0).Room!.Hurt(a, 999, DamageType.Kinetic, b, Vector2.Zero);
        rig.Run(5);
        AssertObject(rig.S(0).Room).IsNull();
        AssertBool(rig.Clients[0].Alive).IsFalse();
        AssertString(rig.Clients[0].KilledBy!).IsEqual("P1");
        AssertInt(b.Kills).IsEqual(1);
        AssertInt(rig.Clients[1].Room!.Ghosts.Values.Count(g => g.Kind == EntKind.Pickup)).IsGreater(6);
        rig.Run(60);
        AssertInt(rig.Clients[0].Room!.World).IsEqual(rig.S(0).Home);
        AssertInt(rig.S(0).Home).IsNotEqual(lost);
        AssertBool(rig.Server.Worlds.ContainsKey(lost)).IsFalse();
        AssertBool(rig.Clients[0].Alive).IsTrue();
        AssertObject(rig.Clients[0].KilledBy).IsNull();
        AssertInt(rig.Clients[0].Abilities).IsEqual(0);
        AssertInt(rig.Clients[0].Weapons.Count).IsEqual(1);
        AssertInt(rig.S(0).Ent.Kills).IsEqual(0);
        AssertInt(rig.Clients[0].Maps.Count).IsEqual(1);
    }

    [TestCase]
    public void AVisitorKeepsAnAbandonedWorldAliveAndCanGoHome()
    {
        var rig = new Rig(2);
        int lost = rig.S(1).Home;
        rig.Visit(0, 1);
        rig.S(1).Ent.Invuln = 0;
        rig.S(1).Room!.Hurt(rig.S(1).Ent, 999, DamageType.Fire, null, Vector2.Zero);
        rig.Run(90);
        AssertInt(rig.S(0).World.Id).IsEqual(lost);
        AssertInt(rig.S(1).Home).IsNotEqual(lost);
        AssertBool(rig.Server.IsWorldOwner(rig.S(0).Room!, rig.S(0).Ent)).IsFalse();
        rig.Visit(0, 0);
        AssertInt(rig.S(0).World.Id).IsEqual(rig.S(0).Home);
        AssertBool(rig.Server.Worlds.ContainsKey(lost)).IsFalse();
    }

    [TestCase]
    public void TerrainChangesReachEveryoneInTheRoom()
    {
        var rig = new Rig(2);
        rig.Visit(0, 1);
        rig.S(1).Room!.Grid.SetMat(30, 15, Mat.Ice);
        rig.S(1).Room!.Grid.SetFluid(33, 26, Fluid.Water, 8);
        rig.Run(200);
        foreach (GameClient c in rig.Clients)
        {
            AssertThat(c.Room!.Grid.At(30, 15).Mat).IsEqual(Mat.Ice);
            for (int i = 0; i < c.Room.Grid.Cells.Length; i++)
                AssertInt(c.Room.Grid.Cells[i].Level).IsEqual(rig.S(1).Room!.Grid.Cells[i].Level);
        }
    }

    [TestCase]
    public void KillingTheCoreWinsAndStartsANewRound()
    {
        var rig = new Rig(2, cfg: new ServerConfig { Seed = 4, RoundResetSeconds = 1 });
        int world = rig.S(0).Home;
        RoomSim room = rig.S(0).Room!;
        rig.Server.BossDied(room, new BossEnt());
        rig.Run(5);
        AssertBool(rig.Clients.All(c => c.Victor?.Name == "P0")).IsTrue();
        rig.Run(90);
        AssertInt(rig.S(0).Home).IsNotEqual(world);
        AssertBool(rig.Clients.All(c => c.Victor == null && c.Alive)).IsTrue();
    }

    [TestCase]
    public void GarbagePacketsAreIgnored()
    {
        var rig = new Rig(1);
        ITransport bad = rig.Net.Connect();
        var rng = new Bounty.Core.Rng(3);
        for (int i = 0; i < 500; i++)
        {
            var data = new byte[rng.Range(0, 24)];
            for (int k = 0; k < data.Length; k++) data[k] = (byte)rng.Range(0, k == 0 ? 7 : 256);
            bad.Send(Protocol.ServerPeer, data, true);
        }
        rig.Run(30);
        AssertBool(rig.Clients[0].Alive).IsTrue();
    }

    [TestCase]
    public void LeavingCleansUpTheWorld()
    {
        var rig = new Rig(2);
        rig.Clients[1].Close();
        rig.Clients.RemoveAt(1);
        rig.Run(5);
        AssertInt(rig.Server.Sessions.Count).IsEqual(1);
        AssertInt(rig.Server.Worlds.Count).IsEqual(1);
    }
}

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

        public void ToPortal(int i) => Warp(i, S(i).Room!.Portal!.Pos + new Vector2(0, RoomSim.PortalHalf.Y - 10));

        public void Use(int i)
        {
            Held[i] = Btn.Interact;
            Run(10);
            Held[i] = Btn.None;
            Run(20);
        }

        public void PowerAll()
        {
            for (int i = 0; i < Clients.Count; i++) Server.PowerOn(S(i).World);
        }

        public void Through(int i)
        {
            ToPortal(i);
            Use(i);
        }

        public PortalState State(int i) => (PortalState)S(i).Room!.Portal!.Sub;

        public void Kill(int i)
        {
            S(i).Ent.Invuln = 0;
            S(i).Room!.Hurt(S(i).Ent, 9999, DamageType.Blast, null, Vector2.Zero);
            Run(90);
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
    public void PortalsJoinTwoWorldsAndKeepATally()
    {
        var rig = new Rig(2);
        rig.PowerAll();
        rig.Through(0);
        AssertInt(rig.Clients[0].Room!.World).IsEqual(rig.S(1).Home);
        AssertObject(rig.S(0).Room).IsEqual(rig.S(1).Room!);
        AssertBool(rig.Clients[1].Toasts.Any(t => t.Contains("TALLY"))).IsTrue();
        foreach (GameClient c in rig.Clients)
            AssertInt(c.Room!.Ghosts.Values.Single(g => g.Kind == EntKind.Portal).A).IsEqual(1);
        AssertInt(rig.Clients[1].Room!.Ghosts.Values.Count(g => g.Kind == EntKind.Player)).IsEqual(2);
        rig.Through(0);
        AssertInt(rig.Clients[0].Room!.World).IsEqual(rig.S(0).Home);
        AssertInt(rig.S(1).World.Tally.Values.Sum()).IsEqual(2);
    }

    [TestCase]
    public void PortalsStayDeadUntilBothGeneratorsRun()
    {
        var rig = new Rig(2);
        for (int i = 0; i < 2; i++)
        {
            AssertThat(rig.State(0)).IsEqual(i == 0 ? PortalState.Off : PortalState.Searching);
            rig.Through(0);
            AssertInt(rig.S(0).World.Id).IsEqual(rig.S(0).Home);

            Session s = rig.S(i);
            WorldMap map = s.World.Map;
            rig.Server.Place(s, s.World, map.Rooms.First(r => r.Kind == RoomKind.Generator).Id, null);
            rig.Warp(i, s.Room!.Ents.First(e => e.Kind == EntKind.Generator).Pos);
            rig.Use(i);
            AssertBool(s.World.Powered).IsTrue();
            rig.Server.Place(s, s.World, map.Start.Id, null);
            rig.Run(5);
        }
        AssertThat(rig.State(0)).IsEqual(PortalState.Open);
        rig.Warp(0, new Vector2(400, 200));
        rig.Use(0);
        AssertInt(rig.S(0).World.Id).IsEqual(rig.S(0).Home);
        rig.Through(0);
        AssertInt(rig.S(0).World.Id).IsEqual(rig.S(1).Home);
    }

    [TestCase]
    public void TheCoreDoorNeedsTheGeneratorAndTheShell()
    {
        for (ulong seed = 1; seed < 5; seed++)
        {
            var rig = new Rig(1, cfg: new ServerConfig { Seed = seed, RespawnSeconds = 0.5f });
            Session s = rig.S(0);
            WorldMap map = s.World.Map;
            RoomNode core = map.Rooms.Single(r => r.Kind == RoomKind.Core);
            RoomNode hall = map.Rooms[core.Exits.Single().Neighbor];
            Exit door = hall.Exits.Single(e => e.Neighbor == core.Id);
            var (x, y) = RoomBuilder.DoorTile(hall, door);
            int Walk()
            {
                rig.Server.Place(s, s.World, hall.Id, new Vector2(x * 8 + (door.Side == Side.Left ? 56 : -56), (y + 1) * 8 - 10));
                s.Room!.Ents.RemoveAll(e => e is CreatureEnt);
                rig.Held[0] = door.Side == Side.Left ? Btn.Left : Btn.Right;
                rig.Run(60);
                rig.Held[0] = Btn.None;
                rig.Run(5);
                AssertInt(rig.Clients[0].Room!.Id).IsEqual(s.Room!.Node.Id);
                return s.Room.Node.Id;
            }
            if (seed % 2 == 0) rig.PowerAll();
            else s.Ent.Give(PickupKind.Ability, (int)Ability.ThermalShell);
            AssertInt(Walk()).IsEqual(hall.Id);
            rig.PowerAll();
            s.Ent.Give(PickupKind.Ability, (int)Ability.ThermalShell);
            s.InvDirty = true;
            rig.Run(5);
            AssertInt(Walk()).IsEqual(core.Id);
            rig.Kill(0);
            AssertInt(s.World.Id).IsNotEqual(1);
            AssertBool(PlayerMove.Has(rig.Clients[0].Abilities, Ability.CorePower)).IsFalse();
        }
    }

    [TestCase]
    public void AThirdWorldWaitsUntilAPortalIsFree()
    {
        var rig = new Rig(3);
        rig.PowerAll();
        AssertThat(rig.State(0)).IsEqual(PortalState.Open);
        AssertThat(rig.State(1)).IsEqual(PortalState.Open);
        AssertThat(rig.State(2)).IsEqual(PortalState.Searching);
        rig.Kill(1);
        AssertThat(rig.State(1)).IsEqual(PortalState.Off);
        AssertThat(rig.State(0)).IsEqual(PortalState.Open);
        rig.Through(0);
        AssertInt(rig.S(0).World.Id).IsEqual(rig.S(2).Home);
    }

    /// Player 0 goes through two worlds whose owners then die: both must survive until they are home again.
    [TestCase]
    public void ALongWayHomeStaysOpen()
    {
        var rig = new Rig(3);
        int[] homes = { rig.S(0).Home, rig.S(1).Home, rig.S(2).Home };
        rig.PowerAll();
        rig.Through(0);
        int Deep(int i)
        {
            Session s = rig.S(i);
            WorldMap map = rig.Server.Worlds[homes[i]].Map;
            int id = map.Rooms.First(r => r.Kind == RoomKind.Portal && r.Ring == 1).Id;
            rig.Server.Place(s, rig.Server.Worlds[homes[i]], id, null);
            return id;
        }
        int one = Deep(1);
        Deep(2);
        rig.Server.Place(rig.S(0), rig.Server.Worlds[homes[1]], one, null);
        rig.Run(5);
        rig.Through(0);
        AssertInt(rig.S(0).World.Id).IsEqual(homes[2]);
        rig.Kill(1);
        rig.Kill(2);
        rig.Through(0);
        AssertInt(rig.S(0).World.Id).IsEqual(homes[1]);
        rig.Server.Place(rig.S(0), rig.S(0).World, rig.S(0).World.Map.Start.Id, null);
        rig.Run(5);
        rig.Through(0);
        AssertInt(rig.S(0).World.Id).IsEqual(homes[0]);
        AssertInt(rig.Server.Worlds.Count).IsEqual(3);
        AssertBool(rig.Server.Worlds.ContainsKey(homes[1]) || rig.Server.Worlds.ContainsKey(homes[2])).IsFalse();
    }

    [TestCase]
    public void WalkingThroughADoorBuildsTheNextRoomAndUpdatesTheMap()
    {
        var rig = new Rig(1);
        RoomSim room = rig.S(0).Room!;
        Exit e = room.Node.Exits.First(x => x.Gate == Ability.None && !x.Secret);
        var (x, y) = RoomBuilder.DoorTile(room.Node, e);
        AssertInt(rig.S(0).World.Rooms.Count).IsEqual(1);
        rig.Warp(0, new Vector2(x * 8 + 8, y * 8 - 4));
        rig.Held[0] = e.Side switch { Side.Left => Btn.Left, Side.Right => Btn.Right, Side.Up => Btn.Up, _ => Btn.Down };
        rig.Run(40);
        AssertInt(rig.S(0).Room!.Node.Id).IsEqual(e.Neighbor);
        AssertInt(rig.S(0).World.Rooms.Count).IsEqual(2);
        AssertInt(rig.Clients[0].Room!.Id).IsEqual(e.Neighbor);
        AssertInt(rig.Clients[0].Maps[rig.S(0).Home].Values.Count).IsEqual(2);
    }

    [TestCase]
    public void TheMapShowsOnlyVisitedRoomsAndHidesSecretDoors()
    {
        int found = 0;
        for (ulong seed = 0; seed < 12 && found < 3; seed++)
        {
            var rig = new Rig(1, cfg: new ServerConfig { Seed = seed });
            Session s = rig.S(0);
            WorldMap map = s.World.Map;
            AssertInt(rig.Clients[0].Maps[s.Home].Count).IsEqual(1);
            AssertInt(rig.Clients[0].Maps[s.Home][0].Exits.Length).IsEqual(map.Start.Exits.Count(e => !e.Secret));
            RoomNode? room = map.Rooms.Find(r => r.Exits.Any(e => e.Secret) && r.Kind == RoomKind.Normal);
            if (room == null) continue;
            found++;
            Exit door = room.Exits.First(e => e.Secret);
            var (x, y) = RoomBuilder.DoorTile(room, door);
            int step = door.Side == Side.Left ? 1 : -1;
            rig.Server.Place(s, s.World, room.Id, new Vector2(x * 8 + 8 + step * 16, (y + 1) * 8 - 10));
            s.Room!.Ents.RemoveAll(e => e is CreatureEnt);
            rig.Held[0] = door.Side == Side.Left ? Btn.Left : Btn.Right;
            rig.Run(60);
            AssertInt(s.Room!.Node.Id).OverrideFailureMessage("walked through a secret wall").IsEqual(room.Id);
            int shown = rig.Clients[0].Maps[s.Home][room.Id].Exits.Length;
            AssertInt(shown).IsLess(room.Exits.Count);
            for (int k = 0; k < 2; k++)
                for (int dy = 0; dy < RoomBuilder.DoorH; dy++) s.Room.Grid.Damage(door.Side == Side.Left ? k : s.Room.Grid.W - 1 - k, y - dy, 100);
            rig.Run(60);
            AssertInt(s.Room.Node.Id).IsEqual(door.Neighbor);
            AssertInt(rig.Clients[0].Maps[s.Home].Count).IsEqual(3);
            AssertInt(rig.Clients[0].Maps[s.Home][room.Id].Exits.Length).IsGreater(shown);
        }
        AssertInt(found).IsEqual(3);
    }

    [TestCase]
    public void EveryItemCanBeSpawnedButOnlyWithCheatsOn()
    {
        var off = new Rig(1);
        off.Clients[0].Spawn(PickupKind.Weapon, (int)WeaponType.Laser);
        off.Run(5);
        AssertInt(off.S(0).Ent.Bag.Items.Count).IsEqual(1);
        AssertBool(off.Clients[0].Toasts.Exists(t => t.Contains("CHEATS ARE OFF"))).IsTrue();

        var on = new Rig(1, cfg: new ServerConfig { Seed = 9, Cheats = true });
        foreach (var (kind, sub) in ItemInfo.All)
        {
            Session s = on.S(0);
            s.Ent.Bag.Items.Clear();
            on.Clients[0].Spawn(kind, sub);
            on.Run(3);
            AssertBool(s.Ent.Bag.Carries(kind, sub)).OverrideFailureMessage($"{kind} {sub}").IsTrue();
        }
        on.S(0).Ent.Bag.Items.Clear();
        on.Clients[0].Spawn(PickupKind.Weapon, 0);
        on.Clients[0].Spawn(PickupKind.Weapon, 250);
        on.Clients[0].Spawn((PickupKind)77, 1);
        on.Run(5);
        AssertInt(on.S(0).Ent.Bag.Items.Count).IsEqual(0);
    }

    [TestCase]
    public void InventoryMovesGoThroughTheServer()
    {
        var rig = new Rig(1);
        GameClient c = rig.Clients[0];
        rig.S(0).Ent.Give(PickupKind.Module, (int)Module.Servo);
        rig.S(0).InvDirty = true;
        rig.Run(5);
        Item servo = c.Bag.Items.Find(i => i.Kind == PickupKind.Module)!;
        c.MoveItem(servo.Id, Zone.Pack, 2, 3, 1);
        rig.Run(5);
        servo = c.Bag.Find(servo.Id)!;
        AssertThat((servo.Zone, servo.X, servo.Y, servo.Rot)).IsEqual((Zone.Pack, 2, 3, 1));
        c.MoveItem(servo.Id, Zone.Hands, 0, 0, 0);
        c.MoveItem(200, Zone.Pack, 0, 0, 0);
        c.MoveItem(servo.Id, (Zone)9, 0, 0, 0);
        rig.Run(5);
        AssertThat(c.Bag.Find(servo.Id)!.Zone).IsEqual(Zone.Pack);
        c.Discard(servo.Id);
        rig.Run(5);
        AssertObject(c.Bag.Find(servo.Id)).IsNull();
    }

    /// Uses every open door of many rooms with real physics, climbing the whole ladder for upward and downward exits.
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
                Exit e = room.Node.Exits.Where(x => x.Gate == Ability.None && !x.Secret).OrderBy(x => tried[(int)x.Side]).ThenByDescending(x => x.Neighbor).First();
                tried[(int)e.Side]++;
                var (x, y) = RoomBuilder.DoorTile(room.Node, e);
                for (int i = 0; i < 80 && room.Grid.At(x + 1, y).Mat == Mat.Ladder; i++) y += e.Side == Side.Up ? 1 : -1;
                if (e.Side == Side.Up) y--;
                rig.Warp(0, new Vector2(e.Side is Side.Up or Side.Down ? x * 8 + 16 : x * 8 + 8, (y + 1) * 8 - 10));
                rig.Run(5);
                for (int i = 0; i < 90 && s.Room == room; i++)
                {
                    rig.Held[0] = e.Side switch { Side.Left => Btn.Left, Side.Right => Btn.Right, Side.Up => Btn.Up, _ => Btn.Down };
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
    public void OneDropThroughAHatchLandsInTheRoomBelow()
    {
        int tried = 0;
        for (ulong seed = 0; seed < 30; seed++)
        {
            var rig = new Rig(1, cfg: new ServerConfig { Seed = seed });
            Session s = rig.S(0);
            RoomSim room = s.Room!;
            Exit? e = room.Node.Exits.Find(x => x.Side == Side.Down);
            if (e == null) continue;
            tried++;
            var (x, y) = RoomBuilder.DoorTile(room.Node, e);
            for (int i = 0; i < 80 && room.Grid.At(x + 1, y).Mat == Mat.Ladder; i++) y--;
            rig.Warp(0, new Vector2(x * 8 + 16, (y + 1) * 8 - 10));
            rig.Run(5);
            AssertBool(s.Ent.M.Ground).IsTrue();
            rig.Held[0] = Btn.Down | Btn.Jump;
            rig.Run(4);
            rig.Held[0] = Btn.None;
            rig.Run(50);
            AssertInt(s.Room!.Node.Id).OverrideFailureMessage($"seed {seed}: caught at the hatch").IsEqual(e.Neighbor);
        }
        AssertInt(tried).IsGreater(3);
    }

    [TestCase]
    public void DeathStartsOverInANewWorld()
    {
        var rig = new Rig(2);
        rig.PowerAll();
        rig.Through(0);
        PlayerEnt a = rig.S(0).Ent, b = rig.S(1).Ent;
        a.Invuln = b.Invuln = 0;
        a.Give(PickupKind.Ability, (int)Ability.PhaseDash);
        a.Kills = 3;
        int lost = rig.S(0).Home;
        a.Give(PickupKind.Weapon, (int)WeaponType.Saber);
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
        AssertInt(rig.Clients[0].Bag.Items.Count).IsEqual(1);
        AssertInt(rig.S(0).Ent.Kills).IsEqual(0);
        AssertInt(rig.Clients[0].Maps.Count).IsEqual(1);
    }

    [TestCase]
    public void AVisitorKeepsAnAbandonedWorldAliveAndCanGoHome()
    {
        var rig = new Rig(2);
        int lost = rig.S(1).Home;
        rig.PowerAll();
        rig.Through(0);
        rig.S(1).Ent.Invuln = 0;
        rig.S(1).Room!.Hurt(rig.S(1).Ent, 999, DamageType.Fire, null, Vector2.Zero);
        rig.Run(90);
        AssertInt(rig.S(0).World.Id).IsEqual(lost);
        AssertInt(rig.S(1).Home).IsNotEqual(lost);
        AssertBool(rig.Server.IsWorldOwner(rig.S(0).Room!, rig.S(0).Ent)).IsFalse();
        rig.Through(0);
        AssertInt(rig.S(0).World.Id).IsEqual(rig.S(0).Home);
        AssertBool(rig.Server.Worlds.ContainsKey(lost)).IsFalse();
    }

    [TestCase]
    public void TerrainChangesReachEveryoneInTheRoom()
    {
        var rig = new Rig(2);
        rig.PowerAll();
        rig.Through(0);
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

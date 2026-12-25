using Bounty.Core;
using Bounty.Core.World;
using GdUnit4;
using static GdUnit4.Assertions;

namespace Bounty.Tests;

[TestSuite]
public class WorldTest
{
    static readonly WorldMap[] Maps = ParallelEnumerable.Range(0, 1500).AsOrdered().WithDegreeOfParallelism(6).Select(i => new WorldMap((ulong)i)).ToArray();

    sealed record Run(bool Won, int Rooms, int PortalReturns, List<Ability> Order);

    /// Explores in random order like a player would, only opening gates with abilities already found. The core also needs
    /// the generator room to have been visited.
    static Run Explore(WorldMap map, ulong seed, Ability forbidden = Ability.None)
    {
        var rng = new Rng(seed);
        var have = new HashSet<Ability> { Ability.None };
        var order = new List<Ability>();
        var visited = new HashSet<int> { map.Start.Id };
        int returns = 0;
        for (int step = 0; step < 2000; step++)
        {
            var frontier = visited.SelectMany(id => map.Rooms[id].Exits.Where(e => have.Contains(e.Gate) && !visited.Contains(e.Neighbor)
                    && (map.Rooms[e.Neighbor].Kind != RoomKind.Core || have.Contains(Ability.CorePower)))
                .Select(e => (From: id, Exit: e))).ToList();
            if (frontier.Count == 0) return new Run(false, visited.Count, returns, order);
            var (from, exit) = rng.Pick(frontier);
            RoomNode to = map.Rooms[exit.Neighbor];
            if (to.Ring > map.Rooms[from].Ring)
            {
                AssertThat(map.Rooms[from].Kind).IsEqual(RoomKind.Portal);
                returns++;
            }
            visited.Add(to.Id);
            if (to.Kind == RoomKind.Generator && forbidden != Ability.CorePower) have.Add(Ability.CorePower);
            if (to.Reward != Ability.None && to.Reward != forbidden)
            {
                have.Add(to.Reward);
                order.Add(to.Reward);
            }
            if (to.Kind == RoomKind.Core) return new Run(true, visited.Count, returns, order);
        }
        return new Run(false, visited.Count, returns, order);
    }

    [TestCase]
    public void AnyBiomeCanBeTheStartAndAppearInAnyRing()
    {
        int all = Enum.GetValues<Theme>().Length;
        AssertInt(Maps.Select(m => m.Start.Theme).Distinct().Count()).IsEqual(all);
        for (int ring = 0; ring < WorldMap.RingCount; ring++)
            AssertInt(Maps.SelectMany(m => m.Rooms).Where(r => r.Ring == ring && r.Kind == RoomKind.Normal).Select(r => r.Theme).Distinct().Count()).IsEqual(all);
    }

    [TestCase]
    public void EveryWorldCanBeWon()
    {
        for (ulong seed = 0; seed < 1500; seed++)
        {
            Run run = Explore(Maps[seed], seed * 31);
            AssertBool(run.Won).OverrideFailureMessage($"seed {seed} stuck after {run.Rooms} rooms").IsTrue();
            AssertInt(run.PortalReturns).IsEqual(3);
        }
    }

    [TestCase]
    public void TheGeneratorIsAlwaysReachableFromTheStart()
    {
        for (ulong seed = 0; seed < 1000; seed++)
        {
            var map = Maps[seed];
            var open = new List<int> { map.Start.Id };
            for (int i = 0; i < open.Count; i++)
            {
                open.AddRange(map.Rooms[open[i]].Exits.Where(e => e.Gate == Ability.None && !open.Contains(e.Neighbor)).Select(e => e.Neighbor).Distinct().ToList());
            }
            AssertInt(open.Count(id => map.Rooms[id].Kind == RoomKind.Generator)).OverrideFailureMessage($"seed {seed}").IsEqual(1);
        }
    }

    [TestCase]
    public void NoAbilityCanBeSkipped()
    {
        for (ulong seed = 0; seed < 300; seed++)
            foreach (Ability a in Enum.GetValues<Ability>().Where(a => a != Ability.None))
                AssertBool(Explore(Maps[seed], seed, a).Won).IsFalse();
    }

    [TestCase]
    public void WorldsAreLargeAndHaveLocksAndSecrets()
    {
        int rooms = 0, locks = 0, secrets = 0;
        for (ulong seed = 0; seed < 40; seed++)
        {
            var map = Maps[seed];
            rooms += map.Rooms.Count;
            locks += map.Rooms.Sum(r => r.Exits.Count(e => e.Gate >= Ability.RedKey)) / 2;
            secrets += map.Rooms.Sum(r => r.Exits.Count(e => e.Secret)) / 2;
            AssertInt(map.Rooms.Count(r => r.Kind == RoomKind.Portal)).IsEqual(3);
            AssertBool(map.Rooms.Where(r => r.Kind == RoomKind.Vault).All(r => r.Exits.All(e => e.Gate == WorldMap.KeyOf(r.Ring)))).IsTrue();
        }
        Console.WriteLine($"average rooms {rooms / 40f}, locked doors {locks / 40f}, secrets {secrets / 40f}");
        AssertInt(rooms / 40).IsBetween(WorldMap.MinRooms, WorldMap.MaxRooms);
        AssertInt(locks / 40).IsGreater(3);
        AssertInt(secrets).IsGreater(40);
    }

    [TestCase]
    public void TheCoreAndTheGeneratorAreLongWalksInDifferentDirections()
    {
        for (ulong seed = 0; seed < 300; seed++)
        {
            var map = Maps[seed];
            var core = map.Route(map.Start.Id, map.Rooms.Single(r => r.Kind == RoomKind.Core).Id);
            var gen = map.Route(map.Start.Id, map.Rooms.Single(r => r.Kind == RoomKind.Generator).Id);
            string where = $"seed {seed}: core {core.Count - 1}, generator {gen.Count - 1}, rooms {map.Rooms.Count}, heading {map.Heading():F2}";
            foreach (int hops in new[] { core.Count - 1, gen.Count - 1 })
                AssertInt(hops).OverrideFailureMessage(where).IsBetween(WorldMap.MinRoute, WorldMap.MaxRoute);
            AssertInt(map.Rooms.Count).OverrideFailureMessage(where).IsBetween(WorldMap.MinRooms, WorldMap.MaxRooms);
            AssertInt(core.Intersect(gen).Count()).OverrideFailureMessage(where).IsLessEqual(WorldMap.MaxShared);
            AssertFloat(map.Heading()).OverrideFailureMessage(where).IsLessEqual(WorldMap.MaxHeading);
            AssertInt(map.Loops).OverrideFailureMessage(where).IsGreaterEqual(WorldMap.MinLoops);
        }
    }

    [TestCase]
    public void DoorsAgreeOnBothSides()
    {
        for (ulong seed = 0; seed < 200; seed++)
        {
            var map = Maps[seed];
            Explore(map, seed);
            foreach (RoomNode n in map.Rooms)
            foreach (Exit e in n.Exits)
                AssertBool(map.Rooms[e.Neighbor].Exits.Any(o => o.Neighbor == n.Id && o.Side == WorldMap.Opposite(e.Side) && o.Gate == e.Gate)).IsTrue();
        }
    }

    [TestCase(0, 8)]
    [TestCase(8, 16)]
    [TestCase(16, 24)]
    public void EveryDoorAndPrizeIsReachableWithoutUpgrades(int from, int to)
    {
        for (int seed = from; seed < to; seed++)
        {
            var map = Maps[seed];
            Explore(map, (ulong)seed);
            foreach (RoomNode n in map.Rooms)
            {
                RoomLayout l = RoomBuilder.Build(map, n);
                foreach (Exit e in n.Exits.Where(e => e.Secret)) RoomBuilder.SetPlug(l.Grid, n, e, Mat.Empty);
                string where = $"seed {seed} room {n.Id} {n.Kind} {n.Theme} {n.CW}x{n.CH}";
                AssertBool(RoomBuilder.DoorsConnected(n, l)).OverrideFailureMessage($"{where}: doors cut off\n" + Picture(n, l)).IsTrue();
                var (x, y) = RoomBuilder.DoorTile(n, n.Exits[0]);
                bool[] seen = Reachability.Flood(l.Grid, x, y);
                foreach (Spawn s in l.Spawns.Where(s => s.Kind is SpawnKind.Ability or SpawnKind.Weapon or SpawnKind.Portal or SpawnKind.Module or SpawnKind.Generator))
                {
                    int tx = (int)(s.Pos.X / 8), ty = (int)(s.Pos.Y / 8) - 1;
                    AssertBool(seen[l.Grid.Idx(tx, ty)] || seen[l.Grid.Idx(tx - 1, ty)])
                        .OverrideFailureMessage($"{where}: {s.Kind} at {tx},{ty} unreachable").IsTrue();
                }
            }
        }
    }

    static string Picture(RoomNode n, RoomLayout l)
    {
        var (x0, y0) = RoomBuilder.DoorTile(n, n.Exits[0]);
        bool[] seen = Reachability.Flood(l.Grid, x0, y0);
        return string.Join('\n', Enumerable.Range(0, l.Grid.H).Select(y => string.Concat(Enumerable.Range(0, l.Grid.W).Select(x =>
        {
            Cell c = l.Grid.At(x, y);
            return c.Mat == Mat.Ladder ? 'H' : c.Mat != Mat.Empty ? '#' : c.Fluid == Fluid.Lava ? 'v' : seen[l.Grid.Idx(x, y)] ? '.' : c.Fluid == Fluid.Water ? 'w' : ' ';
        }))));
    }
}

using Bounty.Core;
using Bounty.Core.World;
using GdUnit4;
using static GdUnit4.Assertions;

namespace Bounty.Tests;

[TestSuite]
public class WorldTest
{
    sealed record Run(bool Won, int Rooms, int PortalReturns, List<Ability> Order);

    /// Explores in random order like a player would, only opening gates with abilities already found.
    static Run Explore(WorldMap map, ulong seed, Ability forbidden = Ability.None)
    {
        var rng = new Rng(seed);
        var have = new HashSet<Ability> { Ability.None };
        var order = new List<Ability>();
        var visited = new HashSet<int> { map.Start.Id };
        int returns = 0;
        for (int step = 0; step < 2000; step++)
        {
            var frontier = visited.SelectMany(id => map.Rooms[id].Exits.Where(e => have.Contains(e.Gate) && !visited.Contains(e.Neighbor))
                .Select(e => (From: id, Exit: e))).ToList();
            if (frontier.Count == 0) return new Run(false, visited.Count, returns, order);
            var (from, exit) = rng.Pick(frontier);
            RoomNode to = map.Rooms[exit.Neighbor];
            if (to.Ring > map.Rooms[from].Ring)
            {
                AssertThat(map.Rooms[from].Kind).IsEqual(RoomKind.Portal);
                returns++;
            }
            map.Realize(to.Id);
            visited.Add(to.Id);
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
    public void EveryWorldCanBeWon()
    {
        for (ulong seed = 0; seed < 1500; seed++)
        {
            Run run = Explore(new WorldMap(seed), seed * 31);
            AssertBool(run.Won).OverrideFailureMessage($"seed {seed} stuck after {run.Rooms} rooms").IsTrue();
            AssertInt(run.PortalReturns).IsEqual(3);
        }
    }

    [TestCase]
    public void NoAbilityCanBeSkipped()
    {
        for (ulong seed = 0; seed < 300; seed++)
            foreach (Ability a in new[] { Ability.PhaseDash, Ability.GravBoots, Ability.ThermalShell })
                AssertBool(Explore(new WorldMap(seed), seed, a).Won).IsFalse();
    }

    [TestCase]
    public void WorldGrowsOnlyAsItIsExplored()
    {
        var map = new WorldMap(5);
        int before = map.Rooms.Count;
        AssertInt(before).IsLess(7);
        map.Realize(map.Start.Exits.First(e => e.Gate == Ability.None).Neighbor);
        AssertInt(map.Rooms.Count).IsGreater(before);
    }

    [TestCase]
    public void DoorsAgreeOnBothSides()
    {
        for (ulong seed = 0; seed < 200; seed++)
        {
            var map = new WorldMap(seed);
            Explore(map, seed);
            foreach (RoomNode n in map.Rooms.Where(r => r.Realized))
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
            var map = new WorldMap((ulong)seed);
            Explore(map, (ulong)seed);
            foreach (RoomNode n in map.Rooms.Where(r => r.Realized))
            {
                RoomLayout l = RoomBuilder.Build(map, n);
                string where = $"seed {seed} room {n.Id} {n.Kind} {n.Theme} {n.CW}x{n.CH}";
                AssertBool(RoomBuilder.DoorsConnected(n, l)).OverrideFailureMessage($"{where}: doors cut off").IsTrue();
                var (x, y) = RoomBuilder.DoorTile(n, n.Exits[0]);
                bool[] seen = Reachability.Flood(l.Grid, x, y);
                foreach (Spawn s in l.Spawns.Where(s => s.Kind is SpawnKind.Ability or SpawnKind.Weapon or SpawnKind.Portal or SpawnKind.Module))
                {
                    int tx = (int)(s.Pos.X / 8), ty = (int)(s.Pos.Y / 8) - 1;
                    AssertBool(seen[l.Grid.Idx(tx, ty)] || seen[l.Grid.Idx(tx - 1, ty)])
                        .OverrideFailureMessage($"{where}: {s.Kind} at {tx},{ty} unreachable").IsTrue();
                }
            }
        }
    }
}

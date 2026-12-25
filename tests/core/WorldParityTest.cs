using System.Runtime.InteropServices;
using Bounty.Core.Native;
using Bounty.Core.World;
using GdUnit4;
using static GdUnit4.Assertions;

namespace Bounty.Tests;

/// Generates the same worlds in C# and in Zig and compares every number in them.
[TestSuite]
public class WorldParityTest
{
    static uint Bits(float f) => BitConverter.SingleToUInt32Bits(f);

    static List<uint> Graph(WorldMap map)
    {
        var w = new List<uint> { (uint)map.Drafts };
        void I(params int[] v) { foreach (int i in v) w.Add((uint)i); }
        for (int ring = 0; ring < WorldMap.RingCount; ring++)
        {
            var (portal, vault, key) = map.Targets(ring)!.Value;
            I(portal.X, portal.Y, vault.X, vault.Y, key.X, key.Y);
        }
        foreach (RoomNode n in map.Rooms)
        {
            I(n.X, n.Y, n.CW, n.CH, n.Ring, (int)n.Kind, (int)n.Theme, (int)n.Reward, n.Exits.Count);
            foreach (Exit e in n.Exits) I((int)e.Side, e.CellX, e.CellY, e.Neighbor, (int)e.Gate, e.Secret ? 1 : 0);
        }
        return w;
    }

    static List<uint> Room(RoomLayout l)
    {
        var w = new List<uint>(MemoryMarshal.Cast<Cell, uint>(l.Grid.Cells).ToArray()) { (uint)l.Gates.Count };
        foreach (Gate g in l.Gates) w.AddRange(new[] { (uint)g.Ability, Bits(g.X0), Bits(g.Y0), Bits(g.X1), Bits(g.Y1) });
        w.Add((uint)l.Spawns.Count);
        foreach (Spawn s in l.Spawns) w.AddRange(new[] { (uint)s.Kind, s.Sub, s.Elite ? 1u : 0, Bits(s.Pos.X), Bits(s.Pos.Y) });
        w.Add(Bits(l.Hub.X));
        w.Add(Bits(l.Hub.Y));
        return w;
    }

    static void Same(List<uint> cs, ReadOnlySpan<uint> zig, string what)
    {
        ReadOnlySpan<uint> mine = CollectionsMarshal.AsSpan(cs);
        if (mine.SequenceEqual(zig)) return;
        int at = mine.CommonPrefixLength(zig);
        AssertBool(false).OverrideFailureMessage($"{what}: word {at} of {mine.Length}/{zig.Length} differs").IsTrue();
    }

    static void Worlds(int from, int count, bool rooms) => Parallel.For(from, from + count, new ParallelOptions { MaxDegreeOfParallelism = 6 }, seed =>
    {
        var map = new WorldMap((ulong)seed);
        using var zig = new ZigWorld((ulong)seed);
        Same(Graph(map), zig.Graph(), $"seed {seed}");
        if (!rooms) return;
        foreach (RoomNode n in map.Rooms) Same(Room(RoomBuilder.Build(map, n)), zig.Room(n.Id), $"seed {seed} room {n.Id} {n.Kind} {n.Theme} {n.CW}x{n.CH}");
    });

    [TestCase]
    public void GraphsAreTheSame() => Worlds(1000, 1000, false);

    [TestCase]
    public void RoomsAreTheSame() => Worlds(0, 40, true);
}

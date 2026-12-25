using System.Numerics;
using System.Runtime.InteropServices;
using Bounty.Core.Native;
using Bounty.Core.Sim;
using Bounty.Core.World;
using GdUnit4;
using static GdUnit4.Assertions;

namespace Bounty.Tests;

/// Checks that C# and sim/ agree across the C ABI.
[TestSuite]
public class SimLibTest
{
    const int W = 64, H = 36;

    [TestCase]
    public void MaterialTablesAgree()
    {
        foreach (Mat m in Enum.GetValues<Mat>()) AssertThat(SimLib.Flags(m)).IsEqual(Mats.Info(m).Flags);
    }

    /// The same script and hash as sim/src/golden_test.zig.
    [TestCase]
    public void ScriptedMovementMatchesTheRecordedHash()
    {
        ulong hash = 0xcbf29ce484222325;
        for (uint seed = 1; seed <= 40; seed++)
        {
            uint lcg = seed;
            uint Below(uint n)
            {
                lcg = lcg * 1664525 + 1013904223;
                return (lcg >> 16) % n;
            }

            var g = new TileGrid(W, H);
            for (int i = 0; i < 240; i++)
            {
                int x = (int)Below(W), y = (int)Below(H), len = 1 + (int)Below(8);
                var mat = (Mat)Below(14);
                bool wet = Below(4) == 0;
                for (int k = 0; k < len; k++)
                {
                    int cx = mat == Mat.Ladder ? x : Math.Min(W - 1, x + k), cy = mat == Mat.Ladder ? Math.Min(H - 1, y + k) : y;
                    g.Cells[g.Idx(cx, cy)] = wet ? new Cell { Fluid = Fluid.Water, Level = 8 } : new Cell { Mat = mat };
                }
            }
            var gates = new[] { new Gate(Ability.PhaseDash, 160, 0, 176, 200), new Gate(Ability.GravBoots, 320, 80, 336, 288) };
            int abilities = (int)Below(16);
            var s = new MoveState { Pos = new Vector2(256, 100) };
            uint buttons = 0;
            for (uint i = 0; i < 1500; i++)
            {
                if (Below(6) == 0) buttons = Below(64);
                PlayerMove.Step(ref s, new InputFrame { Seq = i, Buttons = (Btn)buttons }, g, gates, abilities);
                foreach (byte b in MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref s, 1))) hash = (hash ^ b) * 0x100000001b3;
            }
        }
        AssertThat(hash).IsEqual(2812092174928053696UL);
    }
}

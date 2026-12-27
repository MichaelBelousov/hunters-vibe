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
            var gates = new[] { new Gate(Ability.RedKey, 160, 0, 176, 200), new Gate(Ability.GreenKey, 320, 80, 336, 288) };
            int abilities = (int)(Below(1 << 13) << 3 | Below(8) | Below(1 << 10) << 16);
            var s = new MoveState { Pos = new Vector2(256, 100) };
            uint buttons = 0;
            for (uint i = 0; i < 1500; i++)
            {
                if (Below(6) == 0) buttons = Below(64);
                PlayerMove.Step(ref s, new InputFrame { Seq = i, Buttons = (Btn)buttons }, g, gates, abilities);
                foreach (byte b in MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref s, 1))) hash = (hash ^ b) * 0x100000001b3;
            }
        }
        AssertThat(hash).IsEqual(2558904383092795378UL);
    }

    [TestCase]
    public void EverythingInTheRulesHasAName()
    {
        AssertThat((SimLib.WeaponCount, SimLib.SpeciesCount, SimLib.RecipeCount)).IsEqual(((int)WeaponType.Count, (int)Species.Count, Recipe.All.Length));
        for (int i = 0; i < (int)WeaponType.Count; i++) AssertThat(WeaponInfo.Of((WeaponType)i).Name).IsNotEmpty();
        for (int i = 0; i < (int)Species.Count; i++) AssertThat(SpeciesInfo.Of((Species)i).Name).IsNotEmpty();
        foreach (var (kind, sub) in ItemInfo.All) AssertThat(SimLib.Traits(kind, sub) & ItemTraits.Exists).IsEqual(ItemTraits.Exists);
        AssertThat(SimLib.Traits(PickupKind.Module, (int)Module.Count)).IsEqual(ItemTraits.None);
        AssertThat(Mats.Has(Mat.Ice, MatFlags.Slippery) && !Mats.Has(Mat.Ladder, MatFlags.Solid)).IsTrue();
    }

    [TestCase]
    public void ShapesTurnClockwise()
    {
        var boots = new Item { Kind = PickupKind.Ability, Sub = (byte)Ability.RocketJump };
        AssertThat((boots.Shape(0).W, boots.Shape(0).H, boots.Shape(1).W, boots.Shape(1).H)).IsEqual(((byte)4, (byte)1, (byte)1, (byte)4));
        var loader = new Item { Kind = PickupKind.Module, Sub = (byte)Module.Loader };
        AssertThat((loader.Shape(0).Has(1, 1), loader.Shape(1).Has(0, 1), loader.Shape(1).Has(1, 1))).IsEqual((false, false, true));
        AssertThat((Inventory.Layouts, Inventory.Grid(Zone.Body).Has(0, 0), Inventory.Grid(Zone.Body).Has(2, 0))).IsEqual((5, false, true));
    }

    [TestCase]
    public void PreviewsOfMovesAndCraftsFollowTheRules()
    {
        Item Of(byte id, PickupKind kind, int sub, Zone zone, int x, int count = 1, float condition = 1) => new()
        {
            Id = id, Kind = kind, Sub = (byte)sub, Zone = zone, X = x, Count = count,
            Weapon = kind == PickupKind.Weapon ? new Weapon((WeaponType)sub, 1, condition) : null,
        };
        var bag = new Inventory();
        AssertThat(bag.CanCraft(1)).IsFalse();
        Item shotgun = Of(1, PickupKind.Weapon, (int)WeaponType.Shotgun, Zone.Hands, 0, 1, 0.5f);
        bag.Items.AddRange(new[] { shotgun, Of(2, PickupKind.Ingredient, (int)Ingredient.Chitin, Zone.Pouch, 0, 3) });
        AssertThat(bag.WouldMove(shotgun, Zone.Hands, 2, 0, 0)).IsTrue();
        AssertThat(bag.WouldMove(shotgun, Zone.Hands, 3, 0, 0)).IsFalse();
        AssertThat(bag.WouldMove(shotgun, Zone.Body, 2, 0, 0)).IsFalse();
        AssertThat(bag.WouldMove(shotgun, Zone.Pack, 9, 0, 0)).IsFalse();
        AssertThat(shotgun.X).IsEqual(0);
        AssertThat(bag.CanCraft(1)).IsFalse();
        bag.Items.Add(Of(3, PickupKind.Ingredient, (int)Ingredient.Circuit, Zone.Pouch, 0));
        AssertThat(bag.CanCraft(1)).IsTrue();
        bag.Layout = 1;
        AssertThat(bag.CanCraft(1)).IsFalse();
    }

    [TestCase]
    public void OnlyWhatIsNearCanBeUsed()
    {
        AssertThat(Interact.UseDistance(EntKind.Terminal, 0, new Vector2(100, 100), new Vector2(110, 100)) == 10f).IsTrue();
        AssertThat(Interact.UseDistance(EntKind.Terminal, 0, new Vector2(100, 100), new Vector2(130, 100)) == null).IsTrue();
        AssertThat(Interact.UseDistance(EntKind.Pickup, (byte)PickupKind.Medkit, Vector2.Zero, Vector2.Zero) == null).IsTrue();
    }
}

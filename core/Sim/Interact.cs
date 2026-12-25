using System.Numerics;

namespace Bounty.Core.Sim;

/// What the interface has to know about the rules to show prompts. The server decides.
public static class Interact
{
    public static readonly Vector2 PortalHalf = new(48, 72);

    public static bool IsUsable(EntKind k, byte sub) =>
        k is EntKind.Portal or EntKind.Terminal or EntKind.Generator || (k == EntKind.Pickup && (PickupKind)sub is PickupKind.Weapon or PickupKind.Ability);

    public static float UseDistance(EntKind k, Vector2 pos, Vector2 at) =>
        k == EntKind.Portal ? 20 + Vector2.Max(Vector2.Abs(at - pos) - PortalHalf, Vector2.Zero).Length()
        : MathF.Max(0, Vector2.Distance(pos, at) - (k == EntKind.Generator ? 14 : 0));

    public static bool CanCraft(Inventory bag, Recipe r)
    {
        foreach (var (item, n) in r.Cost)
            if (bag.Count(PickupKind.Ingredient, (int)item) < n) return false;
        return r.Out switch
        {
            RecipeOut.Repair => bag.Hand(0) is { Info.Life: > 0, Condition: < 0.99f },
            RecipeOut.UpgradeLeft => bag.Hand(0) is { Level: < 4 },
            RecipeOut.UpgradeRight => bag.Hand(1) is { Level: < 4 },
            _ => true,
        };
    }
}

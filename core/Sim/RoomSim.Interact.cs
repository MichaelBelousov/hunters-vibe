using System.Numerics;
using Bounty.Core.World;

namespace Bounty.Core.Sim;

public sealed partial class RoomSim
{
    public const float MedkitHeal = 45;
    public static readonly Vector2 PortalHalf = new(48, 72);

    public static bool IsUsable(EntKind k, byte sub) =>
        k is EntKind.Portal or EntKind.Terminal or EntKind.Generator || (k == EntKind.Pickup && (PickupKind)sub is PickupKind.Weapon or PickupKind.Ability);

    public static float UseDistance(EntKind k, Vector2 pos, Vector2 at) =>
        k == EntKind.Portal ? 20 + Vector2.Max(Vector2.Abs(at - pos) - PortalHalf, Vector2.Zero).Length()
        : MathF.Max(0, Vector2.Distance(pos, at) - (k == EntKind.Generator ? 14 : 0));

    /// Nearest thing the player could press interact on. Clients use the same rule to show prompts.
    public static Ent? Usable(IEnumerable<Ent> ents, PlayerEnt p)
    {
        Ent? best = null;
        float bd = 26;
        foreach (Ent e in ents)
        {
            if (e.Dead || !IsUsable(e.Kind, e.Sub)) continue;
            if (e is PickupEnt { What: PickupKind.Ability } k && p.Bag.Carries(k.What, k.Item)) continue;
            float d = UseDistance(e.Kind, e.Pos, p.Pos);
            if (d < bd) (best, bd) = (e, d);
        }
        return best;
    }

    /// Abilities and keycards on their pedestals stay there, so a visitor can never lock the owner out of progress.
    public void Take(PlayerEnt p, PickupEnt k)
    {
        int left = p.Give(k.What, k.Item, k.Count, k.Level, k.Condition);
        if (left == k.Count)
        {
            if (IsUsable(EntKind.Pickup, k.Sub)) _host.Notify(p, "NO ROOM IN YOUR PACK");
            return;
        }
        string name = ItemInfo.Name(k.What, k.Item);
        if (k.What == PickupKind.Ability)
        {
            bool idle = ItemInfo.IsGear(k.What, k.Item) && p.Bag.Worn(k.What, k.Item) == 0;
            _host.Notify(p, idle ? $"{name}: IN YOUR PACK. WEAR IT TO USE IT" : $"{name}: {AbilityInfo.Hint((Ability)k.Item)}");
            Emit(FxKind.Pulse, k.Pos, new Vector2(60, 0), 2);
        }
        else if (k.What != PickupKind.Ingredient) _host.Notify(p, name + (k.Level > 1 ? $" MK{k.Level}" : "") + (k.What == PickupKind.Weapon && p.Bag.Items[^1].Zone == Zone.Pack ? ": IN YOUR PACK. PRESS 1 TO SWAP" : ""));
        k.Count = left;
        k.Dead = left == 0 && !(k.What == PickupKind.Ability && k.Floating);
        if (k.What == PickupKind.Ability && k.Floating) k.Count = 1;
        _host.InventoryChanged(p);
    }

    public void PutDown(PlayerEnt p, Item i)
    {
        if (ItemInfo.IsBound(i.Kind, i.Sub) || !p.Bag.Items.Remove(i)) return;
        PickupEnt k = Drop(i.Kind, i.Sub, i.Count, p.Pos, false, i.Level);
        k.Vel = new Vector2(p.Left ? -90 : 90, -120);
        k.DroppedBy = p;
        k.Condition = i.Weapon?.Condition ?? 1;
        p.Refresh();
        _host.InventoryChanged(p);
    }

    /// Debug only: hands over a full stack of anything, on the floor if it does not fit.
    public void Conjure(PlayerEnt p, PickupKind kind, int sub)
    {
        if (kind == PickupKind.Ability && p.Bag.Carries(kind, sub)) return;
        int left = p.Give(kind, sub, ItemInfo.Stack(kind));
        if (left > 0) Drop(kind, sub, left, p.Pos);
        _host.InventoryChanged(p);
    }

    public void SelectLayout(PlayerEnt p, int layout)
    {
        if (!p.Bag.Select(layout)) _host.Notify(p, "NO ROOM IN YOUR PACK TO SWITCH LAYOUT");
        p.Refresh();
        _host.InventoryChanged(p);
    }

    public void ScrollLayout(PlayerEnt p, int dir)
    {
        int next = p.Bag.NextLayout(dir);
        if (next == p.Bag.Layout) _host.Notify(p, "NO OTHER LAYOUT. SET ONE UP IN THE INVENTORY");
        else SelectLayout(p, next);
    }

    public void UseItem(PlayerEnt p, Item? i)
    {
        if (i == null) return;
        if (i.Kind == PickupKind.Medkit)
        {
            if (p.Hp >= p.MaxHp || !p.Bag.Spend(i.Kind, i.Sub, 1)) return;
            p.Hp = MathF.Min(p.MaxHp, p.Hp + MedkitHeal);
            Emit(FxKind.Heal, p.Pos);
        }
        else p.Bag.Toggle(i);
        p.Refresh();
        _host.InventoryChanged(p);
    }

    public void AutoPickup(PlayerEnt p)
    {
        foreach (Ent e in Ents)
            if (e is PickupEnt { Dead: false, What: not (PickupKind.Weapon or PickupKind.Ability) } k && k.Age > 0.4f && k.DroppedBy != p && k.Overlaps(p.Pos, p.Half))
                Take(p, k);
    }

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

    public bool Craft(PlayerEnt p, Recipe r)
    {
        if (!CanCraft(p.Bag, r)) return false;
        foreach (var (item, n) in r.Cost) p.Bag.Spend(PickupKind.Ingredient, (int)item, n);
        switch (r.Out)
        {
            case RecipeOut.Repair: p.Left_!.Condition = MathF.Min(1, p.Left_.Condition + 0.6f); break;
            case RecipeOut.UpgradeLeft: p.Left_!.Level++; break;
            case RecipeOut.UpgradeRight: p.Right_!.Level++; break;
            default:
                var (kind, sub) = r.Out == RecipeOut.Heal ? (PickupKind.Medkit, 0) : (PickupKind.Module, (int)r.Module);
                if (p.Give(kind, sub) > 0) Drop(kind, sub, 1, p.Pos);
                break;
        }
        p.Refresh();
        _host.InventoryChanged(p);
        return true;
    }
}

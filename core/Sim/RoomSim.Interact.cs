using System.Numerics;
using Bounty.Core.World;

namespace Bounty.Core.Sim;

public sealed partial class RoomSim
{
    public const int MaxWeapons = 8;

    /// Nearest thing the player could press interact on. Clients use the same rule to show prompts.
    public static Ent? Usable(IEnumerable<Ent> ents, Vector2 at)
    {
        Ent? best = null;
        float bd = 26;
        foreach (Ent e in ents)
        {
            if (e.Dead || !(e.Kind is EntKind.Portal or EntKind.Terminal || e is PickupEnt { What: PickupKind.Weapon or PickupKind.Ability })) continue;
            float d = MathF.Max(0, Vector2.Distance(e.Pos, at) - (e.Kind == EntKind.Portal ? 14 : 0));
            if (d < bd) (best, bd) = (e, d);
        }
        return best;
    }

    public void Take(PlayerEnt p, PickupEnt k)
    {
        switch (k.What)
        {
            case PickupKind.Weapon:
                if (p.Weapons.Count >= MaxWeapons)
                {
                    _host.Notify(p, "ARSENAL FULL");
                    return;
                }
                p.Weapons.Add(new Weapon((WeaponType)k.Item, k.Level));
                int idx = p.Weapons.Count - 1;
                if (p.Weapons[idx].Info.Hands == 1 && p.R < 0) p.R = idx;
                _host.Notify(p, WeaponInfo.Of((WeaponType)k.Item).Name + (k.Level > 1 ? $" MK{k.Level}" : ""));
                break;
            case PickupKind.Ability:
                var a = (Ability)k.Item;
                p.Abilities |= 1 << (int)a;
                _host.Notify(p, $"{AbilityInfo.Name(a)}: {AbilityInfo.Hint(a)}");
                Emit(FxKind.Pulse, k.Pos, new Vector2(60, 0), 2);
                break;
            case PickupKind.Ingredient:
                p.Ingredients[k.Item] += k.Count;
                break;
            case PickupKind.Module:
                AddModule(p, (Module)k.Item);
                _host.Notify(p, $"MODULE: {((Module)k.Item).ToString().ToUpperInvariant()}");
                break;
            case PickupKind.Medkit:
                if (p.Hp >= p.MaxHp) return;
                p.Hp = MathF.Min(p.MaxHp, p.Hp + 35);
                Emit(FxKind.Heal, p.Pos);
                break;
        }
        k.Dead = true;
        _host.InventoryChanged(p);
    }

    public void AutoPickup(PlayerEnt p)
    {
        foreach (Ent e in Ents)
            if (e is PickupEnt { Dead: false, What: not (PickupKind.Weapon or PickupKind.Ability) } k && k.Age > 0.4f && k.Overlaps(p.Pos, p.Half))
                Take(p, k);
    }

    public static void AddModule(PlayerEnt p, Module m)
    {
        p.Modules[(int)m]++;
        if (m == Module.Vital) p.Hp += 20;
        p.MaxHp = 100 + 20 * p.Modules[(int)Module.Vital];
    }

    public static bool CanCraft(PlayerEnt p, Recipe r)
    {
        foreach (var (item, n) in r.Cost)
            if (p.Ingredients[(int)item] < n) return false;
        return r.Out switch
        {
            RecipeOut.UpgradeLeft => p.Left_ is { Level: < 4 },
            RecipeOut.UpgradeRight => p.Right_ is { Level: < 4 },
            RecipeOut.Heal => p.Hp < p.MaxHp,
            _ => true,
        };
    }

    public bool Craft(PlayerEnt p, Recipe r)
    {
        if (!CanCraft(p, r)) return false;
        foreach (var (item, n) in r.Cost) p.Ingredients[(int)item] -= n;
        switch (r.Out)
        {
            case RecipeOut.Heal:
                p.Hp = MathF.Min(p.MaxHp, p.Hp + 50);
                Emit(FxKind.Heal, p.Pos);
                break;
            case RecipeOut.UpgradeLeft: p.Left_!.Level++; break;
            case RecipeOut.UpgradeRight: p.Right_!.Level++; break;
            case RecipeOut.Module: AddModule(p, r.Module); break;
        }
        _host.InventoryChanged(p);
        return true;
    }
}

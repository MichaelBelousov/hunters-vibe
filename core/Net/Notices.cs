using Bounty.Core.Sim;
using Bounty.Core.World;

namespace Bounty.Core.Net;

/// Matches Notice.Kind_ in sim/src/entity.zig.
public enum NoticeKind : byte { NoRoom, TookAbility, TookIdleGear, Took, TookToPack, NoOtherLayout, NearlyBroken, Broke, BossAwake, BossOpen, BossEnraged, Gained, LockedIn, Unlocked }

/// Words for what the server only sends as numbers.
static class Notices
{
    public static string Text(NoticeKind kind, PickupKind item, int sub, int level)
    {
        string name = kind is NoticeKind.TookAbility or NoticeKind.TookIdleGear or NoticeKind.Took or NoticeKind.TookToPack or NoticeKind.NearlyBroken or NoticeKind.Broke
            ? ItemInfo.Name(item, sub) : "";
        string mark = level > 1 ? $" MK{level}" : "";
        return kind switch
        {
            NoticeKind.NoRoom => "NO ROOM IN YOUR PACK",
            NoticeKind.TookAbility => $"{name}{mark}: {AbilityInfo.Hint((Ability)sub)}",
            NoticeKind.TookIdleGear => $"{name}: IN YOUR PACK. WEAR IT TO USE IT",
            NoticeKind.Took => name + mark,
            NoticeKind.TookToPack => $"{name}{mark}: IN YOUR PACK. ALL LOADOUTS ARE FULL",
            NoticeKind.NoOtherLayout => "YOUR OTHER LOADOUTS ARE EMPTY",
            NoticeKind.NearlyBroken => $"{name} IS NEARLY BROKEN. REPAIR IT",
            NoticeKind.Broke => $"YOUR {name} BROKE",
            NoticeKind.BossAwake => "THE LEDGER IS AWAKE",
            NoticeKind.BossOpen => "SHUTTER DOWN: HIT THE CORE",
            NoticeKind.BossEnraged => "LEDGER: OVERDRAWN",
            NoticeKind.LockedIn => $"LOCKDOWN: DESTROY {level} SECURITY TERMINALS",
            NoticeKind.Unlocked => "LOCKDOWN OVER",
            _ => "",
        };
    }

    public static string Killer(bool someone, EntKind kind, int sub, string name) => !someone ? "THE PLANET" : kind switch
    {
        EntKind.Player => name.Length > 0 ? name : "A HUNTER",
        EntKind.Creature when (Species)sub == Species.Unoxcyte => "THE UNOXCYTE",
        EntKind.Creature => "A " + SpeciesInfo.Of((Species)sub).Name,
        EntKind.Boss => "THE LEDGER",
        _ => "THE PLANET",
    };
}

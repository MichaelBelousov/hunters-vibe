using System.Numerics;
using Bounty.Core.Native;

namespace Bounty.Core.Sim;

public static class Interact
{
    /// How far something is from a player who wants to use it, or null if it cannot be used from there.
    public static float? UseDistance(EntKind k, byte sub, Vector2 pos, Vector2 at) => SimLib.UseDistance(k, sub, pos, at) is >= 0 and var d ? d : null;
}

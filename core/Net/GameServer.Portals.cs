using Bounty.Core.Sim;
using Bounty.Core.World;

namespace Bounty.Core.Net;

/// Portals are joins between two worlds: each leads to exactly one other portal and back. A world's portals are dead until
/// its generator runs, then each pairs up with a free portal of the same ring in another powered world. A join lasts as
/// long as both worlds do.
public sealed partial class GameServer
{
    readonly Dictionary<(int World, int Room), (int World, int Room)> _joins = new();

    public (int World, int Room)? JoinOf(int world, int room) => _joins.TryGetValue((world, room), out var to) ? to : null;

    public void PowerOn(WorldInstance w)
    {
        if (w.Powered) return;
        w.Powered = true;
        foreach (int id in w.Rooms.Keys) ShowState(w, id);
        foreach (Session s in _sessions.Values.Where(s => s.World == w)) SetPower(s);
        if (OwnerOf(w) is { } owner) Toast(owner, "GENERATOR RUNNING. PORTALS AND CORE DOOR ARE LIVE");
        JoinPortals();
    }

    static void SetPower(Session s)
    {
        if (s.Ent.CorePower == s.World.Powered) return;
        s.Ent.CorePower = s.World.Powered;
        s.Ent.Refresh();
        s.InvDirty = true;
    }

    void ShowState(WorldInstance w, int roomId)
    {
        if (!w.Rooms.TryGetValue(roomId, out RoomSim? room)) return;
        foreach (PropEnt p in room.Ents.OfType<PropEnt>())
        {
            if (p.Kind == EntKind.Generator) p.Sub = (byte)(w.Powered ? 1 : 0);
            if (p.Kind != EntKind.Portal) continue;
            p.Sub = (byte)(_joins.ContainsKey((w.Id, roomId)) ? PortalState.Open : w.Powered ? PortalState.Searching : PortalState.Off);
            p.Tally = w.Tally.GetValueOrDefault(roomId);
        }
    }

    /// Pairs free portals, preferring worlds that share the fewest joins already.
    void JoinPortals()
    {
        var free = new List<(WorldInstance W, int Room, int Ring)>();
        foreach (WorldInstance w in _worlds.Values)
            if (w.Powered && OwnerOf(w) != null)
                foreach (var (id, room) in w.Rooms)
                    if (room.Node.Kind == RoomKind.Portal && !_joins.ContainsKey((w.Id, id))) free.Add((w, id, room.Node.Ring));
        for (int i = 0; i < free.Count; i++)
        {
            var a = free[i];
            if (_joins.ContainsKey((a.W.Id, a.Room))) continue;
            var others = free.Skip(i + 1).Where(o => o.W != a.W && o.Ring == a.Ring && !_joins.ContainsKey((o.W.Id, o.Room))).ToList();
            if (others.Count == 0) continue;
            var b = others.MinBy(o => _joins.Count(j => j.Key.World == a.W.Id && j.Value.World == o.W.Id));
            _joins[(a.W.Id, a.Room)] = (b.W.Id, b.Room);
            _joins[(b.W.Id, b.Room)] = (a.W.Id, a.Room);
            ShowState(a.W, a.Room);
            ShowState(b.W, b.Room);
            Announce(a.W, b.W, a.Ring);
            Announce(b.W, a.W, a.Ring);
        }
    }

    void Announce(WorldInstance w, WorldInstance other, int ring)
    {
        if (OwnerOf(w) is { } o) Toast(o, $"YOUR RING {ring + 1} PORTAL NOW JOINS {OwnerOf(other)!.Name}'S WORLD");
    }

    void UsePortal(Session s)
    {
        WorldInstance from = s.World;
        int room = s.Room!.Node.Id;
        if (JoinOf(from.Id, room) is not { } to)
        {
            Toast(s, from.Powered ? "NOTHING ON THE OTHER SIDE YET" : "NO POWER. FIND THE GENERATOR ROOM");
            return;
        }
        WorldInstance dest = _worlds[to.World];
        foreach (var (w, id) in new[] { (from, room), (dest, to.Room) })
        {
            w.Tally[id] = w.Tally.GetValueOrDefault(id) + 1;
            ShowState(w, id);
        }
        s.Room.Emit(FxKind.Teleport, s.Ent.Pos);
        Place(s, dest, to.Room, null);
        s.Room!.Emit(FxKind.Teleport, s.Ent.Pos);
        s.Ent.Invuln = 3;
        if (OwnerOf(dest) is { } owner && owner != s) Toast(owner, "A PORTAL TALLY IN YOUR WORLD JUST CHANGED");
        Prune();
    }

    /// Drops worlds nobody lives in, except those joined, however indirectly, to a world with a traveller in it: they may
    /// be that traveller's way home.
    void Prune()
    {
        var keep = _sessions.Values.Select(s => s.Home).ToHashSet();
        var walk = new Queue<int>(_sessions.Values.Where(s => s.World.Id != s.Home).Select(s => s.World.Id));
        var seen = new HashSet<int>();
        for (int i = 0; i < 100_000 && walk.TryDequeue(out int id); i++)
        {
            if (!seen.Add(id)) continue;
            foreach (var (a, b) in _joins)
                if (a.World == id) walk.Enqueue(b.World);
        }
        keep.UnionWith(seen);
        foreach (int id in _worlds.Keys.Where(id => !keep.Contains(id)).ToArray()) _worlds.Remove(id);

        foreach (var (a, b) in _joins.ToArray())
        {
            if (_worlds.ContainsKey(a.World) && _worlds.ContainsKey(b.World)) continue;
            _joins.Remove(a);
            if (!_worlds.TryGetValue(a.World, out WorldInstance? w)) continue;
            ShowState(w, a.Room);
            if (OwnerOf(w) is { } o) Toast(o, $"YOUR RING {w.Map.Rooms[a.Room].Ring + 1} PORTAL LOST ITS OTHER SIDE");
        }
        JoinPortals();
    }
}

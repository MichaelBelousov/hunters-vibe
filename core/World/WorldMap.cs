namespace Bounty.Core.World;

public enum Ability : byte { None, PhaseDash, GravBoots, ThermalShell }
public enum RoomKind : byte { Normal, Portal, Vault, Cache, Core }
public enum Theme : byte { Cavern, Fungal, Flooded, Ice, Magma, Base }
public enum Side : byte { Left, Right, Up, Down }

public sealed class Exit
{
    public required Side Side;
    public required int CellX, CellY;
    public int Neighbor = -1;
    public Ability Gate;
    public (int X, int Y) Beyond => WorldMap.Step(CellX, CellY, Side);
}

public sealed class RoomNode
{
    public required int Id, X, Y, CW, CH, Ring;
    public required RoomKind Kind;
    public Theme Theme;
    public Ability Reward;
    public bool Realized;
    public readonly List<Exit> Exits = new();

    public IEnumerable<(int X, int Y)> Cells()
    {
        for (int y = 0; y < CH; y++)
        for (int x = 0; x < CW; x++)
            yield return (X + x, Y + y);
    }
}

/// Grows a world one room at a time. The map is a set of concentric rings around the core at cell (0,0). Each ring holds
/// a vault (an ability) and a portal room whose inward gate needs that ability, so progress always routes back through a
/// portal. Entering a ring fixes only the cells its vault and portal will occupy and a chain of edges leading to them;
/// every other room is decided when a player reaches its neighbour.
public sealed class WorldMap
{
    public const int RingCount = 3;
    static readonly int[] Lo = { 5, 3, 1 }, Hi = { 6, 4, 2 }, ExtraBudget = { 6, 5, 4 };

    sealed class RingPlan
    {
        public (int X, int Y) Portal, Vault;
        public readonly HashSet<((int, int), (int, int))> Edges = new();
        public readonly HashSet<(int, int)> OnPath = new();
        public int Extras;
    }

    public readonly ulong Seed;
    public readonly List<RoomNode> Rooms = new();
    public readonly RoomNode Start;
    readonly Dictionary<(int, int), int> _cells = new();
    readonly RingPlan?[] _plans = new RingPlan?[RingCount];
    readonly Rng _rng;

    public WorldMap(ulong seed)
    {
        Seed = seed;
        _rng = new Rng(seed);
        var p = (_rng.Sign() * Lo[0], _rng.Range(-Lo[0] + 1, Lo[0]));
        PlanRing(0, p, p);
        Start = Create(p, 0);
        Realize(Start.Id);
    }

    public static int Dist(int x, int y) => Math.Max(Math.Abs(x), Math.Abs(y));

    public static int RingOf(int x, int y)
    {
        int d = Dist(x, y);
        if (d == 0) return RingCount;
        for (int r = 0; r < RingCount; r++)
            if (d >= Lo[r] && d <= Hi[r]) return r;
        return -1;
    }

    public static (int X, int Y) Step(int x, int y, Side s) => s switch
    {
        Side.Left => (x - 1, y),
        Side.Right => (x + 1, y),
        Side.Up => (x, y - 1),
        _ => (x, y + 1),
    };

    public static Side Opposite(Side s) => (Side)((int)s ^ 1);
    static readonly Side[] Sides = { Side.Left, Side.Right, Side.Up, Side.Down };

    static ((int, int), (int, int)) Edge((int, int) a, (int, int) b) => a.CompareTo(b) < 0 ? (a, b) : (b, a);

    void PlanRing(int ring, (int X, int Y) entry, (int X, int Y)? portal)
    {
        var plan = new RingPlan { Extras = ExtraBudget[ring] };
        _plans[ring] = plan;
        int lo = Lo[ring];

        var candidates = new List<(int X, int Y)>();
        for (int y = -lo + 1; y < lo; y++)
        {
            candidates.Add((lo, y));
            candidates.Add((-lo, y));
        }
        plan.Portal = portal ?? PickTarget(ring, entry, candidates, 2, 6, null);

        var all = new List<(int X, int Y)>();
        for (int y = -Hi[ring]; y <= Hi[ring]; y++)
        for (int x = -Hi[ring]; x <= Hi[ring]; x++)
            if (RingOf(x, y) == ring) all.Add((x, y));
        plan.Vault = PickTarget(ring, entry, all, 3, 5, plan.Portal);

        AddPath(plan, FindPath(ring, entry, plan.Portal, plan.Vault));
        AddPath(plan, FindPath(ring, entry, plan.Vault, plan.Portal == entry ? null : plan.Portal));
    }

    (int X, int Y) PickTarget(int ring, (int, int) entry, List<(int X, int Y)> pool, int min, int max, (int, int)? avoid)
    {
        _rng.Shuffle(pool);
        (int X, int Y) best = default;
        int bestErr = int.MaxValue;
        foreach (var c in pool)
        {
            if (c == entry || c == avoid) continue;
            int len = FindPath(ring, entry, c, avoid == entry ? null : avoid, false).Count - 1;
            int err = len < min ? min - len : Math.Max(0, len - max);
            if (err < bestErr) (best, bestErr) = (c, err);
            if (err == 0) break;
        }
        return best;
    }

    static void AddPath(RingPlan plan, List<(int, int)> path)
    {
        for (int i = 0; i < path.Count; i++)
        {
            plan.OnPath.Add(path[i]);
            if (i > 0) plan.Edges.Add(Edge(path[i - 1], path[i]));
        }
    }

    List<(int, int)> FindPath(int ring, (int, int) from, (int, int) to, (int, int)? avoid, bool wander = true)
    {
        var cost = new Dictionary<(int, int), float> { [from] = 0 };
        var prev = new Dictionary<(int, int), (int, int)>();
        var pq = new PriorityQueue<(int X, int Y), float>();
        pq.Enqueue(from, 0);
        for (int i = 0; i < 4096 && pq.TryDequeue(out var c, out float d); i++)
        {
            if (c == to) break;
            if (d > cost[c]) continue;
            foreach (Side s in Sides)
            {
                var n = Step(c.X, c.Y, s);
                if (RingOf(n.X, n.Y) != ring || n == avoid) continue;
                float nd = d + (wander ? _rng.Range(0.6f, 1.6f) : 1f);
                if (cost.TryGetValue(n, out float old) && old <= nd) continue;
                cost[n] = nd;
                prev[n] = c;
                pq.Enqueue(n, nd);
            }
        }
        var path = new List<(int, int)> { to };
        for (int i = 0; i < 4096 && path[^1] != from; i++) path.Add(prev[path[^1]]);
        path.Reverse();
        return path;
    }

    RoomNode Create((int X, int Y) c, int ring, RoomKind kind = RoomKind.Normal)
    {
        var plan = ring < RingCount ? _plans[ring] : null;
        if (ring == RingCount) kind = RoomKind.Core;
        else if (c == plan!.Portal) kind = RoomKind.Portal;
        else if (c == plan.Vault) kind = RoomKind.Vault;

        int x = c.X, y = c.Y, cw = 1, ch = 1;
        if (kind == RoomKind.Normal && _rng.Chance(0.45f))
        {
            Side s = _rng.Pick(Sides);
            var o = Step(x, y, s);
            if (RingOf(o.X, o.Y) == ring && !_cells.ContainsKey(o) && o != plan!.Portal && o != plan.Vault)
            {
                if (s is Side.Left or Side.Right) cw = 2; else ch = 2;
                x = Math.Min(x, o.X);
                y = Math.Min(y, o.Y);
            }
        }

        var room = new RoomNode
        {
            Id = Rooms.Count, X = x, Y = y, CW = cw, CH = ch, Ring = ring, Kind = kind,
            Theme = PickTheme(x, y, ring, kind),
            Reward = kind == RoomKind.Vault ? (Ability)(ring + 1) : Ability.None,
        };
        Rooms.Add(room);
        foreach (var cell in room.Cells()) _cells[cell] = room.Id;
        return room;
    }

    Theme PickTheme(int x, int y, int ring, RoomKind kind)
    {
        if (kind is RoomKind.Portal or RoomKind.Vault or RoomKind.Core) return Theme.Base;
        if (Noise.Value(Seed ^ 0xBA5E, x / 2.2f, y / 2.2f) > 0.56f) return Theme.Base;
        float r = _rng.Float();
        return ring switch
        {
            0 => r < 0.4f ? Theme.Cavern : r < 0.75f ? Theme.Fungal : Theme.Flooded,
            1 => r < 0.5f ? Theme.Ice : r < 0.8f ? Theme.Flooded : Theme.Cavern,
            _ => r < 0.75f ? Theme.Magma : Theme.Cavern,
        };
    }

    public ((int X, int Y) Portal, (int X, int Y) Vault)? Targets(int ring) =>
        ring < RingCount && _plans[ring] is { } p ? (p.Portal, p.Vault) : null;

    public RoomNode? AtCell(int x, int y) => _cells.TryGetValue((x, y), out int id) ? Rooms[id] : null;

    /// Settles a room's doors and creates its neighbours. Doors never change afterwards.
    public void Realize(int id)
    {
        RoomNode room = Rooms[id];
        if (room.Realized) return;

        if (room.Ring < RingCount)
        {
            RingPlan plan = _plans[room.Ring]!;
            foreach (var cell in room.Cells().ToArray())
            foreach (Side s in Sides)
            {
                var o = Step(cell.X, cell.Y, s);
                if (plan.Edges.Contains(Edge(cell, o))) Connect(room, cell, s, RoomKind.Normal, Ability.None);
            }
            if (room.Kind == RoomKind.Portal)
                Connect(room, (room.X, room.Y), room.X > 0 ? Side.Left : Side.Right, RoomKind.Normal, (Ability)(room.Ring + 1));
            if (room.Kind is RoomKind.Normal or RoomKind.Portal) AddExtras(room, plan);
        }
        room.Realized = true;
    }

    void AddExtras(RoomNode room, RingPlan plan)
    {
        foreach (var cell in room.Cells().ToArray())
        foreach (Side s in Sides)
        {
            var o = Step(cell.X, cell.Y, s);
            if (RingOf(o.X, o.Y) != room.Ring || o == plan.Vault || o == plan.Portal) continue;
            if (_cells.TryGetValue(o, out int nid))
            {
                RoomNode n = Rooms[nid];
                if (nid != room.Id && !n.Realized && n.Kind == RoomKind.Normal && _rng.Chance(0.25f))
                    Connect(room, cell, s, RoomKind.Normal, Ability.None);
                continue;
            }
            if (plan.Extras <= 0 || !_rng.Chance(0.4f)) continue;
            plan.Extras--;
            bool cache = s is Side.Left or Side.Right && !plan.OnPath.Contains(o) && _rng.Chance(0.4f);
            var gate = cache ? (Ability)_rng.Range(room.Ring + 1, RingCount + 1) : Ability.None;
            Connect(room, cell, s, cache ? RoomKind.Cache : RoomKind.Normal, gate);
        }
    }

    void Connect(RoomNode room, (int X, int Y) cell, Side s, RoomKind kind, Ability gate)
    {
        if (room.Exits.Any(e => e.Side == s && e.CellX == cell.X && e.CellY == cell.Y)) return;
        var o = Step(cell.X, cell.Y, s);
        if (_cells.TryGetValue(o, out int existing) && existing == room.Id) return;
        int ring = RingOf(o.X, o.Y);
        if (ring < RingCount && _plans[ring] == null) PlanRing(ring, o, null);
        RoomNode n = AtCell(o.X, o.Y) ?? Create(o, ring, kind);
        if (n.Realized) return;
        room.Exits.Add(new Exit { Side = s, CellX = cell.X, CellY = cell.Y, Neighbor = n.Id, Gate = gate });
        n.Exits.Add(new Exit { Side = Opposite(s), CellX = o.X, CellY = o.Y, Neighbor = room.Id, Gate = gate });
    }
}

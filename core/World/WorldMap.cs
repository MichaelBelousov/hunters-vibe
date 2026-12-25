namespace Bounty.Core.World;

/// Everything that opens a door: worn abilities, one keycard per ring, then the world's generator, which is not carried.
public enum Ability : byte { None, PhaseDash, GravBoots, ThermalShell, RedKey, GreenKey, WhiteKey, CorePower }
public enum RoomKind : byte { Normal, Portal, Vault, Cache, Core, Generator, Security }
public enum Theme : byte { Cavern, Fungal, Flooded, Ice, Magma, Base, Living }
public enum Side : byte { Left, Right, Up, Down }

public sealed class Exit
{
    public required Side Side;
    public required int CellX, CellY;
    public int Neighbor = -1;
    public Ability Gate;
    /// Hidden behind a breakable wall and left off the map until someone has been through.
    public bool Secret;
    public (int X, int Y) Beyond => WorldMap.Step(CellX, CellY, Side);
}

public sealed class RoomNode
{
    public required int Id, X, Y, CW, CH, Ring;
    public required RoomKind Kind;
    public Theme Theme;
    public Ability Reward;
    public bool Settled;
    public readonly List<Exit> Exits = new();

    public IEnumerable<(int X, int Y)> Cells()
    {
        for (int y = 0; y < CH; y++)
        for (int x = 0; x < CW; x++)
            yield return (X + x, Y + y);
    }
}

/// The room graph of a world: concentric rings around the core at cell (0,0). Each ring holds a security room (a keycard),
/// a locked vault (an ability) and a portal hall whose inward gate needs that ability, so progress always routes back
/// through a portal. The first ring also holds the generator that powers the world's portals and the door to the core.
/// Graphs are redrawn until the core and the generator are both a long walk from the start and lie in different
/// directions. Only the graph is settled up front; the inside of a room is built when somebody first enters it.
public sealed class WorldMap
{
    public const int RingCount = 3;
    public const int MinRoute = 12, MaxRoute = 15, MinRooms = 90, MaxRooms = 115, MaxShared = 3, MinLoops = 8;
    /// Cosine of the narrowest angle allowed between the headings of the core and the generator.
    public const float MaxHeading = 0.35f;
    const int MaxDrafts = 400;
    static readonly int[] Lo = { 11, 6, 1 }, Hi = { 17, 10, 5 }, ExtraBudget = { 38, 22, 10 };
    static readonly (int W, int H, float Weight)[] Sizes = { (1, 1, 4), (2, 1, 3), (1, 2, 2), (2, 2, 1.5f), (3, 1, 1.5f) };
    public const int PortalW = 3, PortalH = 2;

    sealed class RingPlan
    {
        public (int X, int Y) Portal, Vault, Key;
        public HashSet<(int X, int Y)> PortalCells = new();
        public readonly HashSet<((int, int), (int, int))> Edges = new();
        public readonly HashSet<(int, int)> OnPath = new();
        public int Extras;
    }

    public readonly ulong Seed;
    public readonly List<RoomNode> Rooms = new();
    public RoomNode Start { get; private set; } = null!;
    readonly Dictionary<(int, int), int> _cells = new();
    public (int X, int Y) Generator { get; private set; }
    readonly RingPlan?[] _plans = new RingPlan?[RingCount];
    Rng _rng;
    readonly List<int> _open = new();

    public WorldMap(ulong seed)
    {
        Seed = seed;
        _rng = new Rng(seed);
        float best = float.MaxValue;
        ulong pick = 0;
        for (int i = 0; i < MaxDrafts && best > 0; i++)
        {
            ulong draft = Rng.Hash(seed, i, 0xD4AF);
            Draw(draft);
            float flaws = Flaws();
            if (flaws < best) (best, pick) = (flaws, draft);
            Drafts = i + 1;
        }
        if (best > 0) Draw(pick);
    }

    public int Drafts { get; }
    public int Loops => Rooms.Sum(r => r.Exits.Count) / 2 - Rooms.Count + 1;

    void Draw(ulong draft)
    {
        _rng = new Rng(draft);
        Rooms.Clear();
        _cells.Clear();
        _open.Clear();
        Array.Clear(_plans);
        var p = (_rng.Sign() * Lo[0], _rng.Range(-4, 5));
        PlanRing(0, p, p);
        Start = Create(p, 0);
        for (int i = 0; i < 1000 && _open.Count > 0; i++)
        {
            int k = _rng.Range(0, _open.Count), id = _open[k];
            _open.RemoveAt(k);
            Settle(Rooms[id]);
        }
    }

    /// Shortest walk between two rooms, counting every door as open. Holds both ends.
    public List<int> Route(int from, int to)
    {
        var prev = new Dictionary<int, int> { [from] = from };
        var q = new Queue<int>();
        q.Enqueue(from);
        for (int i = 0; i < Rooms.Count && q.TryDequeue(out int c) && c != to; i++)
            foreach (Exit e in Rooms[c].Exits)
                if (prev.TryAdd(e.Neighbor, c)) q.Enqueue(e.Neighbor);
        var path = new List<int> { to };
        for (int i = 0; i < Rooms.Count && path[^1] != from; i++) path.Add(prev[path[^1]]);
        path.Reverse();
        return path;
    }

    /// How alike the straight-line headings of the core and the generator are, as a cosine.
    public float Heading()
    {
        RoomNode core = Rooms.Find(r => r.Kind == RoomKind.Core)!, gen = Rooms.Find(r => r.Kind == RoomKind.Generator)!;
        float ax = core.X - Start.X, ay = core.Y - Start.Y, bx = gen.X - Start.X, by = gen.Y - Start.Y;
        return (ax * bx + ay * by) / MathF.Sqrt((ax * ax + ay * ay) * (bx * bx + by * by));
    }

    float Flaws()
    {
        static int Off(int v, int lo, int hi) => Math.Max(0, Math.Max(lo - v, v - hi));
        var core = Route(Start.Id, Rooms.Find(r => r.Kind == RoomKind.Core)!.Id);
        var gen = Route(Start.Id, Rooms.Find(r => r.Kind == RoomKind.Generator)!.Id);
        return 10 * (Off(core.Count - 1, MinRoute, MaxRoute) + Off(gen.Count - 1, MinRoute, MaxRoute)) + Off(Rooms.Count, MinRooms, MaxRooms) * 0.5f + Math.Max(0, MinLoops - Loops)
            + 5 * Math.Max(0, core.Intersect(gen).Count() - MaxShared) + 20 * MathF.Max(0, Heading() - MaxHeading);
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
        var none = new HashSet<(int, int)>();

        if (portal is { } fixedAt) plan.Portal = fixedAt;
        else
        {
            var anchors = new List<(int X, int Y)>();
            for (int y = -lo + 1; y < lo; y++)
            foreach (int x in new[] { lo, -lo })
                if (!Footprint((x, y)).Contains(entry)) anchors.Add((x, y));
            plan.Portal = Pick(Distances(plan, ring, entry, none), anchors, 5, 8);
        }
        plan.PortalCells = Footprint(plan.Portal);

        var free = new List<(int X, int Y)>();
        for (int y = -Hi[ring]; y <= Hi[ring]; y++)
        for (int x = -Hi[ring]; x <= Hi[ring]; x++)
            if (RingOf(x, y) == ring && (x, y) != entry && !plan.PortalCells.Contains((x, y))) free.Add((x, y));
        if (ring == 0)
        {
            int away = _rng.Sign();
            var there = free.Where(c => (c.Y - entry.Y) * away > 6 && c.X * Math.Sign(entry.X) > 6).ToList();
            free.RemoveAll(c => (c.Y - entry.Y) * away > 1);
            Generator = Pick(Distances(plan, ring, entry, none), there, 15, 20);
        }

        var avoidPortal = portal == null ? plan.PortalCells : none;
        plan.Vault = Pick(Distances(plan, ring, entry, avoidPortal), free, 7, 10);
        free.Remove(plan.Vault);
        AddPath(plan, FindPath(plan, ring, entry, plan.Vault, avoidPortal));
        AddPath(plan, FindPath(plan, ring, plan.Vault, plan.Portal, none));

        var sealedOff = new HashSet<(int, int)> { plan.Vault };
        var reach = Distances(plan, ring, entry, sealedOff);
        plan.Key = Pick(reach, free, 5, 8);
        free.Remove(plan.Key);
        AddPath(plan, FindPath(plan, ring, entry, plan.Key, sealedOff));
        if (ring > 0) return;
        AddPath(plan, FindPath(plan, ring, entry, Generator, sealedOff));
    }

    static HashSet<(int X, int Y)> Footprint((int X, int Y) anchor)
    {
        var cells = new HashSet<(int X, int Y)>();
        for (int y = 0; y < PortalH; y++)
        for (int x = 0; x < PortalW; x++) cells.Add((anchor.X + x * Math.Sign(anchor.X), anchor.Y - y));
        return cells;
    }

    static bool Reserved(RingPlan plan, (int, int) c, (int, int) generator) =>
        plan.PortalCells.Contains(c) || c == plan.Vault || c == plan.Key || c == generator;

    /// The portal stands in the middle of its hall, so nothing opens above or below it.
    static bool Walled(RingPlan plan, (int X, int Y) c, Side s)
    {
        if (s is Side.Left or Side.Right) return false;
        var o = Step(c.X, c.Y, s);
        return c.X == plan.Portal.X + Math.Sign(plan.Portal.X) && plan.PortalCells.Contains(c) != plan.PortalCells.Contains(o);
    }

    (int X, int Y) Pick(Dictionary<(int, int), int> dist, List<(int X, int Y)> pool, int min, int max)
    {
        _rng.Shuffle(pool);
        int Err((int X, int Y) c) => !dist.TryGetValue(c, out int d) ? 10_000 : d < min ? min - d : Math.Max(0, d - max);
        return pool.MinBy(Err);
    }

    static Dictionary<(int, int), int> Distances(RingPlan plan, int ring, (int, int) from, HashSet<(int, int)> avoid)
    {
        var dist = new Dictionary<(int, int), int> { [from] = 0 };
        var q = new Queue<(int X, int Y)>();
        q.Enqueue(from);
        for (int i = 0; i < 4096 && q.TryDequeue(out var c); i++)
            foreach (Side s in Sides)
            {
                var n = Step(c.X, c.Y, s);
                if (RingOf(n.X, n.Y) == ring && !avoid.Contains(n) && !Walled(plan, c, s) && dist.TryAdd(n, dist[c] + 1)) q.Enqueue(n);
            }
        return dist;
    }

    static void AddPath(RingPlan plan, List<(int, int)> path)
    {
        for (int i = 0; i < path.Count; i++)
        {
            plan.OnPath.Add(path[i]);
            if (i > 0) plan.Edges.Add(Edge(path[i - 1], path[i]));
        }
    }

    List<(int, int)> FindPath(RingPlan plan, int ring, (int, int) from, (int, int) to, HashSet<(int, int)> avoid)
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
                if (RingOf(n.X, n.Y) != ring || avoid.Contains(n) || Walled(plan, c, s)) continue;
                float nd = d + _rng.Range(0.6f, 1.6f);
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
        else if (plan!.PortalCells.Contains(c)) kind = RoomKind.Portal;
        else if (c == plan.Vault) kind = RoomKind.Vault;
        else if (c == plan.Key) kind = RoomKind.Security;
        else if (c == Generator) kind = RoomKind.Generator;

        int x = c.X, y = c.Y, cw = 1, ch = 1;
        if (kind == RoomKind.Portal) (x, y, cw, ch) = (plan!.PortalCells.Min(p => p.X), plan.PortalCells.Min(p => p.Y), PortalW, PortalH);
        else if (kind == RoomKind.Normal)
        {
            float r = _rng.Range(0f, Sizes.Sum(s => s.Weight));
            var size = Sizes[0];
            foreach (var s in Sizes)
            {
                if (r < s.Weight) { size = s; break; }
                r -= s.Weight;
            }
            int ox = c.X - _rng.Range(0, size.W), oy = c.Y - _rng.Range(0, size.H);
            bool fits = true;
            for (int j = 0; j < size.H; j++)
            for (int i = 0; i < size.W; i++)
            {
                var o = (ox + i, oy + j);
                fits &= RingOf(ox + i, oy + j) == ring && !_cells.ContainsKey(o) && !Reserved(plan!, o, Generator);
            }
            if (fits) (x, y, cw, ch) = (ox, oy, size.W, size.H);
        }

        var room = new RoomNode
        {
            Id = Rooms.Count, X = x, Y = y, CW = cw, CH = ch, Ring = ring, Kind = kind,
            Theme = PickTheme(x, y, kind),
            Reward = kind switch { RoomKind.Vault => (Ability)(ring + 1), RoomKind.Security => KeyOf(ring), _ => Ability.None },
        };
        Rooms.Add(room);
        _open.Add(room.Id);
        foreach (var cell in room.Cells()) _cells[cell] = room.Id;
        return room;
    }

    public static Ability KeyOf(int ring) => (Ability)((int)Ability.RedKey + ring);

    static readonly (Theme Theme, float Weight)[] Biomes =
    {
        (Theme.Cavern, 28), (Theme.Fungal, 22), (Theme.Flooded, 18), (Theme.Ice, 18), (Theme.Magma, 14),
    };

    Theme PickTheme(int x, int y, RoomKind kind)
    {
        if (kind is not (RoomKind.Normal or RoomKind.Cache or RoomKind.Portal)) return Theme.Base;
        if (Noise.Value(Seed ^ 0xBA5E, x / 2.2f, y / 2.2f) > 0.7f) return Theme.Base;
        if (Noise.Value(Seed ^ 0x7E1A, x / 2.6f, y / 2.6f) > 0.7f) return Theme.Living;
        float r = _rng.Range(0f, Biomes.Sum(b => b.Weight));
        foreach (var (theme, weight) in Biomes)
        {
            if (r < weight) return theme;
            r -= weight;
        }
        return Theme.Cavern;
    }

    public ((int X, int Y) Portal, (int X, int Y) Vault, (int X, int Y) Key)? Targets(int ring) =>
        ring < RingCount && _plans[ring] is { } p ? (p.Portal, p.Vault, p.Key) : null;

    public RoomNode? AtCell(int x, int y) => _cells.TryGetValue((x, y), out int id) ? Rooms[id] : null;

    /// Settles a room's doors and creates its neighbours. Doors never change afterwards.
    void Settle(RoomNode room)
    {
        if (room.Ring < RingCount)
        {
            RingPlan plan = _plans[room.Ring]!;
            foreach (var cell in room.Cells().ToArray())
            foreach (Side s in Sides)
            {
                var o = Step(cell.X, cell.Y, s);
                if (plan.Edges.Contains(Edge(cell, o))) Connect(room, cell, s, RoomKind.Normal, cell == plan.Vault || o == plan.Vault ? KeyOf(room.Ring) : Ability.None);
            }
            if (room.Kind == RoomKind.Portal)
                Connect(room, plan.Portal, room.X > 0 ? Side.Left : Side.Right, RoomKind.Normal, (Ability)(room.Ring + 1));
            if (room.Kind is RoomKind.Normal or RoomKind.Portal) AddExtras(room, plan);
        }
        room.Settled = true;
    }

    void AddExtras(RoomNode room, RingPlan plan)
    {
        foreach (var cell in room.Cells().ToArray())
        foreach (Side s in Sides)
        {
            var o = Step(cell.X, cell.Y, s);
            if (RingOf(o.X, o.Y) != room.Ring || Reserved(plan, o, Generator) || Walled(plan, cell, s)) continue;
            if (_cells.TryGetValue(o, out int nid))
            {
                RoomNode n = Rooms[nid];
                if (nid != room.Id && !n.Settled && n.Kind == RoomKind.Normal && _rng.Chance(0.45f))
                    Connect(room, cell, s, RoomKind.Normal, Ability.None);
                continue;
            }
            if (plan.Extras <= 0 || !_rng.Chance(0.3f)) continue;
            plan.Extras--;
            bool cache = s is Side.Left or Side.Right && !plan.OnPath.Contains(o) && _rng.Chance(0.5f);
            if (!cache)
            {
                Connect(room, cell, s, RoomKind.Normal, Ability.None);
                continue;
            }
            float r = _rng.Float();
            if (r < 0.35f) Connect(room, cell, s, RoomKind.Cache, Ability.None, true);
            else Connect(room, cell, s, RoomKind.Cache, r < 0.7f ? KeyOf(_rng.Range(room.Ring, RingCount)) : (Ability)_rng.Range(room.Ring + 1, RingCount + 1));
        }
    }

    void Connect(RoomNode room, (int X, int Y) cell, Side s, RoomKind kind, Ability gate, bool secret = false)
    {
        if (room.Exits.Any(e => e.Side == s && e.CellX == cell.X && e.CellY == cell.Y)) return;
        var o = Step(cell.X, cell.Y, s);
        if (_cells.TryGetValue(o, out int existing) && existing == room.Id) return;
        int ring = RingOf(o.X, o.Y);
        if (ring < RingCount && _plans[ring] == null) PlanRing(ring, o, null);
        RoomNode n = AtCell(o.X, o.Y) ?? Create(o, ring, kind);
        if (n.Settled) return;
        room.Exits.Add(new Exit { Side = s, CellX = cell.X, CellY = cell.Y, Neighbor = n.Id, Gate = gate, Secret = secret });
        n.Exits.Add(new Exit { Side = Opposite(s), CellX = o.X, CellY = o.Y, Neighbor = room.Id, Gate = gate, Secret = secret });
    }
}

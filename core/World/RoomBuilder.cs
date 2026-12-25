using System.Numerics;
using Bounty.Core.Sim;

namespace Bounty.Core.World;

public enum SpawnKind : byte { Creature, Flora, Crate, Lamp, Terminal, Portal, Weapon, Module, Medkit, Ability, Boss, Generator }

public readonly record struct Spawn(SpawnKind Kind, byte Sub, Vector2 Pos, bool Elite = false);

public readonly record struct Gate(Ability Ability, float X0, float Y0, float X1, float Y1)
{
    public bool Overlaps(Vector2 p, Vector2 half) => p.X + half.X > X0 && p.X - half.X < X1 && p.Y + half.Y > Y0 && p.Y - half.Y < Y1;
}

public sealed class RoomLayout
{
    public required TileGrid Grid;
    public readonly List<Spawn> Spawns = new();
    public readonly List<Gate> Gates = new();
    public Vector2 Hub;
}

/// Fills in a room's tiles. Every cell gets a main floor joining its side doors and storeys above it: decks in bases,
/// rock shelves or a mound in caves. Hills or ladders, depending on the biome, join each storey to the one below, and
/// ladders run through every hatch. The result is checked with Reachability, retrying with fewer hazards when a door gets cut off.
public sealed class RoomBuilder
{
    public const int CellW = 64, CellH = 36, FloorRow = 27, DoorH = 5, ShaftL = 29, ShaftR = 34, Hub = 32;
    const int Attempts = 6;

    readonly WorldMap _map;
    readonly RoomNode _room;
    readonly Rng _rng;
    readonly TileGrid _g;
    readonly RoomLayout _layout;
    readonly HashSet<int> _path = new();
    readonly List<(int X, int Y0, int Y1)> _ladders = new();
    readonly List<(int X, int Y)> _landings = new();
    readonly List<(int X0, int X1)> _hills = new();
    readonly float _hazard;
    bool Built => _room.Theme == Theme.Base;
    bool Alive => _room.Theme == Theme.Living;
    /// Biomes whose shelves are reached over hills instead of by ladder.
    bool Hilly => _room.Theme is Theme.Cavern or Theme.Fungal or Theme.Ice or Theme.Living;

    RoomBuilder(WorldMap map, RoomNode room, int attempt)
    {
        _map = map;
        _room = room;
        _rng = new Rng(Rng.Hash(map.Seed, room.X, room.Y, attempt));
        _g = new TileGrid(room.CW * CellW, room.CH * CellH);
        _layout = new RoomLayout { Grid = _g, Hub = TilePos(Hub, FloorRow - 1) };
        _hazard = 1f - attempt / (float)(Attempts - 1);
    }

    public static RoomLayout Build(WorldMap map, RoomNode room)
    {
        for (int i = 0; i < Attempts; i++)
        {
            var b = new RoomBuilder(map, room, i);
            b.Run();
            if (i == Attempts - 1 || DoorsConnected(room, b._layout))
            {
                b.Populate();
                foreach (Exit e in room.Exits)
                    if (e.Secret) SetPlug(b._g, room, e, Mat.Dirt);
                b._g.ClearDirty();
                return b._layout;
            }
        }
        throw new InvalidOperationException("unreachable");
    }

    static Vector2 TilePos(int x, int y) => new((x + 0.5f) * TileGrid.Tile, (y + 1) * TileGrid.Tile);

    /// Tile just inside the room where a body stands when using this exit.
    public static (int X, int Y) DoorTile(RoomNode room, Exit e)
    {
        int ox = (e.CellX - room.X) * CellW, oy = (e.CellY - room.Y) * CellH;
        return e.Side switch
        {
            Side.Left => (ox + 1, oy + FloorRow - 1),
            Side.Right => (ox + CellW - 3, oy + FloorRow - 1),
            Side.Up => (ox + ShaftL + 1, oy + 2),
            _ => (ox + ShaftL + 1, oy + CellH - 2),
        };
    }

    /// Fills or clears the breakable wall that hides a secret side door.
    public static void SetPlug(TileGrid g, RoomNode room, Exit e, Mat m)
    {
        var (_, dy) = DoorTile(room, e);
        for (int y = dy - DoorH + 1; y <= dy; y++)
        for (int x = 0; x < 2; x++) g.SetMat(e.Side == Side.Left ? x : g.W - 1 - x, y, m);
    }

    public static bool DoorsConnected(RoomNode room, RoomLayout layout)
    {
        foreach (Exit from in room.Exits)
        {
            var (sx, sy) = DoorTile(room, from);
            var seen = Reachability.Flood(layout.Grid, sx, sy);
            if (!seen[layout.Grid.Idx((int)(layout.Hub.X / TileGrid.Tile), (int)(layout.Hub.Y / TileGrid.Tile) - 1)]) return false;
            foreach (Exit to in room.Exits)
            {
                var (tx, ty) = DoorTile(room, to);
                if (!seen[layout.Grid.Idx(tx, ty)]) return false;
            }
        }
        return true;
    }

    void Run()
    {
        if (_room.Kind == RoomKind.Portal)
        {
            PortalHall();
            StampLadders();
            PlaceGates();
            return;
        }
        if (Built) CarveBase();
        else if (Alive) CarveVeins();
        else CarveCavern();
        Border();
        for (int cy = 0; cy < _room.CH; cy++)
        for (int cx = 0; cx < _room.CW; cx++)
            Storeys(cx, cy);
        if (_room.Kind != RoomKind.Normal) Chamber();
        else Decorate();
        StampLadders();
        PlaceGates();
    }

    bool Joined(int cx, int cy, Side s)
    {
        var (nx, ny) = WorldMap.Step(cx, cy, s);
        if (nx >= 0 && ny >= 0 && nx < _room.CW && ny < _room.CH) return true;
        return _room.Exits.Any(e => e.Side == s && e.CellX - _room.X == cx && e.CellY - _room.Y == cy);
    }

    void Fill(int x0, int y0, int x1, int y1, Mat m)
    {
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            _g.SetMat(x, y, m);
            if (m == Mat.Empty) _g.SetFluid(x, y, Fluid.None, 0);
        }
    }

    void Border()
    {
        for (int y = 0; y < _g.H; y++)
        for (int x = 0; x < _g.W; x++)
            if (x == 0 || y == 0 || x == _g.W - 1 || y == _g.H - 1) _g.SetMat(x, y, Mat.Bedrock);
    }

    void CarveCavern()
    {
        int w = _g.W, h = _g.H;
        ulong seed = _rng.Next();
        var solid = new bool[w * h];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            bool edge = x < 3 || y < 3 || x >= w - 3 || y >= h - 4;
            solid[y * w + x] = edge || Noise.Fbm(seed, x / 11f, y / 7f, 3) > 0.5f + 0.06f * (_rng.Float() - 0.5f);
        }
        for (int pass = 0; pass < 3; pass++)
        {
            var next = (bool[])solid.Clone();
            for (int y = 1; y < h - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                int n = 0;
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    if ((dx | dy) != 0 && solid[(y + dy) * w + x + dx]) n++;
                next[y * w + x] = n > 4 || (n == 4 && solid[y * w + x]);
            }
            solid = next;
        }
        for (int i = 0; i < solid.Length; i++) _g.Cells[i].Mat = solid[i] ? Mat.Rock : Mat.Empty;
    }

    /// Winding tubes of even width, following the contour lines of a noise field.
    void CarveVeins()
    {
        ulong seed = _rng.Next();
        for (int y = 0; y < _g.H; y++)
        for (int x = 0; x < _g.W; x++)
        {
            bool edge = x < 3 || y < 3 || x >= _g.W - 3 || y >= _g.H - 4;
            float a = Noise.Value(seed, x / 15f, y / 10f), dx = Noise.Value(seed, (x + 1) / 15f, y / 10f) - a, dy = Noise.Value(seed, x / 15f, (y + 1) / 10f) - a;
            float width = 2.3f + 1.4f * Noise.Value(seed + 1, x / 9f, y / 9f);
            bool tube = MathF.Abs(a - 0.5f) < width * MathF.Max(0.012f, MathF.Sqrt(dx * dx + dy * dy));
            _g.Cells[_g.Idx(x, y)].Mat = edge || !tube ? Mat.Rock : Mat.Empty;
        }
    }

    void CarveBase()
    {
        Fill(0, 0, _g.W - 1, _g.H - 1, Mat.Hull);
        for (int cy = 0; cy < _room.CH; cy++)
        for (int cx = 0; cx < _room.CW; cx++)
        {
            int ox = cx * CellW, oy = cy * CellH;
            Fill(ox + 2, oy + 4, ox + CellW - 3, oy + FloorRow - 1, Mat.Empty);
            if (cx + 1 < _room.CW && _rng.Chance(0.65f)) Fill(ox + CellW - 2, oy + 4, ox + CellW + 1, oy + FloorRow - 1, Mat.Empty);
        }
    }

    /// Surface row of a storey for each column of a cell, or -1 where it is missing.
    static int[] Missing() => Enumerable.Repeat(-1, CellW).ToArray();

    void Storeys(int cx, int cy)
    {
        int ox = cx * CellW, oy = cy * CellH;
        bool left = Joined(cx, cy, Side.Left), right = Joined(cx, cy, Side.Right);
        bool up = Joined(cx, cy, Side.Up), down = Joined(cx, cy, Side.Down);
        bool normal = _room.Kind == RoomKind.Normal;
        bool mound = normal && !Built && up && _rng.Chance(0.25f);
        int decks = !normal || mound ? 0 : Built ? _rng.Range(1, 3) : _rng.Chance(up ? 0.15f : 0.4f) ? 0 : _rng.Range(1, 3);

        int[] floor = Missing();
        if (mound)
        {
            Mound(ox, oy, left ? 0 : 12, right ? CellW - 1 : CellW - 13, floor);
        }
        else
        {
            if (left || decks > 0) Corridor(ox, oy, left ? 0 : 10, Hub, floor, decks > 0);
            if (right || decks > 0) Corridor(ox, oy, Hub, right ? CellW - 1 : CellW - 11, floor, decks > 0);
            Corridor(ox, oy, Hub - 6, Hub + 6, floor, false, true);
            if (Built)
                for (int x = 2; x < CellW - 2; x++) floor[x] = FloorRow;
        }

        var levels = new List<int[]>();
        if (Hilly && decks > 0) Terraces(ox, oy, levels, floor, decks, up);
        else
            for (int i = 0; i < decks; i++) levels.Add(Deck(ox, oy, decks == 1 ? Built ? 15 : 13 : Built ? 11 + 8 * i : 8 + 8 * i));
        levels.Add(floor);

        if (cx == 0 && cy == 0) _layout.Hub = TilePos(Hub, Math.Min(floor[Hub], floor[Hub + 1]) - 1);
        int from = Hub - 1;
        for (int i = 0; i < decks && !Hilly; i++)
        {
            from = Descend(ox, oy, levels, i, from);
            if (Built && _rng.Chance(0.4f)) Descend(ox, oy, levels, i, from);
        }
        if (up)
        {
            int[] under = levels.First(l => l[Hub - 1] >= 0 && l[Hub] >= 0);
            int land = Math.Min(under[Hub - 1], under[Hub]);
            Shaft(ox, oy, 0, land - 1);
            _ladders.Add((ox + Hub - 1, oy, oy + land - 1));
        }
        if (down)
        {
            Hatch(ox, oy, Math.Min(floor[Hub - 1], floor[Hub]));
            if (cy + 1 < _room.CH && normal && !mound && _rng.Chance(0.7f)) Atrium(ox, oy, floor);
        }
        if (Built && normal) Partitions(ox, oy, levels);
    }

    /// Opens the slab between two stacked cells, leaving the upper floor as a bridge.
    void Atrium(int ox, int oy, int[] floor)
    {
        int a = _rng.Range(6, 14), b = CellW - 1 - _rng.Range(6, 14);
        ulong seed = _rng.Next();
        for (int x = a; x <= b; x++)
        {
            int rough = Built ? 0 : (int)(Noise.Value(seed, x / 5f, 0) * 3);
            Fill(ox + x, oy + (floor[x] < 0 ? FloorRow : floor[x]) + 2 + rough, ox + x, oy + CellH + 5 - rough, Mat.Empty);
        }
    }

    /// Joins storey i to whatever lies under it, as far as possible from where the player came down.
    int Descend(int ox, int oy, List<int[]> levels, int i, int from)
    {
        var spots = new List<(int X, int Land)>();
        for (int x = 4; x < CellW - 6; x++)
        {
            if (Math.Abs(x - Hub + 1) < 6 || !Enumerable.Range(x - 1, 4).All(c => levels[i][c] >= 0)) continue;
            int[]? next = levels.Skip(i + 1).FirstOrDefault(l => l[x] >= 0 && l[x + 1] >= 0);
            if (next != null) spots.Add((x, Math.Max(next[x], next[x + 1])));
        }
        if (spots.Count == 0) return from;
        var far = spots.Where(s => Math.Abs(s.X - from) >= 14).ToList();
        var (at, land) = far.Count > 0 ? _rng.Pick(far) : spots.MaxBy(s => Math.Abs(s.X - from));
        int top = Math.Min(levels[i][at], levels[i][at + 1]);
        for (int y = top; y < land; y++)
        for (int x = at - 1; x <= at + 2; x++)
        {
            if (y > top + 2) Fill(ox + x, oy + y, ox + x, oy + y, Mat.Empty);
            _path.Add(_g.Idx(ox + x, oy + y));
        }
        _ladders.Add((ox + at, oy + top, oy + land - 1));
        return at;
    }

    /// A storey over all or one side of the cell. It either carries the whole upper door or stays clear of it.
    int[] Deck(int ox, int oy, int row)
    {
        int lo = ox > 0 && _g.Open(ox, oy + row - 2) ? 0 : 2, hi = ox + CellW < _g.W && _g.Open(ox + CellW - 1, oy + row - 2) ? CellW - 1 : CellW - 3;
        if (!Built) (lo, hi) = (Math.Max(lo, 4), Math.Min(hi, CellW - 5));
        int a = lo, b = hi, shape = _rng.Range(0, 5);
        if (shape is 1 or 2) b = _rng.Chance(0.5f) ? _rng.Range(16, 26) : _rng.Range(38, 50);
        if (shape is 3 or 4) a = _rng.Chance(0.5f) ? _rng.Range(37, 47) : _rng.Range(13, 25);
        return Shelf(ox, oy, row, a, b);
    }

    int[] Shelf(int ox, int oy, int row, int a, int b)
    {
        int[] rows = Missing();
        ulong seed = _rng.Next();
        for (int x = a; x <= b; x++)
        {
            int y = Built ? row : row + (int)MathF.Round((Noise.Value(seed, x / 9f, 0) - 0.5f) * 2);
            int thick = Built ? 2 : 2 + (int)(Noise.Value(seed, x / 4f, 9) * 2);
            rows[x] = y;
            Fill(ox + x, oy + Math.Max(3, y - 5), ox + x, oy + y - 1, Mat.Empty);
            Fill(ox + x, oy + y, ox + x, oy + y + thick - 1, Built ? Mat.Hull : Mat.Rock);
            for (int k = 0; k < 4; k++) _path.Add(_g.Idx(ox + x, oy + y - k));
        }
        return rows;
    }

    /// Shelves growing from alternate sides, each reached by a jump from a hill that rises just past its open edge.
    void Terraces(int ox, int oy, List<int[]> levels, int[] floor, int decks, bool up)
    {
        bool flip = _rng.Chance(0.5f);
        int X(int x) => flip ? CellW - 1 - x : x;
        int[] Grow(int row, int a, int b) => Shelf(ox, oy, row, Math.Min(X(a), X(b)), Math.Max(X(a), X(b)));
        int edge = decks == 1 && !up ? _rng.Range(20, 44) : _rng.Range(36, decks == 1 ? 44 : 41);
        levels.Add(Grow(decks == 1 ? 13 : 8, 4, edge));
        if (decks == 1)
        {
            Hill(ox, oy, levels[0], floor, X(edge), X(edge + 4));
            return;
        }
        int start = _rng.Range(15, 23);
        levels.Add(Grow(16, start, CellW - 5));
        Hill(ox, oy, levels[0], levels[1], X(edge), X(edge + 4));
        Hill(ox, oy, levels[1], floor, X(start), X(start - 4));
    }

    /// Raises the lower storey at the peak to one jump beneath the upper one and slopes it down both ways.
    void Hill(int ox, int oy, int[] upper, int[] lower, int edge, int peak)
    {
        int top = upper[edge];
        _hills.Add((ox + peak - 14, ox + peak + 14));
        for (int n = 0; n < 9; n++)
        {
            int x = edge + n * Math.Sign(edge - peak);
            upper[x] = top;
            Fill(ox + x, oy + top - 5, ox + x, oy + top - 1, Mat.Empty);
            Fill(ox + x, oy + top, ox + x, oy + top + 1, Mat.Rock);
        }
        foreach (int dir in new[] { -1, 1 })
            for (int d = dir < 0 ? 0 : 1; d < 24; d++)
            {
                int x = peak + dir * d, y = top + 4 + Math.Max(0, d - 1);
                if (x < 4 || x > CellW - 5 || lower[x] < 0 || y >= lower[x]) break;
                int clear = upper[x] >= 0 ? upper[x] + 2 : Math.Max(3, d <= 4 ? top - 5 : y - 6);
                Fill(ox + x, oy + clear, ox + x, oy + y - 1, Mat.Empty);
                Fill(ox + x, oy + y, ox + x, oy + lower[x] + 1, Mat.Rock);
                for (int k = clear; k <= y; k++) _path.Add(_g.Idx(ox + x, oy + k));
                lower[x] = y;
            }
    }

    /// A stepped hill that carries the main floor up to a short ladder under the upper door.
    void Mound(int ox, int oy, int x0, int x1, int[] floor)
    {
        int height = _rng.Range(10, 15);
        float slope = _rng.Range(0.7f, 1f);
        for (int x = x0; x <= x1; x++)
        {
            int y = FloorRow - (int)Math.Clamp(height - (MathF.Abs(x - Hub + 0.5f) - 4) * slope, 0, height);
            floor[x] = y;
            int head = x < 3 || x > CellW - 4 ? DoorH : DoorH + 2;
            Fill(ox + x, oy + y - head, ox + x, oy + y - 1, Mat.Empty);
            Fill(ox + x, oy + y, ox + x, oy + FloorRow + 1, x is 0 or CellW - 1 ? Mat.Bedrock : Mat.Rock);
            for (int k = y - head; k <= y; k++) _path.Add(_g.Idx(ox + x, oy + k));
        }
    }

    /// Hanging walls that split decks into rooms, some of them glazed. Doorways stay open below.
    void Partitions(int ox, int oy, List<int[]> levels)
    {
        for (int i = 0; i < 4; i++)
        {
            int[] level = _rng.Pick(levels);
            int x = _rng.Range(6, CellW - 8), row = level[x];
            if (row < 0 || Math.Abs(x - Hub) < 6 || _ladders.Any(l => Math.Abs(l.X - ox - x) < 4)) continue;
            int top = oy + row - 5;
            for (int k = 0; k < 14 && !_g.Solid(ox + x, top - 1) && !_g.Solid(ox + x + 1, top - 1); k++) top--;
            Fill(ox + x, top, ox + x + 1, oy + row - 5, _rng.Chance(0.4f) ? Mat.Glass : Mat.Hull);
        }
    }

    void Hatch(int ox, int oy, int surface = FloorRow)
    {
        Shaft(ox, oy, FloorRow + 2, CellH - 1);
        _ladders.Add((ox + Hub - 1, oy + surface, oy + CellH - 1));
        _landings.Add((ox + Hub - 1, oy + surface - 1));
    }

    void Shaft(int ox, int oy, int y0, int y1)
    {
        for (int y = y0; y <= y1; y++)
        for (int x = ShaftL; x <= ShaftR; x++)
        {
            Fill(ox + x, oy + y, ox + x, oy + y, Mat.Empty);
            _path.Add(_g.Idx(ox + x, oy + y));
        }
    }

    void StampLadders()
    {
        foreach (var (x, y0, y1) in _ladders)
        {
            Fill(x, y0, x + 1, y1, Mat.Ladder);
            for (int y = y1 + 1; y < Math.Min(_g.H, y1 + 8) && _g.At(x, y).Mat == Mat.Empty && _g.At(x + 1, y).Mat == Mat.Empty; y++) Fill(x, y, x + 1, y, Mat.Ladder);
        }
        // A missing rung above each hatch leaves its top free to stand on when another ladder comes down there.
        foreach (var (x, y) in _landings) Fill(x, y, x + 1, y, Mat.Empty);
    }

    void Corridor(int ox, int oy, int x0, int x1, int[] floors, bool low, bool flat = false)
    {
        int amp = flat || Built ? 0 : low ? _rng.Range(0, 4) : _rng.Range(-5, 6);
        for (int x = x0; x <= x1; x++)
        {
            float t = (x - x0) / (float)(x1 - x0);
            float env = MathF.Sin(MathF.Min(1, MathF.Max(0, (t - 0.2f) / 0.55f)) * MathF.PI);
            int floor = FloorRow + (int)MathF.Round(amp * env);
            int head = DoorH + (Built || x < 3 || x > CellW - 4 ? 0 : Alive ? 2 + (int)MathF.Round(1.5f * MathF.Sin(x * 0.45f)) : 1);
            floors[x] = floor;
            Fill(ox + x, oy + floor - head, ox + x, oy + floor - 1, Mat.Empty);
            for (int y = floor; y < floor + 2; y++)
                if (!_g.Solid(ox + x, oy + y)) _g.SetMat(ox + x, oy + y, Built || flat ? Mat.Hull : Mat.Rock);
            if (x is 0 or CellW - 1) _g.SetMat(ox + x, oy + floor, Mat.Bedrock);
            for (int y = floor - head; y <= floor; y++) _path.Add(_g.Idx(ox + x, oy + y));
        }
    }

    void Chamber()
    {
        bool core = _room.Kind == RoomKind.Core;
        Fill(8, core ? 4 : 11, CellW - 9, FloorRow - 1, Mat.Empty);
        Fill(8, FloorRow, CellW - 9, FloorRow, Mat.Hull);
        for (int s = 0; s < 2; s++)
        {
            int x = s == 0 ? 11 : CellW - 18;
            if (core)
            {
                int wall = s == 0 ? 8 : CellW - 9, inward = s == 0 ? 1 : -1;
                foreach (var (row, reach) in new[] { (22, 14), (15, 9) })
                    Fill(Math.Min(wall, wall + inward * reach), row, Math.Max(wall, wall + inward * reach), row, Mat.Platform);
                _ladders.Add((s == 0 ? 11 : CellW - 13, 15, FloorRow - 1));
                int tank = s == 0 ? 20 : CellW - 26;
                Fill(tank, 4, tank + 5, 8, Mat.Glass);
                for (int y = 4; y <= 7; y++)
                for (int i = 1; i < 5; i++)
                {
                    _g.SetMat(tank + i, y, Mat.Empty);
                    _g.SetFluid(tank + i, y, Fluid.Water, 8);
                }
            }
            else
            {
                Fill(x, 20, x + 6, 20, Mat.Hull);
                _ladders.Add((s == 0 ? x + 5 : x, 20, FloorRow - 1));
            }
        }
    }

    public const int PortalX = PortalMid * TileGrid.Tile, PortalFoot = 60 * TileGrid.Tile;
    const int PortalMid = WorldMap.PortalW * CellW / 2;

    /// One vast dome around the portal: a stepped dais under it, and on both sides galleries at the
    /// upper doors and two tiers of gantry facing it, joined by ladders.
    void PortalHall()
    {
        const int floor = FloorRow + CellH, reach = 87, rise = 57, gallery = 45;
        Fill(0, 0, _g.W - 1, _g.H - 1, Built ? Mat.Hull : Alive ? Mat.Flesh : Mat.Rock);
        Fill(0, floor, _g.W - 1, floor + 1, Mat.Hull);
        Border();
        for (int x = PortalMid - reach; x < PortalMid + reach; x++)
        {
            float k = (x + 0.5f - PortalMid) / reach;
            Fill(x, floor - (int)(rise * MathF.Sqrt(1 - k * k)), x, floor - 1, Mat.Empty);
        }
        for (int step = 0; step < 3; step++) Fill(PortalMid - 24 + step * 6, floor - 1 - step, PortalMid + 23 - step * 6, floor - 1 - step, Mat.Hull);
        for (int side = 0; side < 2; side++)
        {
            int X(int x) => side == 0 ? x : _g.W - 1 - x;
            void Span(int x0, int x1, int y0, int y1, Mat m) => Fill(Math.Min(X(x0), X(x1)), y0, Math.Max(X(x0), X(x1)), y1, m);
            Span(2, gallery, FloorRow - DoorH, FloorRow - 1, Mat.Empty);
            Span(2, gallery, FloorRow, FloorRow + 1, Mat.Hull);
            Span(2, 14, floor - DoorH, floor - 1, Mat.Empty);
            Span(38, 82, 45, 45, Mat.Platform);
            Span(66, 84, 36, 36, Mat.Platform);
            void Rungs(int x, int y0, int y1) => _ladders.Add((Math.Min(X(x), X(x + 1)), y0, y1));
            Rungs(41, FloorRow, 44);
            Rungs(71, 36, 44);
            Rungs(59, 45, floor - 1);
        }
        foreach (Exit e in _room.Exits)
        {
            int ox = (e.CellX - _room.X) * CellW, oy = (e.CellY - _room.Y) * CellH;
            if (e.Side is Side.Left or Side.Right)
            {
                int x = e.Side == Side.Left ? 0 : _g.W - 2;
                Fill(x, oy + FloorRow - DoorH, x + 1, oy + FloorRow - 1, Mat.Empty);
                Fill(x, oy + FloorRow, x + 1, oy + FloorRow, Mat.Bedrock);
            }
            else if (e.Side == Side.Up)
            {
                Shaft(ox, oy, 0, FloorRow - 1);
                _ladders.Add((ox + Hub - 1, oy, oy + FloorRow - 1));
            }
            else Hatch(ox, oy);
        }
        if (_room.Theme == Theme.Fungal) Skin(Mat.Moss, 0.75f);
        if (_room.Theme == Theme.Ice) Skin(Mat.Ice, 0.8f);
        _layout.Hub = TilePos(PortalMid - 9, floor - 4);
    }

    void PlaceGates()
    {
        const int T = TileGrid.Tile;
        foreach (Exit e in _room.Exits)
        {
            if (e.Gate == Ability.None) continue;
            var (dx, dy) = DoorTile(_room, e);
            var (bx, by) = e.Beyond;
            bool core = _room.Kind == RoomKind.Core || WorldMap.RingOf(bx, by) == WorldMap.RingCount;
            if (e.Side is Side.Up or Side.Down)
            {
                float left = (dx - 1) * T, top = e.Side == Side.Up ? 0 : (dy - 1) * T;
                _layout.Gates.Add(new Gate(e.Gate, left, top, left + (ShaftR - ShaftL + 1) * T, top + 2 * T));
                continue;
            }
            float x0 = e.Side == Side.Left ? 0 : (dx + 1) * T;
            var gate = new Gate(e.Gate, x0, (dy - DoorH + 1) * T, x0 + 2 * T, (dy + 1) * T);
            _layout.Gates.Add(gate);
            if (core) _layout.Gates.Add(gate with { Ability = Ability.CorePower });
        }
    }

    void Decorate()
    {
        int area = _room.CW * _room.CH;
        switch (_room.Theme)
        {
            case Theme.Cavern:
                Blobs(Mat.Dirt, 9 * area, 3);
                Blobs(Mat.Crystal, 2 * area, 2);
                Pits(area, _rng.Chance(0.5f) ? Fluid.Water : Fluid.None);
                break;
            case Theme.Fungal:
                Blobs(Mat.Dirt, 12 * area, 3);
                Skin(Mat.Moss, 0.75f);
                Pour(Fluid.Water, 60 * area);
                break;
            case Theme.Flooded:
                Blobs(Mat.Dirt, 6 * area, 3);
                Skin(Mat.Moss, 0.2f);
                Pits(2 * area, Fluid.Water);
                Pour(Fluid.Water, 420 * area);
                break;
            case Theme.Ice:
                Skin(Mat.Ice, 0.8f);
                Blobs(Mat.Ice, 10 * area, 3);
                Blobs(Mat.Crystal, 5 * area, 2);
                Pits(area, Fluid.Water);
                break;
            case Theme.Magma:
                Blobs(Mat.Obsidian, 8 * area, 3);
                Pits(2 * area, Fluid.Lava);
                Pour(Fluid.Lava, 120 * area);
                break;
            case Theme.Living:
                Pits(area, Fluid.Water);
                Pour(Fluid.Water, 50 * area);
                for (int i = 0; i < _g.Cells.Length; i++)
                    if (_g.Cells[i].Mat is Mat.Rock or Mat.Hull) _g.Cells[i].Mat = Mat.Flesh;
                break;
            case Theme.Base:
                Tanks(area);
                Blobs(Mat.Dirt, 2 * area, 2);
                Pits(area, _room.Ring == 2 ? Fluid.Lava : Fluid.Water);
                break;
        }
        var settle = new CellSim(_g, _rng);
        for (int i = 0; i < 240 && (settle.Step() > 0 || i < 4); i++) { }
    }

    void Blobs(Mat m, int count, int radius)
    {
        for (int i = 0; i < count; i++)
        {
            int bx = _rng.Range(3, _g.W - 3), by = _rng.Range(3, _g.H - 3), r = _rng.Range(1, radius + 1);
            for (int y = -r; y <= r; y++)
            for (int x = -r; x <= r; x++)
            {
                if (x * x + y * y > r * r + 1) continue;
                Mat cur = _g.At(bx + x, by + y).Mat;
                if (cur is Mat.Rock or Mat.Hull && !OnEdge(bx + x, by + y)) _g.SetMat(bx + x, by + y, m);
            }
        }
    }

    bool OnEdge(int x, int y) => x < 1 || y < 1 || x >= _g.W - 1 || y >= _g.H - 1;

    void Skin(Mat m, float density)
    {
        ulong seed = _rng.Next();
        var hits = new List<(int, int)>();
        for (int y = 1; y < _g.H - 1; y++)
        for (int x = 1; x < _g.W - 1; x++)
        {
            if (_g.At(x, y).Mat is not (Mat.Rock or Mat.Dirt)) continue;
            bool exposed = !_g.Solid(x, y - 1) || !_g.Solid(x, y + 1) || !_g.Solid(x - 1, y) || !_g.Solid(x + 1, y);
            if (exposed && Noise.Value(seed, x / 6f, y / 6f) < density) hits.Add((x, y));
        }
        foreach (var (x, y) in hits) _g.SetMat(x, y, m);
    }

    void Pits(int count, Fluid f)
    {
        count = (int)MathF.Round(count * _hazard);
        for (int i = 0; i < count; i++)
        {
            int cx = _rng.Range(0, _room.CW) * CellW, cy = _rng.Range(0, _room.CH) * CellH;
            int x = cx + (_rng.Chance(0.5f) ? _rng.Range(9, 20) : _rng.Range(41, 52));
            if (_ladders.Any(l => l.X >= x - 2 && l.X <= x + 5) || _hills.Any(h => x + 5 > h.X0 && x < h.X1)) continue;
            int w = _rng.Range(3, 5), depth = _rng.Range(3, 6), floor = -1;
            for (int y = cy + FloorRow - 7; y < cy + FloorRow + 7; y++)
                if (!_g.Solid(x, y) && _g.Solid(x, y + 1) && _path.Contains(_g.Idx(x, y))) floor = y + 1;
            if (floor < 0 || floor + depth >= _g.H - 2) continue;
            for (int yy = floor - 1; yy <= floor + depth; yy++)
            for (int xx = x - 1; xx <= x + w; xx++)
            {
                bool wall = xx < x || xx >= x + w || yy == floor + depth;
                if (yy < floor) continue;
                if (wall) { if (!_g.Solid(xx, yy)) _g.SetMat(xx, yy, Built ? Mat.Hull : Mat.Rock); }
                else
                {
                    Fill(xx, yy, xx, yy, Mat.Empty);
                    if (f != Fluid.None && yy > floor) _g.SetFluid(xx, yy, f, 8);
                }
            }
        }
    }

    void Pour(Fluid f, int cells)
    {
        cells = (int)(cells * _hazard);
        for (int i = 0; i < cells; i++)
        {
            int x = _rng.Range(3, _g.W - 3), y = _rng.Range(3, _g.H - 3);
            if (!_g.Open(x, y) || _g.At(x, y).Fluid != Fluid.None) continue;
            if (f == Fluid.Lava && Math.Abs(x % CellW - Hub) < 12) continue;
            _g.SetFluid(x, y, f, 8);
        }
    }

    void Tanks(int count)
    {
        for (int i = 0; i < count; i++)
        {
            int x = _rng.Range(0, _room.CW) * CellW + (_rng.Chance(0.5f) ? _rng.Range(4, 20) : _rng.Range(40, 52));
            int y = _rng.Range(0, _room.CH) * CellH + 12;
            for (int k = 0; k < 6 && Enumerable.Range(x, 8).All(c => !_g.Solid(c, y + 7)); k++) y++;
            bool clear = Enumerable.Range(x, 8).All(c => _g.Solid(c, y + 7));
            for (int yy = y; yy < y + 7; yy++)
            for (int xx = x; xx < x + 8; xx++)
                clear &= _g.At(xx, yy).Mat == Mat.Empty && !_path.Contains(_g.Idx(xx, yy));
            if (!clear) continue;
            Fluid f = _rng.Chance(0.3f + 0.2f * _room.Ring) ? Fluid.Lava : Fluid.Water;
            Fill(x, y + 1, x + 7, y + 6, Mat.Glass);
            for (int yy = y + 2; yy < y + 6; yy++)
            for (int xx = x + 1; xx < x + 7; xx++)
            {
                _g.SetMat(xx, yy, Mat.Empty);
                _g.SetFluid(xx, yy, f, 8);
            }
        }
    }

    void Add(SpawnKind k, int sub, int x, int y, bool elite = false) =>
        _layout.Spawns.Add(new Spawn(k, (byte)sub, TilePos(x, y), elite));

    void Populate()
    {
        bool special = true;
        switch (_room.Kind)
        {
            case RoomKind.Portal:
                _layout.Spawns.Add(new Spawn(SpawnKind.Portal, 0, new Vector2(PortalX, PortalFoot)));
                int low = FloorRow + CellH - 1;
                Add(SpawnKind.Terminal, 0, PortalMid + 32, low);
                foreach (int d in new[] { 26, 62 })
                foreach (int s in new[] { -1, 1 }) Add(SpawnKind.Lamp, 0, PortalMid + s * d, d == 26 ? 49 : 30);
                if (_map.Start != _room) break;
                Add(SpawnKind.Weapon, (int)WeaponLoot.Starter(_rng), PortalMid - 32, low);
                Add(SpawnKind.Crate, 0, PortalMid - 40, low);
                Add(SpawnKind.Crate, 0, PortalMid + 42, low);
                break;
            case RoomKind.Vault:
                Add(SpawnKind.Ability, (int)_room.Reward, 14, 19);
                Add(SpawnKind.Weapon, (int)WeaponLoot.Roll(_rng, _room.Ring), 49, 19);
                foreach (int x in new[] { 14, 32, 49 }) Add(SpawnKind.Lamp, 0, x, 12);
                Species guard = _room.Ring switch { 0 => Species.Bulwark, 1 => Species.Stalker, _ => Species.Sentry };
                Add(SpawnKind.Creature, (int)guard, 20, FloorRow - 1, true);
                break;
            case RoomKind.Security:
                Add(SpawnKind.Ability, (int)_room.Reward, 49, 19);
                Add(SpawnKind.Crate, 0, 14, 19);
                Add(SpawnKind.Terminal, 0, 21, FloorRow - 1);
                foreach (int x in new[] { 14, 49 }) Add(SpawnKind.Lamp, 0, x, 12);
                for (int i = 0; i < 2 + _room.Ring; i++) Add(SpawnKind.Creature, (int)Species.Sentry, 40 + i * 5, FloorRow - 1);
                break;
            case RoomKind.Cache:
                Add(SpawnKind.Weapon, (int)WeaponLoot.Roll(_rng, 2), 14, 19);
                Add(SpawnKind.Module, _rng.Range(0, (int)Module.Count), 49, 19);
                Add(SpawnKind.Module, _rng.Range(0, (int)Module.Count), 24, FloorRow - 1);
                Add(SpawnKind.Lamp, 0, 32, 12);
                break;
            case RoomKind.Generator:
                Add(SpawnKind.Generator, 0, 21, FloorRow - 1);
                Add(SpawnKind.Module, _rng.Range(0, (int)Module.Count), 49, 19);
                Add(SpawnKind.Crate, 0, 14, 19);
                Add(SpawnKind.Creature, (int)Species.Sentry, 46, FloorRow - 1);
                foreach (int x in new[] { 32, 49 }) Add(SpawnKind.Lamp, 0, x, 12);
                break;
            case RoomKind.Core:
                Add(SpawnKind.Boss, 0, Hub, FloorRow - 1);
                break;
            default:
                special = false;
                break;
        }
        if (!special) PopulateNormal();
    }

    void PopulateNormal()
    {
        int area = _room.CW * _room.CH;
        var (dx, dy) = DoorTile(_room, _room.Exits[0]);
        bool[] reach = Reachability.Flood(_g, dx, dy);
        var ground = new List<(int X, int Y)>();
        var air = new List<(int X, int Y)>();
        var water = new List<(int X, int Y)>();
        for (int y = 4; y < _g.H - 2; y++)
        for (int x = 3; x < _g.W - 4; x++)
        {
            if (!reach[_g.Idx(x, y)] || NearDoor(x, y)) continue;
            Cell c = _g.At(x, y);
            if (c.Fluid == Fluid.Water && c.Level > 5 && _g.At(x, y - 1).Fluid == Fluid.Water) water.Add((x, y));
            else if (Reachability.Standable(_g, x, y) && c.Fluid == Fluid.None && _g.Solid(x, y + 1)) ground.Add((x, y));
            else if (c.Fluid == Fluid.None && Reachability.Fits(_g, x, y + 1)) air.Add((x, y));
        }
        if (ground.Count == 0) ground.Add(((int)(_layout.Hub.X / 8), (int)(_layout.Hub.Y / 8) - 1));
        if (air.Count == 0) air = ground;

        (Species S, float Weight)[] table = _room.Theme switch
        {
            Theme.Cavern => new[] { (Species.Skitter, 4f), (Species.Bulwark, 1.5f), (Species.Burrower, 2f), (Species.Mosshorn, 2f) },
            Theme.Fungal => new[] { (Species.Mosshorn, 4f), (Species.Skitter, 3f), (Species.VoltJelly, 2f), (Species.Burrower, 1f) },
            Theme.Flooded => new[] { (Species.VoltJelly, 4f), (Species.Skitter, 2f), (Species.Bulwark, 2f) },
            Theme.Ice => new[] { (Species.Rimewing, 4f), (Species.Bulwark, 1.5f), (Species.Stalker, 1.5f), (Species.Mosshorn, 1f) },
            Theme.Magma => new[] { (Species.Emberback, 4f), (Species.Burrower, 2f), (Species.Stalker, 2f) },
            Theme.Living => new[] { (Species.Phage, 5f), (Species.Burrower, 2f), (Species.Skitter, 1.5f) },
            _ => new[] { (Species.Sentry, 5f), (Species.Skitter, 1f), (Species.Stalker, 0.4f + _room.Ring) },
        };
        float total = table.Sum(t => t.Weight);
        int groups = area + 1 + _rng.Range(0, 2);
        for (int i = 0; i < groups; i++)
        {
            float r = _rng.Range(0f, total);
            Species s = table[^1].S;
            foreach (var (sp, w) in table)
            {
                if (r < w) { s = sp; break; }
                r -= w;
            }
            SpeciesInfo info = SpeciesInfo.Of(s);
            var spot = _rng.Pick(info.Flies ? air : ground);
            for (int n = _rng.Range(info.PackMin, info.PackMax + 1); n > 0; n--)
                Add(SpawnKind.Creature, (int)s, spot.X, spot.Y, _rng.Chance(0.04f * _room.Ring));
        }
        if (water.Count > 40)
            for (int i = 0; i < area + 1; i++)
            {
                var w = _rng.Pick(water);
                Add(SpawnKind.Creature, (int)Species.Eel, w.X, w.Y);
            }

        Flora flora = _room.Theme switch
        {
            Theme.Ice => Flora.FrostLily,
            Theme.Magma => Flora.FireBulb,
            Theme.Base => Flora.ShardBloom,
            Theme.Living => Flora.Bladder,
            _ => Flora.GlowCap,
        };
        for (int i = 0; i < (Built ? 2 : 7) * area; i++)
        {
            var p = _rng.Pick(ground);
            Flora f = _rng.Chance(0.72f) ? flora : (Flora)_rng.Range(0, (int)Flora.Count);
            Add(SpawnKind.Flora, (int)f, p.X, p.Y);
        }
        for (int i = 0; i < (Built ? 3 : 1) * area; i++)
        {
            var p = _rng.Pick(ground);
            Add(SpawnKind.Crate, 0, p.X, p.Y);
        }
        for (int i = 0; i < (Built ? 5 : 1) * area; i++)
        {
            var p = _rng.Pick(air);
            for (int k = 0; k < 40 && _g.Open(p.X, p.Y - 1); k++) p.Y--;
            Add(SpawnKind.Lamp, 0, p.X, p.Y);
        }
        if (_rng.Chance(0.3f))
        {
            var p = _rng.Pick(ground);
            Add(SpawnKind.Weapon, (int)WeaponLoot.Roll(_rng, _room.Ring), p.X, p.Y);
        }
        if (_rng.Chance(0.3f))
        {
            var p = _rng.Pick(ground);
            Add(SpawnKind.Module, _rng.Range(0, (int)Module.Count), p.X, p.Y);
        }
        if (Built && _rng.Chance(0.6f))
        {
            var p = _rng.Pick(ground);
            Add(SpawnKind.Terminal, 0, p.X, p.Y);
        }
    }

    bool NearDoor(int x, int y)
    {
        foreach (Exit e in _room.Exits)
        {
            var (dx, dy) = DoorTile(_room, e);
            if (Math.Abs(dx - x) < 11 && Math.Abs(dy - y) < 9) return true;
        }
        return false;
    }
}

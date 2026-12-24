using System.Numerics;
using Bounty.Core.Sim;

namespace Bounty.Core.World;

public enum SpawnKind : byte { Creature, Flora, Crate, Lamp, Terminal, Portal, Weapon, Module, Medkit, Ability, Boss }

public readonly record struct Spawn(SpawnKind Kind, byte Sub, Vector2 Pos, bool Elite = false);

public readonly record struct Gate(Ability Ability, float X0, float Y0, float X1, float Y1);

public sealed class RoomLayout
{
    public required TileGrid Grid;
    public readonly List<Spawn> Spawns = new();
    public readonly List<Gate> Gates = new();
    public Vector2 Hub;
}

/// Fills in a room's tiles. A skeleton of corridors and shafts connects every door; decoration is laid over it and the
/// result is checked with Reachability, retrying with fewer hazards when a door gets cut off.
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
    readonly float _hazard;
    bool Built => _room.Theme == Theme.Base;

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
        if (Built) CarveBase(); else CarveCavern();
        Border();
        for (int cy = 0; cy < _room.CH; cy++)
        for (int cx = 0; cx < _room.CW; cx++)
            Skeleton(cx, cy);
        if (_room.Kind != RoomKind.Normal) Chamber();
        else Decorate();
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

    void CarveBase()
    {
        Fill(0, 0, _g.W - 1, _g.H - 1, Mat.Hull);
        for (int cy = 0; cy < _room.CH; cy++)
        for (int cx = 0; cx < _room.CW; cx++)
        {
            int ox = cx * CellW, oy = cy * CellH;
            Fill(ox + 2, oy + 4, ox + CellW - 3, oy + FloorRow - 1, Mat.Empty);
            if (_room.Kind != RoomKind.Normal) continue;
            foreach (int row in new[] { 19, 11 })
            {
                Fill(ox + 2, oy + row, ox + CellW - 3, oy + row + 1, Mat.Hull);
                for (int i = 0, gaps = _rng.Range(2, 4); i < gaps; i++)
                {
                    int gx = ox + _rng.Range(5, CellW - 12);
                    Fill(gx, oy + row, gx + 6, oy + row + 1, Mat.Empty);
                    Fill(gx, oy + row, gx + 6, oy + row, Mat.Platform);
                    Fill(gx + 1, oy + row + 4, gx + 4, oy + row + 4, Mat.Platform);
                }
            }
            for (int i = 0; i < 4; i++)
            {
                int wx = ox + _rng.Range(8, CellW - 10), floor = _rng.Pick(new[] { 11, 19, FloorRow });
                Mat m = _rng.Chance(0.35f) ? Mat.Glass : Mat.Hull;
                int top = floor - 7 + (floor == 11 ? 1 : 0);
                Fill(wx, oy + top, wx + 1, oy + (m == Mat.Glass ? floor - 1 : floor - 5), m);
            }
        }
    }

    void Skeleton(int cx, int cy)
    {
        int ox = cx * CellW, oy = cy * CellH;
        bool left = Joined(cx, cy, Side.Left), right = Joined(cx, cy, Side.Right);
        bool up = Joined(cx, cy, Side.Up), down = Joined(cx, cy, Side.Down);

        if (left) Corridor(ox, oy, 0, Hub, true);
        if (right) Corridor(ox, oy, Hub, CellW - 1, false);
        Corridor(ox, oy, Hub - 6, Hub + 6, false, true);

        if (up)
        {
            Shaft(ox, oy, 0, FloorRow - 1);
            for (int r = 3, i = 0; r < FloorRow; r += 4, i++) Ledge(ox, oy + r, i % 2 == 0);
        }
        if (down)
        {
            Shaft(ox, oy, FloorRow, CellH - 1);
            Fill(ox + ShaftL, oy + FloorRow, ox + ShaftR, oy + FloorRow, Mat.Platform);
            Fill(ox + ShaftL, oy + CellH - 1, ox + ShaftR, oy + CellH - 1, Mat.Platform);
            Ledge(ox, oy + 31, true);
        }
    }

    void Ledge(int ox, int y, bool leftHalf)
    {
        int x = ox + ShaftL + (leftHalf ? 0 : 2);
        Fill(x, y, x + 3, y, Mat.Platform);
        for (int i = 0; i < 4; i++) _path.Add(_g.Idx(x + i, y));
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

    void Corridor(int ox, int oy, int x0, int x1, bool towardHub, bool flat = false)
    {
        int amp = flat || Built ? 0 : _rng.Range(-5, 6);
        for (int x = x0; x <= x1; x++)
        {
            float t = (x - x0) / (float)(x1 - x0);
            float env = MathF.Sin(MathF.Min(1, MathF.Max(0, (t - 0.2f) / 0.55f)) * MathF.PI);
            int floor = FloorRow + (int)MathF.Round(amp * env);
            int head = DoorH + (Built || x < 3 || x > CellW - 4 ? 0 : 1);
            Fill(ox + x, oy + floor - head, ox + x, oy + floor - 1, Mat.Empty);
            if (!_g.Solid(ox + x, oy + floor)) _g.SetMat(ox + x, oy + floor, Built || flat ? Mat.Hull : Mat.Rock);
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
                Fill(x, 23, x + 6, 23, Mat.Platform);
                Fill(x - 1, 19, x + 4, 19, Mat.Platform);
                Fill(x + 1, 15, x + 7, 15, Mat.Platform);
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
                int step = s == 0 ? x + 7 : x - 4;
                Fill(x, 20, x + 6, 20, Mat.Hull);
                Fill(step, 23, step + 3, 23, Mat.Platform);
            }
        }
        if (Joined(0, 0, Side.Up)) for (int r = 3, i = 0; r < FloorRow; r += 4, i++) Ledge(0, r, i % 2 == 0);
        if (Joined(0, 0, Side.Down)) Fill(ShaftL, FloorRow, ShaftR, FloorRow, Mat.Platform);
    }

    void PlaceGates()
    {
        const int T = TileGrid.Tile;
        foreach (Exit e in _room.Exits)
        {
            if (e.Gate == Ability.None) continue;
            var (dx, dy) = DoorTile(_room, e);
            float x0 = e.Side == Side.Left ? 0 : (dx + 1) * T;
            _layout.Gates.Add(new Gate(e.Gate, x0, (dy - DoorH + 1) * T, x0 + 2 * T, (dy + 1) * T));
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
            bool clear = true;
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
                Add(SpawnKind.Portal, 0, 22, FloorRow - 1);
                Add(SpawnKind.Terminal, 0, 42, FloorRow - 1);
                _layout.Hub = TilePos(26, FloorRow - 1);
                foreach (int x in new[] { 12, 24, 40, 52 }) Add(SpawnKind.Lamp, 0, x, 12);
                if (_map.Start == _room)
                {
                    Add(SpawnKind.Weapon, (int)WeaponLoot.Starter(_rng), 47, 19);
                    Add(SpawnKind.Crate, 0, 14, 19);
                }
                break;
            case RoomKind.Vault:
                Add(SpawnKind.Ability, (int)_room.Reward, 14, 19);
                Add(SpawnKind.Weapon, (int)WeaponLoot.Roll(_rng, _room.Ring), 49, 19);
                foreach (int x in new[] { 14, 32, 49 }) Add(SpawnKind.Lamp, 0, x, 12);
                Species guard = _room.Ring switch { 0 => Species.Bulwark, 1 => Species.Stalker, _ => Species.Sentry };
                Add(SpawnKind.Creature, (int)guard, 20, FloorRow - 1, true);
                break;
            case RoomKind.Cache:
                Add(SpawnKind.Weapon, (int)WeaponLoot.Roll(_rng, 2), 14, 19);
                Add(SpawnKind.Module, _rng.Range(0, (int)Module.Count), 49, 19);
                Add(SpawnKind.Module, _rng.Range(0, (int)Module.Count), 24, FloorRow - 1);
                Add(SpawnKind.Lamp, 0, 32, 12);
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
        if (ground.Count == 0) ground.Add(((int)(_layout.Hub.X / 8), FloorRow - 1));
        if (air.Count == 0) air = ground;

        (Species S, float Weight)[] table = _room.Theme switch
        {
            Theme.Cavern => new[] { (Species.Skitter, 4f), (Species.Bulwark, 1.5f), (Species.Burrower, 2f), (Species.Mosshorn, 2f) },
            Theme.Fungal => new[] { (Species.Mosshorn, 4f), (Species.Skitter, 3f), (Species.VoltJelly, 2f), (Species.Burrower, 1f) },
            Theme.Flooded => new[] { (Species.VoltJelly, 4f), (Species.Skitter, 2f), (Species.Bulwark, 2f) },
            Theme.Ice => new[] { (Species.Rimewing, 4f), (Species.Bulwark, 1.5f), (Species.Stalker, 1.5f), (Species.Mosshorn, 1f) },
            Theme.Magma => new[] { (Species.Emberback, 4f), (Species.Burrower, 2f), (Species.Stalker, 2f) },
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

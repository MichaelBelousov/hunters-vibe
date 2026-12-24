namespace Bounty.Core.World;

public enum CellEvent : byte { Steam, Quench, Melt, Ignite }

/// Cellular automaton for fluids, fire and phase changes. Every sideways transfer narrows a difference of two or more
/// levels, so pools always settle flat and then stop producing deltas.
public sealed class CellSim
{
    const int MaxLevelRun = 96;
    readonly TileGrid _g;
    readonly Rng _rng;
    readonly List<(CellEvent Ev, int X, int Y)> _events = new();
    int _step;

    public CellSim(TileGrid g, Rng rng)
    {
        _g = g;
        _rng = rng;
    }

    public List<(CellEvent Ev, int X, int Y)> Events => _events;

    static readonly (int X, int Y)[] N4 = { (0, 1), (1, 0), (-1, 0), (0, -1) };

    public int Step()
    {
        _step++;
        int moves = 0;
        bool leftFirst = (_step & 1) == 0;
        for (int y = _g.H - 1; y >= 0; y--)
        for (int k = 0; k < _g.W; k++)
        {
            int x = leftFirst ? k : _g.W - 1 - k;
            Cell c = _g.Cells[_g.Idx(x, y)];
            if (c.Fire > 0) StepFire(x, y, c);
            if (c.Fluid == Fluid.None) continue;
            if (c.Fluid == Fluid.Lava && (_step & 3) != 0) continue;
            if (React(x, y, c)) { moves++; continue; }
            moves += Flow(x, y, leftFirst);
        }
        return moves;
    }

    bool Accepts(int x, int y, Fluid f)
    {
        if (!_g.Open(x, y)) return false;
        Cell c = _g.At(x, y);
        return (c.Fluid == Fluid.None || c.Fluid == f) && c.Level < TileGrid.MaxLevel;
    }

    int Flow(int x, int y, bool leftFirst)
    {
        Cell c = _g.At(x, y);
        int level = c.Level, moved = 0;
        if (Accepts(x, y + 1, c.Fluid))
        {
            int below = _g.At(x, y + 1).Level;
            int n = Math.Min(level, TileGrid.MaxLevel - below);
            _g.SetFluid(x, y + 1, c.Fluid, below + n);
            level -= n;
            _g.SetFluid(x, y, c.Fluid, level);
            moved += n;
        }
        for (int s = 0; s < 2 && level > 1; s++)
        {
            int nx = x + ((s == 0) == leftFirst ? -1 : 1);
            if (!Accepts(nx, y, c.Fluid)) continue;
            int nl = _g.At(nx, y).Level;
            if (level - nl < 2) continue;
            int n = Math.Max(1, (level - nl) / 3);
            _g.SetFluid(nx, y, c.Fluid, nl + n);
            level -= n;
            _g.SetFluid(x, y, c.Fluid, level);
            moved += n;
        }
        if (moved == 0 && level > 1 && !Accepts(x, y + 1, c.Fluid))
            moved += Level(x, y, leftFirst ? -1 : 1, level) || Level(x, y, leftFirst ? 1 : -1, level) ? 1 : 0;
        return moved;
    }

    /// Evens out long shallow slopes by sending one unit along the row to the first cell at least two levels lower.
    bool Level(int x, int y, int dir, int level)
    {
        Fluid f = _g.At(x, y).Fluid;
        for (int i = 1; i <= MaxLevelRun; i++)
        {
            int nx = x + dir * i;
            Cell n = _g.At(nx, y);
            if (!_g.Open(nx, y) || (n.Fluid != f && n.Fluid != Fluid.None)) return false;
            if (n.Level > level - 2) continue;
            _g.SetFluid(nx, y, f, n.Level + 1);
            _g.SetFluid(x, y, f, level - 1);
            return true;
        }
        return false;
    }

    bool React(int x, int y, Cell c)
    {
        foreach (var (dx, dy) in N4)
        {
            int nx = x + dx, ny = y + dy;
            Cell n = _g.At(nx, ny);
            if (c.Fluid == Fluid.Water && n.Fluid == Fluid.Lava)
            {
                _g.SetFluid(x, y, Fluid.Water, c.Level - 2);
                _g.SetMat(nx, ny, Mat.Obsidian);
                _events.Add((CellEvent.Quench, nx, ny));
                return true;
            }
            if (c.Fluid != Fluid.Lava) continue;
            if (n.Mat == Mat.Ice)
            {
                Melt(nx, ny);
                return true;
            }
            if (n.Mat == Mat.Moss && n.Fire == 0) Ignite(nx, ny, 90);
        }
        return false;
    }

    public void Melt(int x, int y)
    {
        if (_g.At(x, y).Mat != Mat.Ice) return;
        _g.SetMat(x, y, Mat.Empty);
        _g.SetFluid(x, y, Fluid.Water, TileGrid.MaxLevel);
        _events.Add((CellEvent.Melt, x, y));
    }

    public void Ignite(int x, int y, int ticks)
    {
        Cell c = _g.At(x, y);
        if (!_g.In(x, y) || c.Fluid != Fluid.None) return;
        if (Mats.Has(c.Mat, MatFlags.Solid) && !Mats.Has(c.Mat, MatFlags.Flammable)) return;
        if (c.Fire == 0) _events.Add((CellEvent.Ignite, x, y));
        _g.SetFire(x, y, Math.Max(c.Fire, ticks));
    }

    void StepFire(int x, int y, Cell c)
    {
        bool doused = c.Fluid == Fluid.Water;
        foreach (var (dx, dy) in N4)
        {
            int nx = x + dx, ny = y + dy;
            Cell n = _g.At(nx, ny);
            if (n.Fluid == Fluid.Water && dy <= 0) doused = true;
            else if (n.Mat == Mat.Ice && _rng.Chance(0.08f)) Melt(nx, ny);
            else if (n.Mat == Mat.Moss && n.Fire == 0 && _rng.Chance(0.06f)) Ignite(nx, ny, 90);
        }
        if (doused)
        {
            _g.SetFire(x, y, 0);
            _events.Add((CellEvent.Steam, x, y));
            return;
        }
        _g.SetFire(x, y, c.Fire - 1);
        if (c.Fire <= 1 && Mats.Has(c.Mat, MatFlags.Flammable)) _g.SetMat(x, y, Mat.Empty);
    }

    bool Exposed(int x, int y)
    {
        foreach (var (dx, dy) in N4)
            if (_g.Open(x + dx, y + dy)) return true;
        return false;
    }

    /// Flood fill over connected water (up to maxWater cells) and conductive surfaces (within metalRange tiles).
    public void Conduct(int sx, int sy, int maxWater, int metalRange, HashSet<int> result)
    {
        var q = new Queue<(int X, int Y, int D)>();
        q.Enqueue((sx, sy, 0));
        for (int i = 0; i < _g.Cells.Length * 5 && q.Count > 0 && result.Count < maxWater; i++)
        {
            var (x, y, d) = q.Dequeue();
            if (!_g.In(x, y) || result.Contains(_g.Idx(x, y))) continue;
            Cell c = _g.At(x, y);
            bool water = c.Fluid == Fluid.Water && c.Level > 0;
            if (!water && !(Mats.Has(c.Mat, MatFlags.Conductive) && d < metalRange && Exposed(x, y))) continue;
            result.Add(_g.Idx(x, y));
            foreach (var (dx, dy) in N4) q.Enqueue((x + dx, y + dy, water ? 0 : d + 1));
        }
    }
}

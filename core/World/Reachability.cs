namespace Bounty.Core.World;

/// Conservative platforming solver: a 2x3 tile body, 4 tile jumps with 5 tiles of drift, no wall jumps, dashes or digging.
/// If it can get somewhere, a player with no upgrades can too.
public static class Reachability
{
    public const int Rise = 4, Drift = 5;

    static bool Passable(TileGrid g, int x, int y)
    {
        Cell c = g.At(x, y);
        return !Mats.Has(c.Mat, MatFlags.Solid) && c.Fluid != Fluid.Lava;
    }

    public static bool Fits(TileGrid g, int x, int y) =>
        Passable(g, x, y) && Passable(g, x + 1, y) && Passable(g, x, y - 1) &&
        Passable(g, x + 1, y - 1) && Passable(g, x, y - 2) && Passable(g, x + 1, y - 2);

    static bool Holds(TileGrid g, int x, int y) => g.In(x, y) && (g.Solid(x, y) || g.Rests(x, y));

    public static bool Standable(TileGrid g, int x, int y) =>
        Fits(g, x, y) && (Holds(g, x, y + 1) || Holds(g, x + 1, y + 1));

    /// Returns the tiles (index of the body's bottom-left tile) that can be visited from the start.
    public static bool[] Flood(TileGrid g, int sx, int sy)
    {
        int w = g.W, n = w * g.H;
        const int S = (Rise + 1) * (Drift + 1);
        var fits = new bool[n];
        var stand = new bool[n];
        for (int y = 0; y < g.H; y++)
        for (int x = 0; x < w; x++)
        {
            fits[y * w + x] = Fits(g, x, y);
            stand[y * w + x] = fits[y * w + x] && (Holds(g, x, y + 1) || Holds(g, x + 1, y + 1) || g.At(x, y).Fluid == Fluid.Water
                || g.At(x, y).Mat == Mat.Ladder || g.At(x + 1, y).Mat == Mat.Ladder);
        }
        var seen = new bool[n * S];
        var visited = new bool[n];
        var q = new Queue<int>();

        void Push(int x, int y, int up, int side)
        {
            if (!g.In(x, y) || !fits[y * w + x]) return;
            int i = y * w + x;
            if (stand[i]) (up, side) = (Rise, Drift);
            int k = i * S + up * (Drift + 1) + side;
            if (seen[k]) return;
            seen[k] = true;
            visited[i] = true;
            q.Enqueue(k);
        }

        Push(sx, sy, 0, 0);
        for (int iter = 0; iter < seen.Length && q.Count > 0; iter++)
        {
            int k = q.Dequeue(), i = k / S, x = i % w, y = i / w, up = k % S / (Drift + 1), side = k % (Drift + 1);
            if (stand[i])
            {
                Push(x - 1, y - 1, Rise, Drift);
                Push(x + 1, y - 1, Rise, Drift);
            }
            if (up > 0) Push(x, y - 1, up - 1, side);
            if (side > 0)
            {
                Push(x - 1, y, up, side - 1);
                Push(x + 1, y, up, side - 1);
            }
            Push(x, y + 1, 0, side);
        }
        return visited;
    }
}

using Bounty.Core.Net;
using Bounty.Core.Sim;
using Bounty.Core.World;
using Godot;

namespace Bounty;

/// The body of a shardback: balls that each move on their own and are held close to the next. The rules only know its box,
/// so this is for show.
public sealed class Crawler
{
    public const int Parts = 7;
    const float Spacing = 4.4f, Radius = 4, Reach = 2.5f, Step = 1 / 60f;
    const int MostSteps = 4, Drop = 2, TallestWall = 6, T = TileGrid.Tile;

    /// The head comes first.
    public readonly Vector2[] At = new Vector2[Parts];
    /// Away from the ground or wall that each ball is on.
    public readonly Vector2[] Up = new Vector2[Parts];
    readonly Vector2[] _vel = new Vector2[Parts];
    readonly float[] _wall = new float[Parts];
    /// Which way each ball is going, from -1 for left to 1.
    readonly float[] _side = new float[Parts];
    float _left;
    bool _placed;

    public bool Left(int part) => _side[part] < 0;

    /// How far the crystals have grown back.
    public float Grown { get; private set; } = 1;

    public void Advance(TileGrid grid, Ghost g, Vector2 pos, float stride, float scale, float dt)
    {
        if (g.Has(EntFlags.Frozen)) return;
        Grown = (AiState)g.Anim == AiState.Recover ? 0 : MathF.Min(1, Grown + dt * 2.5f);
        if (!_placed || pos.DistanceTo(At[Parts / 2]) > 64)
        {
            Array.Fill(_side, g.Left ? -1 : 1);
            for (int i = 0; i < Parts; i++) (At[i], _vel[i], Up[i], _wall[i]) = (Slot(grid, g, pos, i, stride, scale), Vector2.Zero, Vector2.Up, 0);
            _placed = true;
        }
        _left = MathF.Min(_left + dt, MostSteps * Step);
        for (int n = 0; n < MostSteps && _left >= Step; n++, _left -= Step) Move(grid, g, pos, stride, scale);
    }

    void Move(TileGrid grid, Ghost g, Vector2 pos, float stride, float scale)
    {
        float side = g.Left ? -1 : 1;
        bool climbing = !g.Has(EntFlags.Ground) && grid.Solid(Tile(pos.X + side * 17 * scale), Tile(pos.Y + 2));
        for (int i = 0; i < Parts; i++)
        {
            // The front starts up a wall first and the rest follows.
            _wall[i] = Mathf.MoveToward(_wall[i], climbing ? 1 : 0, Step * (9 - i));
            // To turn around, the head doubles back over the body and takes it along.
            if (i == 0 || MathF.Abs(_side[i - 1] - _side[i]) > 0.7f || _side[i - 1] == side) _side[i] = Mathf.MoveToward(_side[i], side, Step * 9);
            // Each is as quick as it likes.
            float pull = 170 + i * 37 % 5 * 24;
            _vel[i] += ((Slot(grid, g, pos, i, stride, scale) - At[i]) * pull - _vel[i] * 19) * Step;
            At[i] += _vel[i] * Step;
        }
        float most = Spacing * scale * 1.35f, least = Spacing * scale * 0.6f;
        for (int i = 1; i < Parts; i++)
        {
            Vector2 d = At[i] - At[i - 1];
            float len = d.Length();
            if (len < 0.01f || len >= least && len <= most) continue;
            Vector2 fix = d * ((Math.Clamp(len, least, most) - len) / len / 2);
            At[i] += fix;
            At[i - 1] -= fix;
        }
        for (int i = 0; i < Parts; i++)
        {
            Vector2 along = At[Math.Max(0, i - 1)] - At[Math.Min(Parts - 1, i + 1)], flat = Vector2.Up.Lerp(new Vector2(-side, 0), _wall[i]);
            Vector2 up = along.Orthogonal();
            if (up.Dot(flat) < 0) up = -up;
            up = along.Length() < Spacing ? flat : up.Normalized() + flat;
            Up[i] = Up[i].Lerp(up.Normalized(), 0.18f).Normalized();
        }
    }

    /// Where a ball wants to be: in line along the ground, or up the wall with the ends still on the floor or already on top.
    Vector2 Slot(TileGrid grid, Ghost g, Vector2 pos, int i, float stride, float scale)
    {
        float side = g.Left ? -1 : 1, r = Radius * scale, back = (i - (Parts - 1) / 2f) * Spacing * scale;
        float wave = stride * MathF.Tau * 2 - i * 1.05f, lift = MathF.Max(0, MathF.Sin(wave)) * Reach * scale;
        back += MathF.Cos(wave) * 0.9f * scale;
        float feet = pos.Y + SpeciesInfo.Of(Species.Shardback).HalfH * scale;

        float x = pos.X - _side[i] * back, over = (1 - MathF.Abs(_side[i])) * (Parts - i) * 1.6f * scale;
        var level = new Vector2(x, Ground(grid, x, feet) - r - lift - over);
        if (_wall[i] <= 0) return level;

        float face = side > 0 ? Tile(pos.X + 17 * scale) * T : (Tile(pos.X - 17 * scale) + 1) * T;
        var climb = new Vector2(face - side * (r + lift), pos.Y + back);
        over = climb.Y - (Ground(grid, pos.X, feet) - r);
        if (over > 0) climb = new Vector2(face - side * (r + over), climb.Y - over - lift);
        int column = Tile(face + side), row = Tile(pos.Y + 2);
        for (int k = 0; k < TallestWall && grid.Solid(column, row - 1); k++) row--;
        over = row * T - r - climb.Y;
        if (over > 0) climb = new Vector2(face - side * (r - over), climb.Y + over - lift);
        return level.Lerp(climb, _wall[i]);
    }

    /// Height of the ground in this column, close to the height of its feet.
    static float Ground(TileGrid grid, float x, float feet)
    {
        int cx = Tile(x), floor = (int)MathF.Round(feet / T), k = 0;
        if (Holds(floor - 1)) while (k > -Drop && Holds(floor + k - 1)) k--;
        else while (k < Drop && !Holds(floor + k)) k++;
        return (floor + k) * T;

        bool Holds(int y) => grid.Solid(cx, y) || Mats.Has(grid.At(cx, y).Mat, MatFlags.OneWay);
    }

    static int Tile(float v) => (int)MathF.Floor(v / T);
}

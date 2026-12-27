using Bounty.Core.World;
using Godot;

namespace Bounty;

/// Per-tile light that floods through air and dies inside rock, so dug tunnels, lava and muzzle flashes all light correctly.
public sealed class LightMap
{
    readonly TileGrid _g;
    readonly Vector3[] _l;
    readonly byte[] _px;
    readonly Vector3 _ambient;
    readonly Image _img;
    public readonly ImageTexture Tex;

    public LightMap(TileGrid g, Vector3 ambient)
    {
        _g = g;
        _ambient = ambient;
        _l = new Vector3[g.W * g.H];
        _px = new byte[g.W * g.H * 4];
        _img = Image.CreateEmpty(g.W, g.H, false, Image.Format.Rgba8);
        Tex = ImageTexture.CreateFromImage(_img);
    }

    public float Pulse { get; set; } = -1;

    /// Two-beat heartbeat that travels outward through living walls.
    static float Beat(float phase)
    {
        float t = phase - MathF.Floor(phase);
        return MathF.Exp(-MathF.Pow((t - 0.22f) / 0.09f, 2)) + 0.6f * MathF.Exp(-MathF.Pow((t - 0.52f) / 0.11f, 2));
    }

    public void Begin()
    {
        for (int i = 0; i < _l.Length; i++)
        {
            Cell c = _g.Cells[i];
            Vector3 v = _ambient;
            if (c.Fluid == Fluid.Lava) v = new Vector3(1.25f, 0.55f, 0.2f);
            if (c.Fire > 0) v = new Vector3(1.35f, 0.75f, 0.3f);
            if (c.Mat == Mat.Crystal) v = v.Max(new Vector3(0.42f, 0.2f, 0.5f));
            if (c.Mat == Mat.Energy) v = new Vector3(0.45f, 1.1f, 1.25f);
            if (Pulse >= 0 && c.Mat == Mat.Flesh)
                v += new Vector3(0.15f, 0.045f, 0.06f) * Beat(Pulse * 0.16f - (i % _g.W + i / _g.W * 1.4f) * 0.012f);
            _l[i] = v;
        }
    }

    /// Lights the four tiles around a point by how near they are, so that a light that moves does not jump from tile to tile.
    public void Add(Vector2 at, Color c, float power)
    {
        Vector2 p = at / 8;
        int hx = (int)MathF.Floor(p.X), hy = (int)MathF.Floor(p.Y);
        if (!_g.In(hx, hy)) return;
        int x0 = (int)MathF.Floor(p.X - 0.5f), y0 = (int)MathF.Floor(p.Y - 0.5f);
        for (int y = y0; y < y0 + 2; y++)
        for (int x = x0; x < x0 + 2; x++)
        {
            if (!_g.In(x, y) || (_g.Solid(x, y) && (x, y) != (hx, hy))) continue;
            float far = p.DistanceTo(new Vector2(x + 0.5f, y + 0.5f));
            int i = y * _g.W + x;
            _l[i] = _l[i].Max(new Vector3(c.R, c.G, c.B) * (power * MathF.Pow(0.94f, far)));
        }
    }

    void Pull(int i, int j, float keep) => _l[i] = _l[i].Max(_l[j] * keep);

    public void Finish()
    {
        int w = _g.W, h = _g.H;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                float k = Keep(i);
                if (x > 0) Pull(i, i - 1, k);
                if (y > 0) Pull(i, i - w, k);
                if (x > 0 && y > 0) Pull(i, i - w - 1, k * k * 1.03f);
                if (x < w - 1 && y > 0) Pull(i, i - w + 1, k * k * 1.03f);
            }
            for (int y = h - 1; y >= 0; y--)
            for (int x = w - 1; x >= 0; x--)
            {
                int i = y * w + x;
                float k = Keep(i);
                if (x < w - 1) Pull(i, i + 1, k);
                if (y < h - 1) Pull(i, i + w, k);
                if (x < w - 1 && y < h - 1) Pull(i, i + w + 1, k * k * 1.03f);
                if (x > 0 && y < h - 1) Pull(i, i + w - 1, k * k * 1.03f);
            }
        }
        for (int i = 0; i < _l.Length; i++)
        {
            _px[i * 4] = (byte)(Math.Clamp(_l[i].X, 0, 1) * 255);
            _px[i * 4 + 1] = (byte)(Math.Clamp(_l[i].Y, 0, 1) * 255);
            _px[i * 4 + 2] = (byte)(Math.Clamp(_l[i].Z, 0, 1) * 255);
            _px[i * 4 + 3] = 255;
        }
        _img.SetData(w, h, false, Image.Format.Rgba8, _px);
        Tex.Update(_img);
    }

    float Keep(int i)
    {
        Cell c = _g.Cells[i];
        if (c.Fluid == Fluid.Water) return 0.86f;
        return !Mats.Has(c.Mat, MatFlags.Solid) || c.Mat is Mat.Glass or Mat.Energy ? 0.94f : c.Mat is Mat.Ice or Mat.Crystal ? 0.82f : 0.74f;
    }
}

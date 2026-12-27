using Bounty.Core;
using Bounty.Core.Art;
using Bounty.Core.Net;
using Bounty.Core.Sim;
using Bounty.Core.World;
using Godot;
using Side = Bounty.Core.World.Side;
using Theme = Bounty.Core.World.Theme;
using V2 = System.Numerics.Vector2;

namespace Bounty;

public partial class Canvas : Node2D
{
    public Action<Canvas>? Paint;
    public override void _Draw() => Paint?.Invoke(this);
}

/// Draws the room the client is in. Layers, back to front: backdrop, terrain, entities, fluids and fire, light, glow.
public partial class WorldView : Node2D
{
    const int Chunk = 16, T = TileGrid.Tile;
    public static readonly Vector2 View = new(480, 270);

    sealed class ChunkTex
    {
        public required byte[] Px;
        public required Image Img;
        public required ImageTexture Tex;
        public bool Dirty;
    }

    struct Particle
    {
        public Vector2 Pos, Vel;
        public float Life, Max, Gravity, Size;
        public Color Color;
        public bool Glow;
    }

    sealed class Live
    {
        public Fx Fx;
        public float Age;
        public int Seed;
    }

    static readonly Dictionary<Theme, ImageTexture> Backdrops = new();

    readonly GameClient _c;
    ClientRoom? _room;
    ChunkTex[,] _chunks = new ChunkTex[0, 0];
    TerrainPainter _painter = null!;
    LightMap _light = null!;
    byte[] _cellPx = Array.Empty<byte>();
    Image _cellImg = null!;
    ImageTexture _cellTex = null!;
    readonly List<Particle> _parts = new();
    readonly List<Live> _live = new();
    readonly Random _rand = new(5);
    readonly List<(int X, int Y, int Length)> _roots = new();
    readonly Blob _blob = new();
    ImageTexture? _blobBody, _blobLips;
    float _mouth, _lie;
    Canvas _back = null!, _terrain = null!, _ents = null!, _glow = null!;
    Sprite2D _fluid = null!, _dark = null!;
    float _time, _shake, _fade;
    /// The camera, the whole pixel it is drawn from, and how far that is from the player's.
    Vector2 _cam, _origin, _lead;
    readonly Dictionary<ushort, float> _strides = new();
    readonly Dictionary<ushort, Crawler> _crawlers = new();
    bool _snapCam = true;

    public WorldView(GameClient c) => _c = c;
    public Vector2 Mouse { get; set; }
    /// Where on the screen the player was last drawn.
    public Vector2 SelfPixel { get; private set; }
    public Vector2 CameraOrigin => _origin;
    /// What this player's own scanner is on, how far it is, and for how long that has not changed.
    public (string Name, float Progress, float Age)? Scan { get; private set; }
    /// Holds the camera still. Entering a new room still moves it there.
    public bool Frozen { get; set; }

    static Vector2 G(V2 v) => new(v.X, v.Y);

    public override void _Ready()
    {
        _back = Layer(PaintBack);
        _back.TextureRepeat = TextureRepeatEnum.Enabled;
        _terrain = Layer(PaintTerrain);
        _ents = Layer(PaintEntities);
        _fluid = Overlay("fluid");
        _dark = Overlay("light");
        _glow = Layer(PaintGlow);
    }

    Canvas Layer(Action<Canvas> paint)
    {
        var n = new Canvas { Paint = paint };
        AddChild(n);
        return n;
    }

    Sprite2D Overlay(string shader)
    {
        var s = new Sprite2D
        {
            Centered = false, Scale = new Vector2(T, T),
            Material = new ShaderMaterial { Shader = GD.Load<Shader>($"res://src/shaders/{shader}.gdshader") },
        };
        AddChild(s);
        return s;
    }

    static Vector3 Ambient(Theme t) => t switch
    {
        Theme.Base => new Vector3(0.36f, 0.38f, 0.46f),
        Theme.Magma => new Vector3(0.42f, 0.28f, 0.27f),
        Theme.UnoxVein => new Vector3(0.44f, 0.32f, 0.38f),
        Theme.Ice => new Vector3(0.34f, 0.42f, 0.55f),
        Theme.Fungal => new Vector3(0.28f, 0.42f, 0.38f),
        _ => new Vector3(0.33f, 0.33f, 0.46f),
    };

    void Load(ClientRoom room)
    {
        _room = room;
        TileGrid g = room.Grid;
        _painter = new TerrainPainter(room.Theme, Rng.Hash(17, room.World, room.Id));
        _light = new LightMap(g, Ambient(room.Theme));
        _chunks = new ChunkTex[(g.W + Chunk - 1) / Chunk, (g.H + Chunk - 1) / Chunk];
        byte[][] painted = _painter.Chunks(g, Chunk);
        for (int cy = 0; cy < _chunks.GetLength(1); cy++)
        for (int cx = 0; cx < _chunks.GetLength(0); cx++)
        {
            byte[] px = painted[cy * _chunks.GetLength(0) + cx];
            Image img = Image.CreateFromData(Chunk * T, Chunk * T, false, Image.Format.Rgba8, px);
            _chunks[cx, cy] = new ChunkTex { Px = px, Img = img, Tex = ImageTexture.CreateFromImage(img) };
        }
        _cellPx = new byte[g.W * g.H * 4];
        _cellImg = Image.CreateEmpty(g.W, g.H, false, Image.Format.Rgba8);
        _cellTex = ImageTexture.CreateFromImage(_cellImg);
        UploadCells();
        _fluid.Texture = _cellTex;
        var fm = (ShaderMaterial)_fluid.Material;
        fm.SetShaderParameter("cells", _cellTex);
        fm.SetShaderParameter("tiles", new Vector2(g.W, g.H));
        _dark.Texture = _light.Tex;
        var lm = (ShaderMaterial)_dark.Material;
        lm.SetShaderParameter("light", _light.Tex);
        lm.SetShaderParameter("pixels", new Vector2(g.W * T, g.H * T));
        _roots.Clear();
        if (room.Theme == Theme.UnoxVein)
            for (int y = 1; y < g.H - 4; y++)
            for (int x = 1; x < g.W - 1; x++)
            {
                ulong h = Rng.Hash(91, x, y, room.Id);
                if (h % 5 < 2 && g.Solid(x, y) && !g.Solid(x, y + 1) && !g.Solid(x, y + 2)) _roots.Add((x, y, 5 + (int)(h >> 8) % 15));
            }
        _parts.Clear();
        _live.Clear();
        _strides.Clear();
        _crawlers.Clear();
        _snapCam = true;
        _fade = 1;
    }

    void UploadCells()
    {
        TileGrid g = _room!.Grid;
        for (int i = 0; i < g.Cells.Length; i++)
        {
            Cell c = g.Cells[i];
            _cellPx[i * 4] = (byte)c.Fluid;
            _cellPx[i * 4 + 1] = c.Level;
            _cellPx[i * 4 + 2] = c.Fire;
            _cellPx[i * 4 + 3] = 255;
        }
        _cellImg.SetData(g.W, g.H, false, Image.Format.Rgba8, _cellPx);
        _cellTex.Update(_cellImg);
    }

    void ApplyTiles()
    {
        if (_c.ChangedTiles.Count == 0) return;
        TileGrid g = _room!.Grid;
        foreach (int i in _c.ChangedTiles)
        {
            int tx = i % g.W, ty = i / g.W;
            for (int y = ty - 2; y <= ty + 2; y++)
            for (int x = tx - 2; x <= tx + 2; x++)
            {
                if (!g.In(x, y)) continue;
                ChunkTex c = _chunks[x / Chunk, y / Chunk];
                _painter.Tile(g, x, y, c.Px, Chunk * T, x % Chunk * T, y % Chunk * T);
                c.Dirty = true;
            }
        }
        _c.ChangedTiles.Clear();
        foreach (ChunkTex c in _chunks)
        {
            if (!c.Dirty) continue;
            c.Dirty = false;
            c.Img.SetData(Chunk * T, Chunk * T, false, Image.Format.Rgba8, c.Px);
            c.Tex.Update(c.Img);
        }
        UploadCells();
    }

    public Vector2 SelfPos => G(_c.Shown);

    public void Advance(float dt)
    {
        if (_c.Room == null) return;
        if (_c.Room != _room) Load(_c.Room);
        _time += dt;
        if (Scan is { } s) Scan = s with { Age = s.Age + dt };
        _fade = MathF.Max(0, _fade - dt * 4);
        ApplyTiles();
        TakeFx();
        for (int i = _live.Count - 1; i >= 0; i--)
            if ((_live[i].Age += dt) > 0.6f) _live.RemoveAt(i);
        for (int i = _parts.Count - 1; i >= 0; i--)
        {
            Particle p = _parts[i];
            p.Life -= dt;
            p.Vel.Y += p.Gravity * dt;
            p.Pos += p.Vel * dt;
            _parts[i] = p;
            if (p.Life <= 0) _parts.RemoveAt(i);
        }
        AmbientParticles();
        foreach (Ghost g in _room!.Ghosts.Values)
            if (g.Kind == EntKind.Creature)
            {
                _strides[g.Id] = _strides.GetValueOrDefault(g.Id) + dt * (SpeciesInfo.Of((Species)g.Sub).Flies ? 1.3f : MathF.Min(1.6f, 0.35f + g.Vel.Length() * 0.5f));
                if ((Species)g.Sub != Species.Shardback) continue;
                if (!_crawlers.TryGetValue(g.Id, out Crawler? c)) _crawlers[g.Id] = c = new Crawler();
                c.Advance(_room.Grid, g, G(g.Pos), _strides[g.Id], g.Has(EntFlags.Elite) ? 1.35f : 1, dt);
            }
        MoveCamera(dt);
        SelfPixel = SelfPos.Round() - _origin;
        Illuminate();
        foreach (Canvas c in new[] { _back, _terrain, _ents, _glow }) c.QueueRedraw();
    }

    void MoveCamera(float dt)
    {
        if (Frozen && !_snapCam) return;
        var size = new Vector2(_room!.Grid.W * T, _room.Grid.H * T);
        Vector2 look = (Mouse - View / 2) * (_c.Scoped ? 1.1f : 0.22f);
        Vector2 goal = (_c.Alive ? SelfPos : _cam + View / 2) + (_c.Alive ? look : Vector2.Zero) - View / 2;
        goal.X = size.X <= View.X ? (size.X - View.X) / 2 : Math.Clamp(goal.X, 0, size.X - View.X);
        goal.Y = size.Y <= View.Y ? (size.Y - View.Y) / 2 : Math.Clamp(goal.Y, 0, size.Y - View.Y);
        Vector2 before = _cam;
        _cam = _snapCam ? goal : _cam.Lerp(goal, 1 - MathF.Exp(-10 * dt));
        if (_snapCam || !_c.Alive) (_origin, _lead) = (_cam.Round(), (_cam - SelfPos).Round());
        else
            for (int i = 0; i < 2; i++)
            {
                float pixel = Scroll(_cam[i], _cam[i] - before[i], SelfPos[i], _origin[i], i);
                _origin[i] = size[i] <= View[i] ? pixel : Math.Clamp(pixel, 0, size[i] - View[i]);
            }
        if (_c.Alive) _snapCam = false;
        _shake = MathF.Max(0, _shake - dt * 14);
        var j = new Vector2(_rand.NextSingle() - 0.5f, _rand.NextSingle() - 0.5f) * _shake;
        Position = -(_origin + j.Round());
    }

    /// Scrolls in step with the player, who would otherwise shake by a pixel whenever the two round differently, but never
    /// against the way the camera is going.
    float Scroll(float cam, float by, float self, float at, int axis)
    {
        const float slack = 0.75f, stray = 1.5f;
        if (MathF.Abs(cam - self - _lead[axis]) > slack) _lead[axis] = MathF.Round(cam - self);
        float next = MathF.Round(self) + _lead[axis];
        return (next - at) * by <= 0 && MathF.Abs(at - cam) <= stray ? at : next;
    }

    void Illuminate()
    {
        _light.Pulse = _room!.Theme == Theme.UnoxVein ? _time : -1;
        _light.Begin();
        foreach (Ghost g in _room!.Ghosts.Values)
        {
            Vector2 p = G(g.Pos);
            switch (g.Kind)
            {
                case EntKind.Player: _light.Add(g.Id == _room.SelfId ? SelfPos : p, new Color(1, 0.95f, 0.85f), 1.35f); break;
                case EntKind.Lamp: _light.Add(p, _room.Theme == Theme.UnoxVein ? new Color(1, 0.62f, 0.42f) : new Color(1, 0.93f, 0.72f), 1.5f); break;
                case EntKind.Portal when g.Sub != (int)PortalState.Off:
                    float glow = (PortalState)g.Sub switch
                    {
                        PortalState.Open => 1.1f + 0.12f * MathF.Sin(_time * 3), PortalState.Used => 1.15f + 0.3f * MathF.Sin(_time * 1.7f) * MathF.Sin(_time * 4.1f),
                        PortalState.Spent => 0.4f + 0.1f * MathF.Sin(_time * 2.3f), _ => Flicker() ? 0.8f : 0.3f,
                    };
                    for (int i = 0; i < 6; i++) _light.Add(p + Vector2.FromAngle(i * MathF.Tau / 6) * new Vector2(25, 36), Hue((PortalState)g.Sub), glow);
                    break;
                case EntKind.Generator: _light.Add(p, g.Sub == 0 ? new Color(1, 0.3f, 0.25f) : new Color(0.75f, 0.5f, 1), g.Sub == 0 ? 0.4f : 1.2f); break;
                case EntKind.Terminal: _light.Add(p, new Color(0.4f, 1, 0.6f), 0.7f); break;
                case EntKind.Shot: _light.Add(p, ShotLight((ShotKind)g.Sub), 0.6f); break;
                case EntKind.Flora: _light.Add(p, FloraLight((Flora)g.Sub), 0.5f); break;
                case EntKind.Pickup when (PickupKind)g.Sub is PickupKind.Weapon or PickupKind.Ability or PickupKind.Part: _light.Add(p, new Color(0.8f, 0.9f, 1), 0.7f); break;
                case EntKind.Creature when (Species)g.Sub is Species.VoltJelly or Species.Emberback:
                    _light.Add(p, (Species)g.Sub == Species.VoltJelly ? new Color(0.5f, 0.8f, 1) : new Color(1, 0.55f, 0.2f), 0.7f);
                    break;
                case EntKind.Creature when (Species)g.Sub == Species.Shardback: _light.Add(p, new Color(0.85f, 0.5f, 1), (AiState)g.Anim switch { AiState.Recover => 0.15f, AiState.Windup => 1.2f, _ => 0.6f }); break;
                case EntKind.Creature when (Species)g.Sub == Species.Unoxcyte: _light.Add(p, new Color(1, 0.42f, 0.36f), 1.1f); break;
                case EntKind.Lock: _light.Add(p, new Color(1, 0.16f, 0.13f), (1.25f + 0.35f * MathF.Sin(_time * 5)) * g.Anim / 255f); break;
                case EntKind.Boss: _light.Add(p, new Color(1, 0.6f, 0.35f), 1.1f); break;
                case EntKind.Bank: _light.Add(p, new Color(1, 0.8f, 0.6f), 0.7f); break;
            }
            if (g.Has(EntFlags.Burning)) _light.Add(p, new Color(1, 0.6f, 0.2f), 0.9f);
        }
        foreach (Live l in _live)
        {
            float k = 1 - l.Age / 0.35f;
            if (k <= 0) continue;
            Color? c = l.Fx.Kind switch
            {
                FxKind.Explosion or FxKind.Fireball => new Color(1.6f, 1.1f, 0.6f),
                FxKind.Muzzle => new Color(0.9f, 0.75f, 0.4f) * (l.Age < 0.06f ? 1 : 0),
                FxKind.Arc or FxKind.Pulse => new Color(0.5f, 0.8f, 1.2f) * (l.Age < 0.12f ? 1 : 0),
                FxKind.Beam => new Color(1, 0.35f, 0.3f) * (l.Age < 0.05f ? 1 : 0),
                FxKind.Frost => new Color(0.5f, 0.85f, 1.1f) * (l.Age < 0.05f ? 1 : 0),
                FxKind.Teleport => new Color(0.9f, 0.6f, 1.3f),
                _ => null,
            };
            if (c is not { } col) continue;
            _light.Add(G(l.Fx.A), col, k);
            if (l.Fx.Kind is FxKind.Beam or FxKind.Arc or FxKind.Frost) _light.Add(G(l.Fx.B), col, k);
        }
        _light.Finish();
    }

    static Color ShotLight(ShotKind s) => s switch
    {
        ShotKind.IceShard or ShotKind.WallSeed => new Color(0.5f, 0.8f, 1),
        ShotKind.Shard => new Color(0.85f, 0.5f, 1),
        ShotKind.Swap => new Color(0.8f, 0.5f, 1.2f),
        ShotKind.Disc => new Color(0.5f, 1, 0.5f),
        ShotKind.Flame => new Color(1.4f, 0.8f, 0.35f),
        _ => new Color(1, 0.7f, 0.35f),
    };

    static Color FloraLight(Flora f) => f switch
    {
        Flora.GlowCap => new Color(0.4f, 1, 0.85f), Flora.FireBulb => new Color(1, 0.6f, 0.2f), Flora.FrostLily => new Color(0.6f, 0.85f, 1), Flora.Bladder => new Color(1, 0.5f, 0.55f), _ => new Color(0.85f, 0.5f, 1),
    };

    float R(float lo, float hi) => lo + (hi - lo) * _rand.NextSingle();

    void Burst(Vector2 at, int n, float speed, Color c, float life, float gravity = 300, bool glow = false, float size = 1, Vector2 bias = default)
    {
        for (int i = 0; i < n && _parts.Count < 900; i++)
        {
            float a = R(0, MathF.Tau), s = R(0.2f, 1) * speed, l = R(0.5f, 1) * life;
            _parts.Add(new Particle { Pos = at, Vel = new Vector2(MathF.Cos(a), MathF.Sin(a)) * s + bias, Life = l, Max = l, Gravity = gravity, Color = c, Glow = glow, Size = size });
        }
    }

    static readonly Color Smoke = new(0.42f, 0.42f, 0.48f), Hot = new(1, 0.75f, 0.35f), Steam = new(0.8f, 0.88f, 0.95f), Volt = new(0.65f, 0.9f, 1);

    void TakeFx()
    {
        foreach (Fx f in _c.Fx)
        {
            Vector2 a = G(f.A), b = G(f.B);
            _live.Add(new Live { Fx = f, Seed = _rand.Next() });
            switch (f.Kind)
            {
                case FxKind.Scan when f.P > 0 && a.DistanceTo(G(_c.Move.Pos)) < 24 && Scanned(b) is { } g:
                    float done = (f.P - 1) / 254f;
                    string name = LogEntry.Of(g.Kind, g.Sub, g.A).Name;
                    if (done < 1 || Scan is not { Progress: 1 } was || was.Name != name) Scan = (name, done, 0);
                    break;
                case FxKind.Spark: Burst(a, 5, 110, Hot, 0.25f, 300, true); break;
                case FxKind.Deflect: Burst(a, 7, 130, Volt, 0.25f, 100, true); break;
                case FxKind.Blood: Burst(a, 6, 80, new Color(0.62f, 0.2f, 0.42f), 0.5f, 420, false, 1, b * 60); break;
                case FxKind.Death: Burst(a, 22, 130, new Color(0.7f, 0.3f, 0.42f), 0.8f, 380, false, 2); break;
                case FxKind.Steam: Burst(a, 2, 14, Steam, 0.9f, -60, false, 2); break;
                case FxKind.Splash: Burst(a, 12, 90, new Color(0.55f, 0.8f, 0.95f), 0.5f, 420, false, 1, new Vector2(0, -70)); break;
                case FxKind.Shatter: Burst(a, 6, 90, Smoke, 0.6f, 420, false, 2); break;
                case FxKind.Dust: Burst(a, 6, 50, new Color(0.5f, 0.42f, 0.36f), 0.5f, 60, false, 2, new Vector2(0, -20)); break;
                case FxKind.Heal: Burst(a, 10, 40, new Color(0.45f, 1, 0.55f), 0.7f, -80, true); break;
                case FxKind.Thrust: Burst(a, 14, 60, Hot, 0.35f, 0, true, 2, new Vector2(0, 130)); break;
                case FxKind.Teleport: Burst(a, 40, 140, new Color(0.8f, 0.55f, 1), 0.7f, 0, true); break;
                case FxKind.Explosion or FxKind.Fireball:
                    _shake = MathF.Max(_shake, f.B.X * 0.13f);
                    Burst(a, 16, 190, Hot, 0.5f, 260, true, 2);
                    Burst(a, 14, 60, Smoke, 1.1f, -30, false, 3);
                    break;
                case FxKind.Frost:
                    Burst(a.Lerp(b, R(0.1f, 1)), 1, 16, Steam, 0.4f, 20, true);
                    if (_rand.Next(2) == 0) Burst(b, 1, 30, new Color(0.65f, 0.9f, 1), 0.5f, 90, true);
                    break;
                case FxKind.Beam: if (_rand.Next(3) == 0) Burst(b, 2, 90, Hot, 0.3f, 300, true); break;
            }
        }
        _c.Fx.Clear();
    }

    void AmbientParticles()
    {
        foreach (Ghost g in _room!.Ghosts.Values)
        {
            Vector2 p = G(g.Pos);
            if (g.Has(EntFlags.Burning) && _rand.Next(2) == 0) Burst(p + new Vector2(R(-6, 6), R(-6, 6)), 1, 10, R(0, 1) > 0.5f ? Hot : new Color(1, 0.4f, 0.15f), 0.4f, -160, true, 2);
            if (g.Id == _room.SelfId ? _c.Move.Jet : g.Has(EntFlags.Jet))
            {
                Vector2 back = (g.Id == _room.SelfId ? SelfPos : p) + new Vector2(0, 5);
                for (int i = -1; i <= 1; i += 2) Burst(back + new Vector2(i * 3, 0), 1, 14, _rand.Next(2) == 0 ? Hot : new Color(1, 0.4f, 0.15f), 0.3f, 60, true, 2, new Vector2(0, 150));
            }
            if (g.Kind == EntKind.Shot && (ShotKind)g.Sub == ShotKind.Flame) Burst(p, 1, 18, _rand.Next(2) == 0 ? Hot : new Color(1, 0.4f, 0.15f), 0.35f, -120, true, 3);
            if (g.Kind == EntKind.Lock && g.Anim < 255)
            {
                _shake = MathF.Max(_shake, 2.5f);
                Burst(p + new Vector2(R(-9, 9), 9), 1, 55, _rand.Next(3) == 0 ? Hot : Smoke, 0.5f, 200, _rand.Next(3) == 0, 2, new Vector2(0, -45));
            }
            if (IsBlob(g) && _rand.Next(16) == 0) Burst(p + new Vector2(R(-g.A, g.A) * 0.8f, g.B - 4), 1, 16, new Color(0.62f, 0.16f, 0.2f), 0.5f, 240, false, 2);
            if (g.Has(EntFlags.Stunned) && !g.Has(EntFlags.Frozen) && _rand.Next(4) == 0) Burst(p + new Vector2(R(-8, 8), -10), 1, 20, Volt, 0.3f, 0, true);
            if (g.Has(EntFlags.Wet) && _rand.Next(14) == 0) Burst(p + new Vector2(R(-4, 4), 0), 1, 4, new Color(0.5f, 0.75f, 0.95f), 0.5f, 300);
            if (g.Kind == EntKind.Shot && (ShotKind)g.Sub is ShotKind.Missile or ShotKind.Seeker or ShotKind.Napalm && _rand.Next(2) == 0) Burst(p, 1, 8, Smoke, 0.5f, -20, false, 2);
            if (g.Kind == EntKind.Creature && (Species)g.Sub == Species.Burrower && g.Has(EntFlags.Hidden) && MathF.Abs(g.Vel.X) > 0.3f && _rand.Next(3) == 0)
                Burst(p + new Vector2(0, 7), 1, 30, new Color(0.5f, 0.4f, 0.34f), 0.4f, 200, false, 2, new Vector2(0, -30));
            if (g.Kind == EntKind.Portal && g.Sub == (int)PortalState.Open && _rand.Next(3) == 0)
            {
                float a = R(0, MathF.Tau);
                var d = new Vector2(MathF.Cos(a) * 70, MathF.Sin(a) * 76);
                _parts.Add(new Particle { Pos = p + d, Vel = -d * 0.8f, Life = 1.1f, Max = 1.1f, Color = new Color(0.78f, 0.52f, 1), Glow = true, Size = 1 });
            }
            if (g.Kind == EntKind.Portal && (PortalState)g.Sub is PortalState.Used or PortalState.Spent)
            {
                float a = R(0, MathF.Tau);
                var rim = p + new Vector2(MathF.Cos(a) * 25, MathF.Sin(a) * 36);
                if (_rand.Next(5) == 0) Burst(rim, 1, 6, new Color(Smoke, 0.7f), 1.8f, -22, false, 3);
                if (g.Sub == (int)PortalState.Used && _rand.Next(3) == 0) Burst(rim, 1, 26, _rand.Next(2) == 0 ? Hot : new Color(1, 0.42f, 0.12f), 0.8f, 60, true, _rand.Next(2) + 1);
            }
        }
        if (_room.Theme == Theme.Magma && _rand.Next(6) == 0) Burst(_cam + new Vector2(R(0, 480), 270), 1, 10, Hot, 3, -14, true);
        if (_room.Theme == Theme.UnoxVein && _rand.Next(9) == 0) Burst(_cam + new Vector2(R(0, 480), R(0, 270)), 1, 7, new Color(1, 0.72f, 0.6f, 0.7f), 3, -4, true);
        if (_room.Theme == Theme.Fungal && _rand.Next(8) == 0) Burst(_cam + new Vector2(R(0, 480), R(0, 270)), 1, 6, new Color(0.5f, 1, 0.8f, 0.8f), 3, -3, true);
        if (_room.Theme == Theme.Ice && _rand.Next(4) == 0) Burst(_cam + new Vector2(R(0, 480), -2), 1, 14, new Color(0.85f, 0.95f, 1), 4, 10, false, 1, new Vector2(0, 24));
    }

    void PaintBack(Canvas n)
    {
        if (_room == null) return;
        if (!Backdrops.TryGetValue(_room.Theme, out ImageTexture? tex))
            Backdrops[_room.Theme] = tex = SpriteBank.Texture(TerrainPainter.BackSize, TerrainPainter.BackSize, TerrainPainter.Backdrop(_room.Theme, 41 + (ulong)_room.Theme));
        Vector2 cam = -Position;
        n.DrawTextureRectRegion(tex, new Rect2(cam, View), new Rect2((cam * 0.55f).Round(), View));
        foreach (Ghost g in _room.Ghosts.Values)
            if (g.Kind == EntKind.Portal) PaintConduits(n, G(g.Pos), (PortalState)g.Sub);
    }

    void PaintTerrain(Canvas n)
    {
        if (_room == null) return;
        foreach (Ghost g in _room.Ghosts.Values)
            if (g.Kind is EntKind.Boss) PaintBoss(n, g);
            else if (IsBlob(g)) PaintBlob(n, g);
        for (int cy = 0; cy < _chunks.GetLength(1); cy++)
        for (int cx = 0; cx < _chunks.GetLength(0); cx++)
        {
            var at = new Vector2(cx, cy) * Chunk * T;
            if (new Rect2(-Position, View).Intersects(new Rect2(at, new Vector2(Chunk, Chunk) * T))) n.DrawTexture(_chunks[cx, cy].Tex, at);
        }
        PaintRoots(n);
    }

    void PaintRoots(Canvas n)
    {
        foreach (var (x, y, length) in _roots)
        {
            if (!_room!.Grid.Solid(x, y)) continue;
            var p = new Vector2(x * T + 4, y * T + 7);
            for (int i = 0; i < length; i++)
            {
                float k = i / (float)length;
                float sway = MathF.Sin(_time * 1.3f + x * 0.7f + i * 0.25f) * 3 * k * k;
                Color c = i == length - 1 ? new Color(1, 0.62f, 0.5f) : new Color(0.5f, 0.33f, 0.36f).Darkened(k * 0.35f);
                n.DrawRect(new Rect2((p + new Vector2(sway, i)).Round(), new Vector2(k < 0.35f ? 2 : 1, 1)), c);
            }
        }
    }

    static bool IsBlob(Ghost g) => g.Kind == EntKind.Creature && (Species)g.Sub == Species.Unoxcyte;

    /// Drawn behind the terrain, and not at all in spaces beyond a wall it is up against.
    void PaintBlob(Canvas n, Ghost g)
    {
        Vector2 p = G(g.Pos);
        TileGrid grid = _room!.Grid;
        const int reach = 9, side = reach * 2 + 1;
        int cx = (int)MathF.Floor(p.X / T), cy = (int)MathF.Floor(p.Y / T);
        var open = new bool[side * side];
        var queue = new Queue<(int X, int Y)>();
        queue.Enqueue((reach, reach));
        open[reach * side + reach] = true;
        for (int i = 0; i < side * side && queue.TryDequeue(out var at); i++)
            foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                int x = at.X + dx, y = at.Y + dy;
                if (x < 0 || y < 0 || x >= side || y >= side || open[y * side + x]) continue;
                open[y * side + x] = true;
                if (!grid.Solid(cx + x - reach, cy + y - reach)) queue.Enqueue((x, y));
            }
        bool Inside(float dx, float dy)
        {
            int x = (int)MathF.Floor((p.X + dx) / T) - cx + reach, y = (int)MathF.Floor((p.Y + dy) / T) - cy + reach;
            return x >= 0 && y >= 0 && x < side && y < side && open[y * side + x];
        }
        var state = (AiState)g.Anim;
        bool grip = g.Has(EntFlags.Act), mouthed = grip || state is AiState.Windup or AiState.Attack;
        _mouth = Math.Clamp(_mouth + (mouthed ? 0.04f : -0.05f), 0, 1);
        float gape = grip ? 0.45f + 0.3f * MathF.Sin(_time * 9) : state == AiState.Attack ? 0.85f + 0.15f * MathF.Sin(_time * 20) : 0.3f;
        _lie = Math.Clamp(_lie + (g.Has(EntFlags.Ground) ? 0.06f : -0.04f), 0, 1);
        Sag(grid, p.Round(), g.B, _blob.Sag, 7);
        for (int x = 0; x < Blob.W; x++) _blob.Sag[x] *= _lie;
        _blob.Paint(new Blob.Pose(new(p.Round().X, p.Round().Y), new(g.A, g.B), _time, _lie, g.Angle, _mouth, gape, g.HurtFlash > 0.05f), Inside);
        _blobBody = Repaint(_blobBody, _blob.Body);
        _blobLips = Repaint(_blobLips, _blob.Lips);
        n.DrawTexture(_blobBody, p.Round() - new Vector2(Blob.W / 2, Blob.H / 2));
    }

    /// How far below its feet each column of something finds the ground, so that it can lie on slopes and hang over edges.
    static void Sag(TileGrid grid, Vector2 p, float half, Span<float> sag, int blur)
    {
        const int most = 2;
        Span<float> ground = stackalloc float[sag.Length];
        int floor = (int)MathF.Round((p.Y + half) / T);
        for (int x = 0; x < sag.Length; x++)
        {
            int cx = (int)MathF.Floor((p.X + x - sag.Length / 2) / T), k = 0;
            if (Holds(cx, floor - 1)) while (k > -most && Holds(cx, floor + k - 1)) k--;
            else while (k < most && !Holds(cx, floor + k)) k++;
            ground[x] = k * T;
        }
        for (int x = 0; x < sag.Length; x++)
        {
            float sum = 0;
            for (int i = -blur; i <= blur; i++) sum += ground[Math.Clamp(x + i, 0, sag.Length - 1)];
            sag[x] = sum / (2 * blur + 1);
        }

        bool Holds(int x, int y) => grid.Solid(x, y) || Mats.Has(grid.At(x, y).Mat, MatFlags.OneWay);
    }

    static ImageTexture Repaint(ImageTexture? tex, byte[] px)
    {
        Image img = Image.CreateFromData(Blob.W, Blob.H, false, Image.Format.Rgba8, px);
        if (tex == null) return ImageTexture.CreateFromImage(img);
        tex.Update(img);
        return tex;
    }

    static void PaintBoss(Canvas n, Ghost g) => Stamp(n, SpriteBank.Boss((g.B & 1) != 0, g.A), G(g.Pos), false, Flash(g));

    static Color Flash(Ghost g) => g.HurtFlash > 0 ? new Color(3, 3, 3) : Colors.White;

    static void Stamp(CanvasItem n, Pic p, Vector2 at, bool flip, Color mod, float angle = 0, float scale = 1)
    {
        n.DrawSetTransform(at.Round(), angle, new Vector2(flip ? -scale : scale, scale));
        n.DrawTexture(p.Tex, -p.Pivot.Floor(), mod);
        n.DrawSetTransform(Vector2.Zero);
    }

    /// Pieces of keycards stay for others, and so do abilities that cannot be upgraded further, but not in this player's eyes.
    public static bool Owned(GameClient c, Ghost g) => g.Kind == EntKind.Pickup && (PickupKind)g.Sub is PickupKind.Ability or PickupKind.Part && !c.Bag.Wants((PickupKind)g.Sub, g.A);

    static int Order(EntKind k) => k switch
    {
        EntKind.Portal or EntKind.Lamp or EntKind.Bank or EntKind.Generator => 0, EntKind.Lock or EntKind.Terminal or EntKind.Flora => 1, EntKind.Crate => 2, EntKind.Pickup => 3,
        EntKind.Creature => 4, EntKind.Player => 5, _ => 6,
    };

    void PaintEntities(Canvas n)
    {
        if (_room == null) return;
        PaintGates(n);
        foreach (Ghost g in _room.Ghosts.Values.OrderBy(g => Order(g.Kind)).ThenBy(g => g.Id))
        {
            Vector2 p = G(g.Pos);
            float t = g.Age + g.Id * 0.37f;
            switch (g.Kind)
            {
                case EntKind.Player: PaintPlayer(n, g, t); break;
                case EntKind.Creature: PaintCreature(n, g, p, t); break;
                case EntKind.Flora: Stamp(n, SpriteBank.Flora((Flora)g.Sub, g.Id), p, (g.Id & 1) == 0, Flash(g)); break;
                case EntKind.Lamp: Stamp(n, SpriteBank.Prop(g.Kind, _room.Theme == Theme.UnoxVein ? 1 : 0), p, false, Flash(g)); break;
                case EntKind.Lock: PaintLockTerminal(n, g, p); break;
                case EntKind.Crate or EntKind.Terminal: Stamp(n, SpriteBank.Prop(g.Kind, g.Kind == EntKind.Terminal ? (int)(t * 5) % 4 : 0), p, false, Flash(g)); break;
                case EntKind.Bank: Stamp(n, SpriteBank.Prop(EntKind.Bank, g.Sub), p, false, Flash(g)); break;
                case EntKind.Portal: PaintPortal(n, g, p); break;
                case EntKind.Generator: Stamp(n, SpriteBank.Prop(g.Kind, g.Sub == 0 ? 0 : 1 + (int)(_time * 8) % (Models.GeneratorFrames - 1)), p, false, Colors.White); break;
                case EntKind.Pickup:
                    if (Owned(_c, g)) break;
                    Vector2 bob = new(0, MathF.Sin(t * 3) * 1.6f);
                    Pic pic = SpriteBank.Pickup((PickupKind)g.Sub, g.A);
                    if ((PickupKind)g.Sub == PickupKind.Weapon) bob.X = -9;
                    Stamp(n, pic, p + bob, false, Colors.White);
                    break;
            }
        }
        if (_room.Ghosts.Values.FirstOrDefault(IsBlob) is { } blob && _blobLips != null && _mouth > 0) n.DrawTexture(_blobLips, G(blob.Pos).Round() - new Vector2(Blob.W / 2, Blob.H / 2));
    }

    /// Comes up out of the floor.
    void PaintLockTerminal(Canvas n, Ghost g, Vector2 p)
    {
        Pic pic = SpriteBank.Prop(EntKind.Lock, (int)(_time * 4) % 2);
        // Bursts out, then settles.
        float up = MathF.Round(pic.Tex.GetHeight() * (1 - MathF.Pow(1 - g.Anim / 255f, 3)));
        Vector2 at = p.Round() - pic.Pivot + new Vector2(0, pic.Tex.GetHeight() - up);
        n.DrawTextureRectRegion(pic.Tex, new Rect2(at, new Vector2(pic.Tex.GetWidth(), up)), new Rect2(0, 0, pic.Tex.GetWidth(), up), Flash(g));
        if (g.ShownHp < 0.995f) Bar(n, p - new Vector2(8, 20), 16, g.ShownHp, new Color(1, 0.4f, 0.3f));
    }

    static int PlayerColor(int session) => session - 1;

    void PaintPlayer(Canvas n, Ghost g, float t)
    {
        bool self = g.Id == _room!.SelfId;
        Vector2 p = self ? SelfPos : G(g.Pos);
        float aim = self ? (Mouse + _origin - p).Angle() : g.Angle;
        bool left = MathF.Cos(aim) < 0;
        int anim = g.Anim;
        if (self)
        {
            MoveState m = _c.Move;
            anim = m.Dashing ? 3 : m.Climb ? 5 : !m.Ground ? (m.Wall != 0 ? 4 : 2) : MathF.Abs(m.Vel.X) > 12 ? 1 : 0;
        }
        float vx = self ? _c.Move.Vel.X : g.Vel.X;
        if (anim == 1 && vx != 0 && vx < 0 != left) anim = 6;
        Color mod = Flash(g);
        if (anim == 5) t = p.Y * 0.04f;
        if (anim == 3)
            for (int i = 1; i < 4; i++) Stamp(n, SpriteBank.Player(PlayerColor(g.Sub), 3, 0), p - G(_c.Move.DashDir) * i * 9, left, new Color(0.5f, 0.9f, 1, 0.4f - i * 0.1f));
        var lw = (WeaponType)g.A;
        var rw = (WeaponType)g.B;
        bool act = g.Has(EntFlags.Act), two = lw != WeaponType.None && WeaponInfo.Of(lw).Hands == 2;
        float held = left ? MathF.PI - aim : aim;
        if (rw != WeaponType.None && !two) Stamp(n, SpriteBank.Weapon(rw, held, t, act), p + new Vector2(left ? -2 : 2, -5), left, mod.Darkened(0.25f));
        Stamp(n, SpriteBank.Player(PlayerColor(g.Sub), anim, t), p + new Vector2(0, 1), left, mod);
        if (lw != WeaponType.None) Stamp(n, SpriteBank.Weapon(lw, held, t, act), p + new Vector2(left ? 1 : -1, -4), left, mod);
        if (self) return;
        string name = _c.Roster.FirstOrDefault(r => r.Id == g.Sub).Name ?? "";
        n.Text(p - new Vector2(0, 20), name, new Color(1, 0.75f, 0.7f), HorizontalAlignment.Center);
        Bar(n, p - new Vector2(10, 17), 20, g.ShownHp, new Color(1, 0.35f, 0.3f));
    }

    static void Bar(CanvasItem n, Vector2 at, float w, float k, Color c)
    {
        n.DrawRect(new Rect2(at.Round(), new Vector2(w, 2)), new Color(0, 0, 0, 0.7f));
        n.DrawRect(new Rect2(at.Round(), new Vector2(MathF.Ceiling(w * k), 2)), c);
    }

    void PaintCreature(Canvas n, Ghost g, Vector2 p, float t)
    {
        if (IsBlob(g)) return;
        var s = (Species)g.Sub;
        bool hidden = g.Has(EntFlags.Hidden);
        if (s == Species.Burrower && hidden)
        {
            for (int i = -2; i <= 2; i++) n.DrawRect(new Rect2((p + new Vector2(i * 3 - 1, 6 - (2 - Math.Abs(i)) + MathF.Sin(t * 14 + i))).Round(), new Vector2(3, 2)), new Color(0.42f, 0.33f, 0.3f));
            return;
        }
        Color mod = Flash(g);
        if (s == Species.Stalker && hidden) mod = new Color(0.7f, 0.9f, 1, 0.13f + 0.05f * MathF.Sin(t * 5));
        if (g.Has(EntFlags.Elite)) mod = mod.Blend(new Color(1, 0.45f, 0.35f, 0.25f));
        float scale = g.Has(EntFlags.Elite) ? 1.35f : 1;
        if (s == Species.Shardback) PaintCrawler(n, g, mod, scale);
        else Stamp(n, SpriteBank.Creature(s, g.Anim, g.Id * 0.37f + _strides.GetValueOrDefault(g.Id)), p, g.Left, mod, 0, scale);
        if (g.ShownHp < 0.995f && !hidden) Bar(n, p - new Vector2(8, SpeciesInfo.Of(s).HalfH + 9), 16, g.ShownHp, new Color(0.95f, 0.75f, 0.3f));
        if (g.Has(EntFlags.Fed) && !hidden) Heart(n, p - new Vector2(0, SpeciesInfo.Of(s).HalfH + 16 + MathF.Round(MathF.Sin(t * 2))));
    }

    /// Tail first, so that each ball overlaps the one behind it.
    void PaintCrawler(Canvas n, Ghost g, Color mod, float scale)
    {
        if (!_crawlers.TryGetValue(g.Id, out Crawler? c)) return;
        bool lit = (AiState)g.Anim == AiState.Windup;
        for (int i = Crawler.Parts - 1; i >= 0; i--)
        {
            float angle = c.Up[i].Angle() + MathF.PI / 2;
            Stamp(n, SpriteBank.ShardbackPart(i, c.Grown, lit, c.Left(i) ? -angle : angle), c.At[i], c.Left(i), mod, 0, scale);
        }
    }

    static void Heart(CanvasItem n, Vector2 at)
    {
        var c = new Color(0.5f, 1, 0.6f);
        at = at.Round();
        n.DrawRect(new Rect2(at + new Vector2(-3, 0), new Vector2(3, 2)), c);
        n.DrawRect(new Rect2(at + new Vector2(1, 0), new Vector2(3, 2)), c);
        n.DrawRect(new Rect2(at + new Vector2(-3, 1), new Vector2(7, 2)), c);
        n.DrawRect(new Rect2(at + new Vector2(-2, 3), new Vector2(5, 1)), c);
        n.DrawRect(new Rect2(at + new Vector2(-1, 4), new Vector2(3, 1)), c);
        n.DrawRect(new Rect2(at + new Vector2(0, 5), Vector2.One), c);
    }

    static bool Leads(PortalState s) => s is PortalState.Open or PortalState.Used;
    static Color Hue(PortalState s) => s is PortalState.Used or PortalState.Spent ? new Color(1, 0.5f, 0.18f) : new Color(0.68f, 0.45f, 1);

    /// Machinery in the wall behind the portal: rings and spokes that all lead to it, with power running inward.
    void PaintConduits(Canvas n, Vector2 c, PortalState state)
    {
        Color metal = new(0.17f, 0.17f, 0.24f), edge = new(0.25f, 0.25f, 0.34f), live = Hue(state);
        for (int i = 0; i < 12; i++)
        {
            var d = Vector2.FromAngle((i + 0.5f) * MathF.Tau / 12);
            n.DrawLine(c + d * 38, c + d * 150, metal, 4);
            n.DrawLine(c + d * 38 + d.Orthogonal() * 2, c + d * 150 + d.Orthogonal() * 2, edge, 1);
            if (state is PortalState.Off or PortalState.Spent) continue;
            for (int k = 0; k < 2; k++)
            {
                float at = 38 + Mathf.PosMod(-_time * (Leads(state) ? 90 : 40) + k * 55 + i * 47, 110);
                n.DrawLine(c + d * at, c + d * (at + 8), new Color(live, 0.85f), 2);
            }
        }
        for (int r = 0; r < 3; r++)
        {
            float radius = 62 + r * 36, turn = Leads(state) ? _time * (r % 2 == 0 ? 0.16f : -0.12f) : 0;
            n.DrawArc(c, radius, 0, MathF.Tau, 56, metal, 6);
            n.DrawArc(c, radius + 3, 0, MathF.Tau, 56, edge, 1);
            for (int i = 0; i < 5 + r * 2; i++)
            {
                float a = turn + i * MathF.Tau / (5 + r * 2);
                n.DrawArc(c, radius, a, a + 0.25f, 6, state == PortalState.Off ? edge : new Color(live, Leads(state) ? 0.9f : 0.35f), 2);
            }
        }
    }

    bool Flicker() => MathF.Sin(_time * 9) + MathF.Sin(_time * 23.7f) > 0.2f;

    void PaintPortal(Canvas n, Ghost g, Vector2 p)
    {
        Vector2 c = p - new Vector2(0, 3), oval = new(1, 1.44f);
        var state = (PortalState)g.Sub;
        n.DrawSetTransform(c.Round(), 0, oval);
        n.DrawCircle(Vector2.Zero, 24, state switch
        {
            PortalState.Open => new Color(0.13f, 0.06f, 0.26f), PortalState.Used => new Color(0.24f, 0.07f, 0.05f),
            PortalState.Spent => new Color(0.09f, 0.04f, 0.04f, 0.92f), _ => new Color(0.03f, 0.03f, 0.06f, 0.88f),
        });
        Color far = state == PortalState.Used ? new Color(0.75f, 0.2f, 0.08f) : new Color(0.45f, 0.25f, 0.85f), near = state == PortalState.Used ? new Color(1, 0.85f, 0.45f) : new Color(0.95f, 0.7f, 1);
        float speed = state == PortalState.Used ? 2.6f : 1.2f;
        for (int i = 0; i < 10 && Leads(state); i++)
        {
            float r = 1 - (i + _time * speed % 1) / 10;
            for (int arm = 0; arm < 3; arm++)
            {
                float a = _time * speed + (1 - r) * 7 + arm * MathF.Tau / 3;
                n.DrawArc(Vector2.Zero, 22 * r + 1, a, a + 1.5f, 12, new Color(far.Lerp(near, 1 - r), 0.65f), 2.5f);
            }
        }
        n.DrawSetTransform(Vector2.Zero);
        if (state == PortalState.Searching && Flicker())
            for (int i = 0; i < 28; i++)
            {
                float y = R(-32, 32), half = 22 * MathF.Sqrt(1 - y * y / 1156), x = R(-half, half);
                n.DrawRect(new Rect2((c + new Vector2(x, y)).Round(), new Vector2(R(1, 6), 1)), new Color(0.6f, 0.42f, 0.95f, 0.7f));
            }
        Stamp(n, SpriteBank.Prop(EntKind.Portal, state switch { PortalState.Off => 0, PortalState.Used or PortalState.Spent => 2, _ => 1 }), p, false, Colors.White);
        var plate = new Rect2((p + new Vector2(-12, 31)).Round(), new Vector2(24, 11));
        n.DrawRect(plate, new Color(0.05f, 0.04f, 0.08f));
        n.DrawRect(plate, new Color(0.5f, 0.42f, 0.3f), false);
    }

    /// Two halves of a blast door that slide apart for whoever carries the card.
    void PaintLock(Canvas n, Rect2 r, Color c, bool have)
    {
        float open = have ? Math.Clamp(1.7f - SelfPos.DistanceTo(r.GetCenter()) / 34, 0, 1) : 0;
        bool tall = r.Size.Y > r.Size.X;
        Vector2 half = tall ? new Vector2(r.Size.X, r.Size.Y / 2) : new Vector2(r.Size.X / 2, r.Size.Y);
        Vector2 slide = tall ? new Vector2(0, half.Y * open) : new Vector2(half.X * open, 0);
        for (int i = 0; i < 2; i++)
        {
            Vector2 at = r.Position + (i == 0 ? Vector2.Zero : tall ? new Vector2(0, half.Y) : new Vector2(half.X, 0)) + (i == 0 ? Vector2.Zero : slide);
            var leaf = new Rect2(at.Round(), (half - slide).Round());
            if (leaf.Size.X < 1 || leaf.Size.Y < 1) continue;
            n.DrawRect(leaf, new Color(0.27f, 0.29f, 0.37f));
            n.DrawRect(leaf.Grow(-2), new Color(0.38f, 0.41f, 0.5f));
            n.DrawRect(tall ? new Rect2(leaf.Position + new Vector2(6, 2), new Vector2(4, MathF.Max(0, leaf.Size.Y - 4))) : new Rect2(leaf.Position + new Vector2(2, 6), new Vector2(MathF.Max(0, leaf.Size.X - 4), 4)), c);
        }
    }

    void PaintGates(Canvas n)
    {
        foreach (Gate g in _room!.Gates)
        {
            var rect = new Rect2(g.X0, g.Y0, g.X1 - g.X0, g.Y1 - g.Y0);
            Color c = SpriteBank.Col(Models.GateRamp(g.Ability).C[3]);
            bool open = PlayerMove.Has(_c.Abilities, g.Ability);
            if (g.Ability == Ability.Clearance)
            {
                if (!open) PaintLock(n, rect, c, false);
                continue;
            }
            if (ItemInfo.IsKey(PickupKind.Ability, (int)g.Ability))
            {
                PaintLock(n, rect, c, open);
                continue;
            }
            for (int y = 0; y < rect.Size.Y; y += 2)
            {
                float k = 0.5f + 0.5f * MathF.Sin(y * 0.45f + _time * 6);
                n.DrawRect(new Rect2(rect.Position + new Vector2(2, y), new Vector2(rect.Size.X - 4, 1)), new Color(c, (open ? 0.18f : 0.55f) + 0.3f * k));
            }
        }
    }

    void PaintGlow(Canvas n)
    {
        if (_room == null) return;
        foreach (Particle p in _parts)
        {
            if (!p.Glow && p.Color.A < 0) continue;
            float k = p.Life / p.Max;
            float s = MathF.Max(1, MathF.Round(p.Size * (0.5f + 0.5f * k)));
            n.DrawRect(new Rect2(p.Pos.Round(), new Vector2(s, s)), new Color(p.Glow ? p.Color : p.Color.Darkened(0.25f), k > 0.5f ? p.Color.A : p.Color.A * 0.55f));
        }
        foreach (Ghost g in _room.Ghosts.Values)
        {
            Vector2 p = G(g.Pos);
            if (g.Kind == EntKind.Shot)
            {
                var s = (ShotKind)g.Sub;
                if (s is ShotKind.Bullet or ShotKind.Pellet)
                {
                    var d = new Vector2(MathF.Cos(g.Angle), MathF.Sin(g.Angle));
                    n.DrawLine(p - d * 6, p, new Color(1, 0.65f, 0.25f, 0.6f));
                    n.DrawLine(p - d * 2, p + d, new Color(1, 0.95f, 0.7f));
                }
                else Stamp(n, SpriteBank.Shot(s), p, false, Colors.White, s is ShotKind.Bomb or ShotKind.Napalm or ShotKind.Orb or ShotKind.Grenade or ShotKind.Mine or ShotKind.Flame ? 0 : s == ShotKind.Disc ? g.Age * 20 : g.Angle);
                if ((s is ShotKind.Bomb or ShotKind.Mine && (int)(g.Age * 5) % 2 == 0) || (s == ShotKind.Grenade && g.Anim == 1 && (int)(g.Age * 16) % 2 == 0)) n.DrawRect(new Rect2(p.Round() - Vector2.One, new Vector2(2, 2)), new Color(1, 0.3f, 0.25f));
            }
            else if (g.Has(EntFlags.Frozen)) PaintIce(n, g.Id == _room.SelfId ? SelfPos : p, g.Kind == EntKind.Player ? new Vector2(8, 12) : IsBlob(g) ? new Vector2(g.A, g.B) : new Vector2(SpeciesInfo.Of((Species)g.Sub).HalfW + 3, SpeciesInfo.Of((Species)g.Sub).HalfH + 3));
            else if (g.Kind == EntKind.Lock && g.Anim > 100)
            {
                float beat = 0.6f + 0.4f * MathF.Sin(_time * 5);
                Vector2 lens = p.Round() - new Vector2(0, 5);
                for (int i = 0; i < 4; i++) n.DrawCircle(lens, 4 + i * 4 + beat * 2, new Color(1, 0.1f, 0.08f, 0.2f * beat));
                n.DrawCircle(lens, 2.5f, new Color(1, 0.35f + 0.4f * beat, 0.3f + 0.3f * beat));
            }
            else if (g.Kind == EntKind.Portal)
                n.Text(p + new Vector2(0, 40), g.Sub == (int)PortalState.Off ? "---" : $"{g.A | g.B << 8:000}", new Color(1, 0.72f, 0.3f), HorizontalAlignment.Center);
        }
        foreach (Live l in _live) PaintFx(n, l);
        if (_fade > 0) n.DrawRect(new Rect2(-Position, View), new Color(0.01f, 0.01f, 0.03f, _fade));
    }

    static void PaintIce(Canvas n, Vector2 p, Vector2 half)
    {
        var block = new Rect2((p - half).Round(), (half * 2).Round());
        n.DrawRect(block, new Color(0.6f, 0.88f, 1, 0.42f));
        n.DrawRect(block, new Color(0.88f, 0.98f, 1, 0.9f), false);
        for (int i = 0; i < 2; i++)
            n.DrawLine(block.Position + new Vector2(2 + i * 3, half.Y), block.Position + new Vector2(half.X + i * 3, 2), new Color(1, 1, 1, 0.8f));
    }

    static readonly string[] ComboNames = { "SHATTER", "THERMAL SHOCK", "COOK-OFF", "OVERCHARGE", "CAROM", "LIVE WALL" };

    void Bolt(Canvas n, Vector2 a, Vector2 b, Color c, int seed)
    {
        var r = new Random(seed);
        float len = a.DistanceTo(b);
        int k = Math.Clamp((int)(len / 9), 1, 30);
        Vector2 side = (b - a).Normalized().Orthogonal(), prev = a;
        for (int i = 1; i <= k; i++)
        {
            Vector2 q = a.Lerp(b, i / (float)k) + (i == k ? Vector2.Zero : side * (r.NextSingle() - 0.5f) * 9);
            n.DrawLine(prev.Round(), q.Round(), c);
            prev = q;
        }
    }

    static Vector2 Extent(Ghost g) => g.Kind switch
    {
        EntKind.Creature => IsBlob(g) ? new Vector2(g.A, g.B) : new Vector2(SpeciesInfo.Of((Species)g.Sub).HalfW, SpeciesInfo.Of((Species)g.Sub).HalfH),
        EntKind.Portal => new Vector2(25, 36), EntKind.Boss or EntKind.Generator => new Vector2(22, 22), EntKind.Bank => new Vector2(12, 14),
        EntKind.Player => new Vector2(6, 10), EntKind.Pickup => new Vector2(6, 6), EntKind.Shot => new Vector2(4, 4), _ => new Vector2(8, 8),
    };

    Ghost? Scanned(Vector2 at) => _room!.Ghosts.Values.Where(g => g.Kind != EntKind.Shot || (ShotKind)g.Sub is ShotKind.Bomb or ShotKind.Mine).MinBy(g => G(g.Pos).DistanceSquaredTo(at));

    /// A fan of light that closes in on whatever is being read, with brackets that fill as it goes.
    void PaintScan(Canvas n, Vector2 from, Vector2 to, int progress)
    {
        var c = new Color(0.45f, 1, 0.9f);
        if (progress == 0)
        {
            n.DrawLine(from, to, new Color(c, 0.16f));
            return;
        }
        Ghost? g = Scanned(to);
        if (g == null || G(g.Pos).DistanceTo(from) < 2) return;
        Vector2 half = Extent(g) + new Vector2(3, 3), at = G(g.Pos).Round(), side = (at - from).Normalized().Orthogonal();
        float k = progress / 255f, wide = MathF.Min(half.X, half.Y), sweep = MathF.Sin(_time * 9);
        n.DrawColoredPolygon(new[] { from, at + side * wide, at - side * wide }, new Color(c, 0.06f));
        n.DrawLine(from, at + side * wide * sweep, new Color(c, 0.55f));
        var box = new Rect2((at - half).Round(), (half * 2).Round());
        n.DrawRect(new Rect2(box.Position.X, box.End.Y - box.Size.Y * k, box.Size.X, box.Size.Y * k), new Color(c, 0.06f));
        float arm = MathF.Min(5, wide);
        foreach (int x in new[] { 0, 1 })
        foreach (int y in new[] { 0, 1 })
        {
            Vector2 corner = box.Position + box.Size * new Vector2(x, y) - new Vector2(x, y);
            n.DrawRect(new Rect2(corner + new Vector2(x == 0 ? 0 : 1 - arm, 0), new Vector2(arm, 1)), k >= 1 ? Colors.White : c);
            n.DrawRect(new Rect2(corner + new Vector2(0, y == 0 ? 0 : 1 - arm), new Vector2(1, arm)), k >= 1 ? Colors.White : c);
        }
    }

    void PaintFx(Canvas n, Live l)
    {
        Vector2 a = G(l.Fx.A), b = G(l.Fx.B);
        float t = l.Age;
        switch (l.Fx.Kind)
        {
            case FxKind.Muzzle when t < 0.05f:
                float r = l.Fx.P == 1 ? 6 : 4;
                n.DrawCircle(a.Round(), r * 0.6f, new Color(1, 0.95f, 0.75f));
                n.DrawLine(a, a + b * r * 2, new Color(1, 0.75f, 0.3f), 2);
                break;
            case FxKind.Tracer when t < 0.25f:
                n.DrawLine(a, b, new Color(1, 0.9f, 0.7f, 1 - t * 4), t < 0.05f ? 3 : 1);
                break;
            case FxKind.Arc when t < 0.12f:
                Bolt(n, a, b, new Color(0.45f, 0.65f, 1, 0.8f), l.Seed ^ 1);
                Bolt(n, a, b, new Color(0.9f, 1, 1), l.Seed + (int)(t * 40));
                break;
            case FxKind.Beam when t < 0.045f:
                float w = 1 + l.Fx.P / 90f;
                n.DrawLine(a, b, new Color(1, 0.2f, 0.22f, 0.45f), w + 3);
                n.DrawLine(a, b, new Color(1, 0.55f, 0.4f), w + 1);
                n.DrawLine(a, b, new Color(1, 0.95f, 0.85f), MathF.Max(1, w - 1));
                break;
            case FxKind.Frost when t < 0.045f:
                n.DrawLine(a, b, new Color(0.5f, 0.8f, 1, 0.35f), 6);
                n.DrawLine(a, b, new Color(0.7f, 0.93f, 1, 0.8f), 3);
                n.DrawLine(a, b, Colors.White, 1);
                break;
            case FxKind.Scan when t < 0.045f: PaintScan(n, a, b, l.Fx.P); break;
            case FxKind.Combo when t < 0.8f:
                n.Text(a - new Vector2(0, 8 + t * 14), ComboNames[l.Fx.P], new Color(1, 0.85f, 0.35f, MathF.Min(1, (0.8f - t) * 4)), HorizontalAlignment.Center);
                break;
            case FxKind.Warn when t < 0.07f:
                n.DrawLine(a, b, new Color(1, 0.35f, 0.25f, 0.6f), l.Fx.P == 1 ? 2 : 1);
                break;
            case FxKind.Slash when t < 0.15f:
                float reach = b.Length(), ang = b.Angle(), arc = l.Fx.P switch { 1 => 0.3f, 2 => 1.9f, _ => 1.1f }, k = t / 0.15f;
                Color c = l.Fx.P == 2 ? Volt : reach > 40 ? new Color(0.85f, 0.6f, 1) : new Color(0.5f, 1, 1);
                for (int i = 0; i < 4; i++)
                    n.DrawArc(a, reach - i * 3, ang - arc + k * arc * 0.9f, ang + arc * (0.3f + 0.7f * k), 14, new Color(c.Lerp(Colors.White, i == 0 ? 0.7f : 0), (1 - k) * (1 - i * 0.22f)), 2);
                break;
            case FxKind.Explosion or FxKind.Fireball when t < 0.28f:
                float e = t / 0.28f, rad = b.X * (0.45f + 0.6f * MathF.Sqrt(e));
                Color hot = l.Fx.Kind == FxKind.Fireball ? new Color(1, 0.5f, 0.15f) : new Color(1, 0.78f, 0.4f);
                if (e < 0.3f) n.DrawCircle(a, rad * 0.8f, new Color(1, 0.97f, 0.85f));
                else if (e < 0.6f) n.DrawCircle(a, rad * 0.75f, new Color(hot, 0.75f));
                n.DrawArc(a, rad, 0, MathF.Tau, 32, new Color(hot, 1 - e), 3 * (1 - e) + 1);
                break;
            case FxKind.Pulse when t < 0.35f:
                Color pc = l.Fx.P switch { 1 => new Color(0.7f, 0.95f, 1), 2 => new Color(1, 0.9f, 0.5f), 3 => new Color(1, 0.6f, 0.65f), 4 => new Color(1, 0.62f, 0.25f), _ => Volt };
                n.DrawArc(a, b.X * MathF.Sqrt(t / 0.35f), 0, MathF.Tau, 30, new Color(pc, 1 - t / 0.35f), 2);
                break;
            case FxKind.Number when l.Fx.P > 0:
                Color nc = b.X > 0.5f ? (b.X > 1.5f ? new Color(0.6f, 0.62f, 0.7f) : new Color(1, 0.8f, 0.25f)) : Colors.White;
                n.Text(a + new Vector2(l.Seed % 7 - 3, -4 - t * 30), l.Fx.P.ToString(), new Color(nc, t < 0.4f ? 1 : 0.4f), HorizontalAlignment.Center);
                break;
        }
    }
}

using Bounty.Core.Net;
using Bounty.Core.Sim;
using Bounty.Core.World;
using Godot;

namespace Bounty;

/// Turns what the client sees into sound. Nothing about sound comes from the server: shots, steps and warnings are all
/// worked out from effects and entities. The files and where they come from are listed in ATTRIBUTION.md.
public partial class Sounds : Node2D
{
    /// A sound with several takes. `Gap` is the least time in seconds between two of them.
    public readonly record struct Cue(int Takes, float Db, float Gap = 0.04f, float Wobble = 0.05f);

    public static readonly Dictionary<string, Cue> Cues = new()
    {
        ["pistol"] = new(3, -7), ["rifle"] = new(3, -8), ["shotgun"] = new(2, -3), ["cannon"] = new(2, -2), ["launch"] = new(2, -5),
        ["missile"] = new(2, -7), ["throw"] = new(2, -10), ["swap_shot"] = new(2, -10), ["disc"] = new(2, -7), ["wall"] = new(2, -8),
        ["mine"] = new(2, -8), ["orb"] = new(2, -9), ["zap"] = new(3, -8, 0.07f), ["swing"] = new(3, -7), ["deflect"] = new(3, -5),
        ["explosion"] = new(3, 0), ["fireball"] = new(2, -1), ["big_death"] = new(1, 2), ["hit_wall"] = new(3, -15, 0.05f), ["hit_body"] = new(3, -9, 0.05f),
        ["break_rock"] = new(3, -11, 0.07f), ["break_glass"] = new(3, -10, 0.07f), ["break_wood"] = new(2, -6), ["break_metal"] = new(2, -8, 0.07f),
        ["splash"] = new(3, -9, 0.12f), ["steam"] = new(2, -20, 0.25f), ["pulse"] = new(2, -9), ["teleport"] = new(2, -5), ["heal"] = new(2, -9),
        ["warn"] = new(1, -13, 0.22f, 0), ["stomp"] = new(2, -11, 0.12f), ["combo"] = new(1, -6), ["hurt"] = new(3, -7, 0.4f), ["died"] = new(1, 0, 1),
        ["die_small"] = new(3, -6), ["die_large"] = new(3, -5), ["die_machine"] = new(1, -4), ["die_plant"] = new(2, -7),
        ["alert_small"] = new(2, -12, 0.12f), ["alert_large"] = new(2, -9, 0.12f), ["alert_flyer"] = new(2, -12, 0.12f), ["alert_machine"] = new(1, -11, 0.12f),
        ["boss"] = new(1, 2, 1), ["step"] = new(4, -14, 0.06f, 0.1f), ["jump"] = new(2, -13), ["land"] = new(2, -11), ["dash"] = new(2, -9),
        ["gain"] = new(2, -11, 0.06f), ["take"] = new(2, -7), ["power"] = new(1, -5), ["refuse"] = new(1, -12, 0.3f), ["reload"] = new(1, -11), ["loaded"] = new(1, -10),
        ["draw"] = new(2, -12), ["click"] = new(1, -10), ["open"] = new(1, -13), ["close"] = new(1, -13), ["drop"] = new(1, -11), ["craft"] = new(1, -8), ["win"] = new(1, -2),
    };

    /// These go on for as long as whatever makes them does.
    public static readonly Dictionary<string, float> Loops = new() { ["laser_loop"] = -14, ["frost_loop"] = -17, ["fire_loop"] = -12 };

    const int Voices = 24;
    const float Stride = 24, Silent = -60;
    /// How long everything found in a new room counts as having been there already.
    const float Settling = 0.35f;

    static readonly Dictionary<string, AudioStream> Streams = new();

    sealed class Body
    {
        public Vector2 Pos;
        public float Fall, Rise, Walked, Airtime;
        public bool Dashing;
        public byte Anim;
        public uint Pass;
    }

    readonly GameClient _c;
    readonly WorldView _view;
    readonly List<AudioStreamPlayer2D> _voices = new();
    readonly Dictionary<string, (AudioStreamPlayer2D Player, float Until)> _loops = new();
    readonly Dictionary<string, float> _last = new();
    readonly Dictionary<ushort, Body> _bodies = new();
    readonly HandView[] _hands = new HandView[2];
    ClientRoom? _room;
    float _ping, _hum, _tick, _time, _entered, _hp = 100, _lost, _drawn;
    int _layout, _next, _hunters;
    uint _pass;
    bool _dead, _won;

    /// Tells tests what was played.
    public event Action<string>? Played;

    public Sounds(GameClient c, WorldView view) => (_c, _view) = (c, view);

    public static string Path(string name) => $"res://sounds/{name}.ogg";

    static AudioStream Load(string name)
    {
        if (Streams.TryGetValue(name, out AudioStream? s)) return s;
        s = GD.Load<AudioStream>(Path(name));
        if (Loops.ContainsKey(name) && s is AudioStreamOggVorbis ogg) ogg.Loop = true;
        return Streams[name] = s;
    }

    static AudioStream Take(string name) => Load($"{name}_{Random.Shared.Next(Cues[name].Takes) + 1}");
    static float Wobble(string name) => 1 + (Random.Shared.NextSingle() * 2 - 1) * Cues[name].Wobble;

    /// Plays a sound that comes from nowhere in the world, such as a button.
    public static void Play(Node from, string name)
    {
        var p = new AudioStreamPlayer { Stream = Take(name), VolumeDb = Cues[name].Db, PitchScale = Wobble(name) };
        p.Finished += p.QueueFree;
        from.GetTree().Root.AddChild(p);
        p.Play();
    }

    public override void _Ready()
    {
        for (int i = 0; i < Voices; i++) _voices.Add(Voice());
        foreach (string name in Loops.Keys)
        {
            AudioStreamPlayer2D p = Voice();
            p.Stream = Load(name);
            _loops[name] = (p, 0);
        }
        foreach (var (name, cue) in Cues)
            for (int i = 1; i <= cue.Takes; i++) Load($"{name}_{i}");
    }

    AudioStreamPlayer2D Voice()
    {
        var p = new AudioStreamPlayer2D { MaxDistance = 620, Attenuation = 1.5f, PanningStrength = 0.7f };
        AddChild(p);
        return p;
    }

    bool Due(string name)
    {
        if (_last.TryGetValue(name, out float at) && _time - at < Cues[name].Gap) return false;
        _last[name] = _time;
        Played?.Invoke(name);
        return true;
    }

    void Own(string name)
    {
        if (Due(name)) Play(this, name);
    }

    void At(string name, Vector2 world, float pitch = 1, float db = 0)
    {
        if (!Due(name)) return;
        AudioStreamPlayer2D? p = _voices.Find(v => !v.Playing);
        if (p == null)
        {
            p = _voices[_next];
            _next = (_next + 1) % Voices;
        }
        p.Position = world - _view.CameraOrigin;
        p.Stream = Take(name);
        p.VolumeDb = Cues[name].Db + db;
        p.PitchScale = pitch * Wobble(name);
        p.Play();
    }

    void Sustain(string name, Vector2 world)
    {
        AudioStreamPlayer2D p = _loops[name].Player;
        p.Position = world - _view.CameraOrigin;
        if (_loops[name].Until <= _time) Played?.Invoke(name);
        p.VolumeDb = Loops[name];
        if (!p.Playing) p.Play();
        _loops[name] = (p, _time + 0.15f);
    }

    /// Has to run before the view and the interface, which empty the lists this reads.
    public void Advance(float dt)
    {
        _time += dt;
        foreach (var (player, until) in _loops.Values)
        {
            if (!player.Playing || until > _time) continue;
            player.VolumeDb -= dt * 220;
            if (player.VolumeDb < Silent) player.Stop();
        }
        if (_c.Room is not { } room) return;
        if (room != _room)
        {
            if (_room != null && _room.World != room.World && !_dead) Own("teleport");
            _room = room;
            _entered = _time;
            _bodies.Clear();
        }
        foreach (Fx f in _c.Fx) Hear(f);
        Watch(room, dt);
        Feel();
        Hunt(room);
    }

    static Vector2 G(System.Numerics.Vector2 v) => new(v.X, v.Y);

    void Hear(Fx f)
    {
        Vector2 a = G(f.A);
        switch (f.Kind)
        {
            case FxKind.Muzzle: Shot(f); break;
            case FxKind.Arc: At("zap", a); break;
            case FxKind.Beam: Sustain("laser_loop", a); break;
            case FxKind.Frost: Sustain("frost_loop", a); break;
            case FxKind.Slash: At("swing", a, f.P == 2 ? 1.3f : f.B.Length() > 40 ? 0.8f : 1); break;
            case FxKind.Explosion: At("explosion", a, Math.Clamp(1.4f - f.B.X / 120, 0.75f, 1.3f)); break;
            case FxKind.Fireball: At("fireball", a, Math.Clamp(1.4f - f.B.X / 120, 0.75f, 1.3f)); break;
            case FxKind.Spark: At("hit_wall", a); break;
            case FxKind.Blood: At("hit_body", a); break;
            case FxKind.Death: At(DeathOf((EntKind)(f.P >> 4), (Species)(f.P & 15)), a); break;
            case FxKind.Steam: At("steam", a); break;
            case FxKind.Pulse: At("pulse", a, Math.Clamp(1.5f - f.B.X / 120, 0.6f, 1.4f)); break;
            case FxKind.Splash: At("splash", a); break;
            case FxKind.Shatter: At((Mat)f.P switch { Mat.Ice or Mat.Crystal or Mat.Glass => "break_glass", Mat.Hull or Mat.Platform => "break_metal", _ => "break_rock" }, a); break;
            case FxKind.Warn: At("warn", a); break;
            case FxKind.Teleport: At("teleport", a); break;
            case FxKind.Dust: At("stomp", a); break;
            case FxKind.Deflect: At("deflect", a); break;
            case FxKind.Heal: At("heal", a); break;
            case FxKind.Combo: At("combo", a); break;
            case FxKind.Thrust: At("launch", a, 1.4f, 2); break;
            case FxKind.Scan when f.P is > 0 and < 255 && _time > _tick:
                _tick = _time + 0.16f;
                At("click", a, 1.2f + f.P / 255f, -6);
                break;
        }
    }

    static string DeathOf(EntKind kind, Species s) => kind switch
    {
        EntKind.Player => "died", EntKind.Flora => "die_plant", EntKind.Crate => "break_wood", EntKind.Boss => "big_death",
        EntKind.Creature => Voice(s) switch { "large" => "die_large", "machine" => "die_machine", _ => "die_small" },
        _ => "die_machine",
    };

    static string Voice(Species s) => s switch
    {
        Species.Sentry => "machine",
        Species.Bulwark or Species.Emberback or Species.Mosshorn or Species.Stalker or Species.Unoxcyte or Species.Shardback => "large",
        Species.VoltJelly or Species.Rimewing or Species.Eel => "flyer",
        _ => "small",
    };

    /// A muzzle flash does not say what fired, but whoever stands behind it holds the gun.
    void Shot(Fx f)
    {
        Ghost? by = _room!.Ghosts.Values.Where(g => g.Kind == EntKind.Player && System.Numerics.Vector2.Distance(g.Pos, f.A) < 48)
            .MinBy(g => System.Numerics.Vector2.Distance(g.Pos, f.A));
        if (by != null)
            foreach (byte hand in new[] { by.A, by.B })
            {
                if (hand >= (int)WeaponType.Count) continue;
                WeaponType w = WeaponInfo.Kind((WeaponType)hand);
                string? name = w switch
                {
                    WeaponType.Sidearm => "pistol", WeaponType.MachineGun => "rifle", WeaponType.Shotgun => "shotgun", WeaponType.Sniper => "cannon",
                    WeaponType.Missiles => "missile", WeaponType.Grenades or WeaponType.Napalm => "launch", _ => null,
                };
                if (name == null || f.P == 0 != name is "pistol" or "rifle") continue;
                At(name, G(f.A), w != WeaponType.Sidearm && WeaponInfo.Of((WeaponType)hand).Hands == 1 ? 1.15f : 1);
                return;
            }
        At("pistol", G(f.A), 0.75f);
    }

    void Watch(ClientRoom room, float dt)
    {
        _pass++;
        bool settled = _time - _entered > Settling;
        foreach (Ghost g in room.Ghosts.Values)
        {
            bool known = _bodies.TryGetValue(g.Id, out Body? b);
            Vector2 pos = g.Id == room.SelfId ? G(_c.Move.Pos) : G(g.Pos);
            if (b == null) _bodies[g.Id] = b = new Body { Pos = pos, Anim = g.Kind == EntKind.Portal ? g.Sub : g.Anim };
            b.Pass = _pass;
            if (g.Kind == EntKind.Player) Move(g, b, pos, dt, g.Id == room.SelfId);
            else if (g.Kind == EntKind.Shot)
            {
                if ((ShotKind)g.Sub == ShotKind.Flame && g.Age < 0.15f) Sustain("fire_loop", pos);
                else if (!known && settled) Launched((ShotKind)g.Sub, pos);
            }
            else if (g.Kind == EntKind.Portal)
            {
                var state = (PortalState)g.Sub;
                if (known && b.Anim != g.Sub && state is PortalState.Searching or PortalState.Open) At(state == PortalState.Open ? "teleport" : "power", pos, 0.7f);
                b.Pos = pos;
                b.Anim = g.Sub;
                if (state != PortalState.Searching || _time < _hum) continue;
                _hum = _time + 0.9f;
                At("pulse", pos, 0.6f, -4);
                continue;
            }
            else if (g.Kind == EntKind.Lock && !known) At("stomp", pos, 0.7f, 5);
            else if (g.Kind == EntKind.Creature && known && g.Anim != b.Anim && (AiState)g.Anim == AiState.Windup) At("alert_" + Voice((Species)g.Sub), pos);
            else if (g.Kind == EntKind.Creature && (Species)g.Sub == Species.Unoxcyte)
            {
                b.Walked += pos.DistanceTo(b.Pos);
                if (b.Walked > Stride)
                {
                    b.Walked = 0;
                    At("splash", pos, 0.5f, -2);
                }
                if (known && g.Has(EntFlags.Act) && _time % 0.5f < dt) At("hit_body", pos, 0.6f);
            }
            b.Pos = pos;
            b.Anim = g.Anim;
        }
        foreach (ushort id in _bodies.Where(k => k.Value.Pass != _pass).Select(k => k.Key).ToArray()) _bodies.Remove(id);
    }

    /// An alarm when a hunter comes, and a tracker that ticks faster the closer the prey is.
    void Hunt(ClientRoom room)
    {
        if (_c.Hunters > _hunters) Own("alert_machine");
        _hunters = _c.Hunters;
        if (_c.Prey is not { } prey || _time < _ping || _c.Maps.GetValueOrDefault(room.World)?.GetValueOrDefault(room.Id) is not { } here) return;
        var self = _c.Move.Pos;
        float far = new Vector2((prey.X - here.X) * 512 - self.X, (prey.Y - here.Y) * 288 - self.Y).Length();
        _ping = _time + Math.Clamp(far / 900, 0.25f, 2);
        At("click", G(self), 0.7f, -4);
    }

    /// Only for what leaves without a muzzle flash.
    void Launched(ShotKind kind, Vector2 at)
    {
        switch (kind)
        {
            case ShotKind.Swap: At("swap_shot", at); break;
            case ShotKind.Disc: At("disc", at); break;
            case ShotKind.WallSeed: At("wall", at); break;
            case ShotKind.Mine: At("mine", at); break;
            case ShotKind.Bomb: At("throw", at); break;
            case ShotKind.Shard: At("orb", at, 1.3f); break;
            case ShotKind.IceShard: At("orb", at, 1.6f); break;
            case ShotKind.Orb: At("orb", at); break;
            case ShotKind.Ember: At("launch", at, 1.3f, -4); break;
            case ShotKind.Seeker: At("missile", at, 1.2f); break;
        }
    }

    /// Steps, jumps, landings and dashes of anyone in the room.
    void Move(Ghost g, Body b, Vector2 pos, float dt, bool self)
    {
        Vector2 by = pos - b.Pos;
        bool ground = self ? _c.Move.Ground : g.Has(EntFlags.Ground), climb = self ? _c.Move.Climb : g.Anim == 5, dash = self ? _c.Move.Dashing : g.Anim == 3;
        float fall = self ? _c.Move.Vel.Y : by.Y / MathF.Max(dt, 0.001f);
        if (self ? _c.Move.Jet : g.Has(EntFlags.Jet)) Sustain("fire_loop", pos);
        if (dash && !b.Dashing) At("dash", pos);
        else if (!dash && !climb && fall < -140 && b.Rise > -60 && (self || b.Airtime == 0)) At("jump", pos);
        if (ground && b.Airtime > 0.15f && b.Fall > 120) At("land", pos, 1, Math.Clamp((b.Fall - 250) / 25, -5, 3));
        b.Walked += by.Length() > 64 ? 0 : climb ? MathF.Abs(by.Y) : ground ? MathF.Abs(by.X) : 0;
        if (b.Walked > Stride)
        {
            b.Walked = 0;
            At("step", pos, climb ? 1.3f : 1);
        }
        b.Airtime = ground || climb ? 0 : b.Airtime + dt;
        b.Fall = ground || climb ? 0 : MathF.Max(b.Fall, fall);
        b.Rise = fall;
        b.Dashing = dash;
    }

    /// What happens to the player alone.
    void Feel()
    {
        foreach (NoticeKind n in _c.Noticed)
            switch (n)
            {
                case NoticeKind.Gained: Own("gain"); break;
                case NoticeKind.Took or NoticeKind.TookToPack or NoticeKind.TookIdleGear: Own("take"); break;
                case NoticeKind.TookAbility: Own("power"); break;
                case NoticeKind.NoRoom or NoticeKind.NoOtherLayout: Own("refuse"); break;
                case NoticeKind.NearlyBroken: Own("warn"); break;
                case NoticeKind.Broke: Own("break_metal"); break;
                case NoticeKind.BossAwake or NoticeKind.BossEnraged: Own("boss"); break;
                case NoticeKind.BossOpen: Own("pulse"); break;
                case NoticeKind.LockedIn: Own("boss"); break;
                case NoticeKind.Unlocked: Own("power"); break;
                case NoticeKind.Scanned: Own("loaded"); break;
            }
        _c.Noticed.Clear();

        if (_c.Alive)
        {
            _lost = _c.Hp < _hp ? _lost + _hp - _c.Hp : _lost;
            if (_lost >= 2)
            {
                _lost = 0;
                Own("hurt");
            }
            _hp = _c.Hp;
            if (_c.Bag.Layout != _layout)
            {
                _layout = _c.Bag.Layout;
                _drawn = _time;
                Own("draw");
            }
            HandView[] hands = { _c.LeftHand, _c.RightHand };
            for (int i = 0; i < 2; i++)
            {
                if (_time - _drawn > 0.3f)
                {
                    if (hands[i].Reload > 0 && _hands[i].Reload <= 0) Own("reload");
                    if (hands[i].Reload <= 0 && _hands[i].Reload > 0) Own("loaded");
                }
                _hands[i] = hands[i];
            }
        }
        bool dead = _c.KilledBy != null, won = _c.Victor != null;
        if (dead && !_dead) Own("died");
        if (won && !_won) Own("win");
        (_dead, _won) = (dead, won);
    }
}

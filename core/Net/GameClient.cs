using System.Numerics;
using System.Security.Cryptography;
using Bounty.Core.Sim;
using Bounty.Core.World;

namespace Bounty.Core.Net;

/// Interpolated copy of a server entity.
public sealed class Ghost
{
    public ushort Id;
    public EntKind Kind;
    public byte Sub, Anim, A, B;
    public EntFlags Flags;
    public float Hp, Angle;
    /// Health as its bar shows it, which follows the real one smoothly.
    public float ShownHp;
    /// Where to draw it, and how far it goes between two updates.
    public Vector2 Pos, Vel;
    public uint Seen;
    public float Age, HurtFlash;
    /// Between updates that are further apart than this many ticks it was at rest.
    const int Rest = 6, Kept = 5;
    readonly List<(double At, Vector2 Pos)> _path = new();
    Vector2 _was, _now;

    internal void Arrive(uint tick, Vector2 pos)
    {
        if (_path.Count > 0)
        {
            var (at, last) = _path[^1];
            Vel = (pos - last) / (float)Math.Max(1, tick - at) * 2.5f;
            if (Vector2.Distance(pos, last) > 64) _path.Clear();
            else if (tick - at > Rest)
            {
                _path.Clear();
                _path.Add((tick - GameClient.Behind, _now));
            }
        }
        if (_path.Count == 0) _was = _now = Pos = pos;
        _path.Add((tick, pos));
        if (_path.Count > Kept) _path.RemoveAt(0);
    }

    /// Moves on to where it was at a moment of the server's time.
    internal void Follow(double clock)
    {
        _was = _now;
        int i = _path.FindLastIndex(s => s.At <= clock);
        if (i < 0) _now = _path[0].Pos;
        else if (i == _path.Count - 1) _now = _path[i].Pos;
        else _now = Vector2.Lerp(_path[i].Pos, _path[i + 1].Pos, (float)((clock - _path[i].At) / (_path[i + 1].At - _path[i].At)));
    }

    internal void Show(float part) => Pos = Vector2.Lerp(_was, _now, part);

    public bool Has(EntFlags f) => (Flags & f) != 0;
    public bool Left => Has(EntFlags.Left);
}

public readonly record struct HandView(int Mag, float Reload, float Heat, bool Overheated);
public readonly record struct ExitView(Side Side, int X, int Y, Ability Gate, bool Used);
public sealed record RoomView(int Id, int X, int Y, int CW, int CH, int Ring, RoomKind Kind, Theme Theme, ExitView[] Exits);
public readonly record struct RosterEntry(int Id, string Name, int World, int Home, int Ring, int Bounty, uint Kills, uint Deaths);

public sealed class ClientRoom
{
    public required ushort Serial, SelfId;
    public required int World, Id, Ring;
    public required RoomKind Kind;
    public required Theme Theme;
    public required TileGrid Grid;
    public required List<Gate> Gates;
    public readonly Dictionary<ushort, Ghost> Ghosts = new();
}

public enum LinkState { Connecting, Joined, Refused, Lost }

/// Client half of the protocol: predicts its own movement and interpolates everything else.
public sealed class GameClient
{
    const int History = 240, HelloTicks = 15, ResendTicks = 6, TimeoutTicks = 8 * 60;

    readonly ILink _net;
    readonly string _name;
    readonly ulong _nonce = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8));
    readonly byte[]? _secret;
    readonly byte[] _token = new byte[Wire.TokenSize];
    ulong _cookie, _key;
    uint _slot;
    readonly StreamReceiver _stream = new();
    readonly List<(ushort Seq, byte[] Bytes)> _commands = new();
    ushort _commandSeq;
    int _tick, _heard, _nextHello, _nextCommands;
    readonly List<InputFrame> _pending = new();
    uint _seq;
    /// The update being put together: its tick and which of its parts have come.
    uint _state, _parts;
    /// The server's time, in ticks, that everything but the player is shown at. It runs behind the updates by more or less the
    /// longest time between two of them, so there is always one to move toward.
    double _clock;
    internal const int Behind = 3;
    Vector2 _was, _now;
    bool _jumped;
    MoveState _move;

    /// Servers recognize whoever has the same secret, but never get to see it.
    public GameClient(ILink net, string name, byte[]? secret = null)
    {
        _net = net;
        _secret = secret;
        _name = new string(name.Where(c => c is >= ' ' and <= '~').Take(Wire.MaxName).ToArray());
    }

    public LinkState Link { get; private set; }
    public string LinkError { get; private set; } = "";
    /// This player's id within the match, from 1.
    public int Session { get; private set; }
    /// This player's place among everyone on the server.
    public uint Slot => _slot;
    public ClientRoom? Room { get; private set; }
    public MoveState Move => _move;
    /// What is left of the last corrections by the server, which are not shown all at once.
    public Vector2 Smoothing { get; private set; }
    /// Where to draw the player.
    public Vector2 Shown { get; private set; }
    public float Hp { get; private set; } = 100;
    public float MaxHp { get; private set; } = 100;
    /// What the health bar shows, as a fraction.
    public float ShownHp { get; private set; } = 1;
    /// Same for everyone on the server. The pattern of a spray, like the pellets of a shotgun, is drawn from it.
    public uint SpraySeed { get; private set; }
    public bool Alive { get; private set; }
    public string? KilledBy { get; private set; }
    public float Breath { get; private set; } = 1;
    public bool Stunned { get; private set; }
    public bool Scoped { get; private set; }
    public HandView LeftHand { get; private set; }
    public HandView RightHand { get; private set; }
    public int Abilities { get; private set; }
    public Inventory Bag { get; } = new();
    public int BagVersion { get; private set; }
    /// What this player has scanned in this life, oldest first.
    public List<LogEntry> Logs { get; } = new();
    public Dictionary<int, Dictionary<int, RoomView>> Maps { get; } = new();
    public Dictionary<int, List<(int X, int Y, RoomKind Kind)>> Markers { get; } = new();
    /// What the radar in hand finds: 0 for the unoxcyte or a player's id, and where in cells of the map.
    public List<(int Who, float X, float Y)> Radar { get; } = new();
    public List<RosterEntry> Roster { get; } = new();
    /// The world this player started this life in.
    public int Home => Roster.FirstOrDefault(r => r.Id == Session).Home;
    /// Players in this player's world who come from another.
    public int Hunters => Roster.Count(r => r.Id != Session && r.World == Home && r.Home != Home);
    /// Where the owner of the world this player broke into is, in cells of the map, if they have a tracker.
    public (float X, float Y)? Prey
    {
        get
        {
            if (Room == null || Room.World == Home) return null;
            int owner = Roster.FirstOrDefault(r => r.Home == Room.World).Id;
            foreach (var (who, x, y) in Radar)
                if (who != 0 && who == owner) return (x, y);
            return null;
        }
    }
    public List<string> Toasts { get; } = new();
    /// Small things picked up since the interface last emptied this.
    public List<(PickupKind Kind, int Sub, int Count)> Gained { get; } = new();
    /// Every notice since the sounds last emptied this.
    public List<NoticeKind> Noticed { get; } = new();
    public List<Fx> Fx { get; } = new();
    public List<int> ChangedTiles { get; } = new();
    public (int Id, string Name)? Victor { get; private set; }

    public WeaponType LeftWeapon => Bag.Hand(0)?.Type ?? WeaponType.None;
    public WeaponType RightWeapon => Bag.Hand(1)?.Type ?? WeaponType.None;

    public void Tick(Btn buttons, float aim)
    {
        _tick++;
        for (int i = 0; i < 4096 && _net.TryReceive(out ArraySegment<byte> data); i++) Handle(data);
        if (Link == LinkState.Connecting) Greet();
        if (Link != LinkState.Joined) return;
        if (_tick - _heard > TimeoutTicks)
        {
            (Link, LinkError) = (LinkState.Lost, "CONNECTION LOST");
            return;
        }

        bool playing = Room != null && KilledBy == null;
        if (playing)
        {
            var f = new InputFrame { Seq = ++_seq, Buttons = buttons, Aim = InputFrame.PackAngle(aim) };
            _pending.Add(f);
            if (_pending.Count > History) _pending.RemoveAt(0);
            if (Alive) Predict(f);
        }
        SendInput(playing ? Math.Min(Wire.InputRedundancy, _pending.Count) : 0);
        SendCommands();
        if (Room == null) return;

        Smoothing *= 0.8f;
        _was = _now;
        _now = _move.Pos + Smoothing;
        if (_jumped || Vector2.Distance(_was, _now) > 32) _was = _now;
        _jumped = false;
        _clock++;
        foreach (Ghost g in Room.Ghosts.Values)
        {
            g.Follow(_clock);
            g.Age += PlayerMove.Dt;
            g.HurtFlash = MathF.Max(0, g.HurtFlash - PlayerMove.Dt);
            g.ShownHp = Ease(g.ShownHp, g.Hp);
        }
        ShownHp = Ease(ShownHp, Hp / MaxHp);
        Show(1);
    }

    /// One tick of a health bar on its way.
    static float Ease(float shown, float real) => MathF.Abs(real - shown) < 0.004f ? real : shown + (real - shown) * 0.2f;

    /// Puts everything where it is to be drawn this far, from 0 to 1, between the last tick but one and the last.
    public void Show(float part)
    {
        Shown = Vector2.Lerp(_was, _now, part);
        if (Room == null) return;
        foreach (Ghost g in Room.Ghosts.Values) g.Show(part);
    }

    void Synchronize(uint tick)
    {
        double off = tick - Behind - _clock;
        _clock += Math.Abs(off) > 8 ? off : off * 0.1;
    }

    void Greet()
    {
        if (_tick < _nextHello) return;
        _nextHello = _tick + HelloTicks;
        Span<byte> packet = stackalloc byte[Wire.HelloSize];
        packet.Clear();
        var w = new WireWriter(packet);
        w.U8((int)Wire.Ask.Hello);
        w.U16(Wire.Version);
        w.U64(_nonce);
        w.U64(_cookie);
        foreach (byte b in _token) w.U8(b);
        w.Text(_name);
        _net.Send(packet);
    }

    WireWriter Begin(Span<byte> packet, Wire.Ask ask)
    {
        var w = new WireWriter(packet);
        w.U8((int)ask);
        w.U32(_slot);
        w.U64(_key);
        return w;
    }

    /// Also tells the server what has arrived, so it goes out every tick even when there is no input.
    void SendInput(int n)
    {
        WireWriter w = Begin(stackalloc byte[64], Wire.Ask.Input);
        w.U32(_stream.Have);
        w.U8(n);
        for (int i = _pending.Count - n; i < _pending.Count; i++)
        {
            w.U32(_pending[i].Seq);
            w.U16((int)_pending[i].Buttons);
            w.U16(_pending[i].Aim);
        }
        _net.Send(w.Written);
    }

    /// Repeats commands until the server says it has carried them out.
    void SendCommands()
    {
        if (_commands.Count == 0 || _tick < _nextCommands) return;
        _nextCommands = _tick + ResendTicks;
        int n = Math.Min(Wire.MaxCommands, _commands.Count);
        WireWriter w = Begin(stackalloc byte[64], Wire.Ask.Command);
        w.U16(_commands[0].Seq);
        w.U8(n);
        for (int i = 0; i < n; i++)
            foreach (byte b in _commands[i].Bytes) w.U8(b);
        _net.Send(w.Written);
    }

    void Predict(InputFrame f)
    {
        if (Stunned) f.Buttons = Btn.None;
        PlayerMove.Step(ref _move, f, Room!.Grid, Room.Gates, Abilities);
    }

    public void MoveItem(int id, Zone z, int x, int y, int rot) => Order(Wire.Command.Move, id, (int)z, x, y, rot);
    public void UseItem(int id) => Order(Wire.Command.Use, id);
    public void Spawn(PickupKind kind, int sub) => Order(Wire.Command.Conjure, (int)kind, sub);
    public void Spawn(Species s) => Order(Wire.Command.Hatch, (int)s);
    public void SelectLayout(int layout) => Order(Wire.Command.SelectLayout, layout);
    public void ScrollLayout(int dir) => Order(Wire.Command.ScrollLayout, dir > 0 ? 1 : 0);
    public void Craft(int recipe) => Order(Wire.Command.Craft, recipe);
    public void Discard(int id) => Order(Wire.Command.Discard, id);

    void Order(Wire.Command command, params int[] fields)
    {
        var bytes = new byte[Wire.CommandSize];
        bytes[0] = (byte)command;
        for (int i = 0; i < fields.Length; i++) bytes[i + 1] = (byte)fields[i];
        _commands.Add((++_commandSeq, bytes));
        if (_commands.Count <= Wire.MaxCommands) _nextCommands = _tick;
    }

    public void Close()
    {
        if (Link == LinkState.Joined)
        {
            // Nobody will be here to repeat it, and otherwise the server waits for a timeout.
            WireWriter w = Begin(stackalloc byte[16], Wire.Ask.Leave);
            for (int i = 0; i < 3; i++) _net.Send(w.Written);
        }
        _net.Close();
    }

    void Handle(ReadOnlySpan<byte> data)
    {
        try
        {
            Dispatch(new WireReader(data));
        }
        catch (WireException) { }
    }

    void Dispatch(WireReader r)
    {
        var tell = (Wire.Tell)r.U8();
        if (tell is Wire.Tell.State or Wire.Tell.Stream)
        {
            if (Link != LinkState.Joined) return;
            _heard = _tick;
            if (tell == Wire.Tell.State) ReadState(r);
            else
            {
                _stream.Add(r.U32(), r.Rest);
                for (int i = 0; i < 100_000 && _stream.TryRead(out ReadOnlySpan<byte> message); i++) Read(new WireReader(message));
            }
            return;
        }
        if (Link != LinkState.Connecting || r.U64() != _nonce) return;
        switch (tell)
        {
            case Wire.Tell.Challenge:
                _cookie = r.U64();
                ulong salt = r.U64();
                if (_secret != null && salt != 0) SHA256.HashData([.. _secret, .. BitConverter.GetBytes(salt)]).AsSpan(0, Wire.TokenSize).CopyTo(_token);
                _nextHello = _tick;
                break;
            case Wire.Tell.Refused:
                (Link, LinkError) = (LinkState.Refused, r.U8() == 0 ? "SERVER RUNS ANOTHER VERSION" : "SERVER FULL");
                break;
            case Wire.Tell.Welcome:
                _slot = r.U32();
                _key = r.U64();
                Session = r.U8();
                SpraySeed = r.U32();
                Link = LinkState.Joined;
                _heard = _tick;
                break;
        }
    }

    void Read(WireReader r)
    {
        switch ((Wire.Message)r.U8())
        {
            case Wire.Message.NewRun:
                Victor = null;
                Maps.Clear();
                Markers.Clear();
                Radar.Clear();
                Logs.Clear();
                break;
            case Wire.Message.Room: ReadRoom(r); break;
            case Wire.Message.Tiles: ReadTiles(r); break;
            case Wire.Message.Bag: ReadInventory(r); break;
            case Wire.Message.Map: ReadMap(r); break;
            case Wire.Message.Marker:
                int marked = r.U16();
                Markers[marked] = new();
                for (int i = 0, n = r.U8(); i < n; i++)
                {
                    var kind = (RoomKind)r.U8();
                    Markers[marked].Add((r.I8(), r.I8(), kind));
                }
                break;
            case Wire.Message.Roster:
                Roster.Clear();
                for (int i = 0, n = r.U8(); i < n; i++)
                    Roster.Add(new RosterEntry(r.U8(), r.Text(), r.U16(), r.U16(), r.U8(), r.U8(), r.U32(), r.U32()));
                break;
            case Wire.Message.Text: Toasts.Add(r.Text()); break;
            case Wire.Message.Notice:
                var (notice, item, sub, level) = ((NoticeKind)r.U8(), (PickupKind)r.U8(), r.U8(), r.U8());
                Noticed.Add(notice);
                if (notice == NoticeKind.Gained) Gained.Add((item, sub, level));
                else if (notice == NoticeKind.Scanned)
                {
                    LogEntry seen = LogEntry.Of((EntKind)item, sub, level);
                    if (Logs.Contains(seen)) break;
                    Logs.Add(seen);
                    Toasts.Add("LOGGED: " + seen.Name);
                }
                else Toasts.Add(Notices.Text(notice, item, sub, level));
                break;
            case Wire.Message.Claimed:
                r.U8();
                string victim = r.Text();
                Toasts.Add($"{victim} WAS CLAIMED BY {ReadKiller(ref r)}");
                break;
            case Wire.Message.Died:
                r.U8();
                r.Text();
                KilledBy = ReadKiller(ref r);
                (Alive, Hp) = (false, 0);
                _pending.Clear();
                Room?.Ghosts.Remove(Room.SelfId);
                break;
            case Wire.Message.Radar:
                Radar.Clear();
                for (int i = 0, n = r.U8(); i < n; i++) Radar.Add((r.U8(), (short)r.U16() / 32f, (short)r.U16() / 32f));
                break;
            case Wire.Message.Victory: Victor = (r.U8(), r.Text()); break;
        }
    }

    static string ReadKiller(ref WireReader r) => Notices.Killer(r.Bool(), (EntKind)r.U8(), r.U8(), r.Text());

    static Cell ReadCell(ref WireReader r)
    {
        int v = r.U16();
        return new Cell { Mat = (Mat)(v & 127), Fire = (byte)(v >> 7 & 1), Level = (byte)(v >> 8 & 15), Fluid = (Fluid)(v >> 12) };
    }

    void ReadRoom(WireReader r)
    {
        ushort serial = r.U16();
        int world = r.U16(), id = r.U16();
        var kind = (RoomKind)r.U8();
        var theme = (Theme)r.U8();
        int ring = r.U8();
        ushort self = r.U16();
        int w = r.U16(), h = r.U16();
        var gates = new List<Gate>();
        for (int i = 0, n = r.U8(); i < n; i++) gates.Add(new Gate((Ability)r.U8(), r.F32(), r.F32(), r.F32(), r.F32()));
        var grid = new TileGrid(w, h);
        for (int i = 0; i < grid.Cells.Length;)
        {
            int run = r.U8();
            Cell c = ReadCell(ref r);
            if (run == 0) throw new WireException();
            for (int k = 0; k < run && i < grid.Cells.Length; k++) grid.Cells[i++] = c;
        }
        Room = new ClientRoom { Serial = serial, SelfId = self, World = world, Id = id, Ring = ring, Kind = kind, Theme = theme, Grid = grid, Gates = gates };
        KilledBy = null;
        ChangedTiles.Clear();
        Fx.Clear();
        Alive = false;
        _jumped = true;
    }

    void ReadTiles(WireReader r)
    {
        if (Room == null || r.U16() != Room.Serial) return;
        for (int i = 0, n = r.U16(); i < n; i++)
        {
            int k = r.U16();
            Cell c = ReadCell(ref r);
            if (k >= Room.Grid.Cells.Length) continue;
            Room.Grid.Cells[k] = c;
            ChangedTiles.Add(k);
        }
    }

    void ReadState(WireReader r)
    {
        if (r.U16() != Room?.Serial || KilledBy != null) return;
        uint tick = r.U32();
        int part = r.U8(), parts = r.U8();
        if (tick < _state || part >= Math.Min(parts, (byte)32)) return;
        if (tick > _state)
        {
            (_state, _parts) = (tick, 0);
            Synchronize(tick);
        }
        if ((_parts & 1u << part) != 0) return;
        _parts |= 1u << part;
        if (part == 0) ReadSelf(ref r);

        for (int i = 0, n = r.U8(); i < n; i++) ReadGhost(ref r, tick);
        for (int i = 0, n = r.U8(); i < n; i++) Fx.Add(new Fx((FxKind)r.U8(), P: r.U8(), A: r.Spot(), B: r.Spot()));
        if (Fx.Count > 2000) Fx.RemoveRange(0, 1000);

        if (Room.Ghosts.TryGetValue(Room.SelfId, out Ghost? self) && self.Seen == tick && (_parts & 1) != 0) Alive = true;
        if (BitOperations.PopCount(_parts) < parts) return;
        // Whatever is missing from a complete update is gone.
        foreach (ushort id in Room.Ghosts.Where(k => k.Value.Seen != tick).Select(k => k.Key).ToArray()) Room.Ghosts.Remove(id);
    }

    static HandView ReadHand(ref WireReader r) => new(r.U8(), r.Fraction(), r.Fraction(), r.Bool());

    void ReadSelf(ref WireReader r)
    {
        uint ack = r.U32();
        ushort done = r.U16();
        _commands.RemoveAll(c => (short)(c.Seq - done) <= 0);
        var m = new MoveState
        {
            Pos = r.V2(), Vel = r.V2(), DashDir = r.V2(), Coyote = r.F32(), Buffer = r.F32(), DashTime = r.F32(), DashCool = r.F32(), DropTime = r.F32(), Fuel = r.F32(),
            Face = r.I8(), Wall = r.I8(), Kicked = r.I8(), AirJumps = r.U8(), Ground = r.Bool(), Climb = r.Bool(), Jet = r.Bool(), Held = r.Bool(), Prev = (Btn)r.U16(),
        };
        Hp = r.F32();
        MaxHp = r.F32();
        Breath = r.Fraction();
        Stunned = r.Bool();
        Scoped = r.Bool();
        LeftHand = ReadHand(ref r);
        RightHand = ReadHand(ref r);

        Vector2 before = _move.Pos;
        _move = m;
        _pending.RemoveAll(f => f.Seq <= ack);
        foreach (InputFrame f in _pending) Predict(f);
        Vector2 err = before - _move.Pos;
        Smoothing = !Alive || err.Length() > 48 ? Vector2.Zero : Smoothing + err;
    }

    void ReadGhost(ref WireReader r, uint tick)
    {
        ushort id = r.U16();
        if (!Room!.Ghosts.TryGetValue(id, out Ghost? g)) Room.Ghosts[id] = g = new Ghost { Id = id };
        g.Kind = (EntKind)r.U8();
        g.Sub = r.U8();
        g.Arrive(tick, r.Spot());
        g.Flags = (EntFlags)r.U16();
        g.Anim = r.U8();
        float hp = r.Fraction();
        if (g.Seen != 0 && hp < g.Hp - 0.002f) g.HurtFlash = 0.08f;
        if (g.Seen == 0) g.ShownHp = hp;
        g.Hp = hp;
        g.Angle = r.U8() / 256f * MathF.Tau;
        g.A = r.U8();
        g.B = r.U8();
        g.Seen = tick;
    }

    void ReadInventory(WireReader r)
    {
        Abilities = (int)r.U32();
        Bag.Items.Clear();
        for (int i = 0, n = r.U8(); i < n; i++)
        {
            var item = new Item { Id = r.U8(), Kind = (PickupKind)r.U8(), Sub = r.U8(), Count = r.U8() };
            int level = r.U8();
            float condition = r.Fraction();
            (item.Zone, item.X, item.Y, item.Rot) = ((Zone)r.U8(), r.U8(), r.U8(), r.U8());
            if (item.Kind == PickupKind.Weapon) item.Weapon = new Weapon((WeaponType)item.Sub, level, condition);
            Bag.Items.Add(item);
        }
        Bag.Layout = Math.Min((int)r.U8(), Inventory.Layouts - 1);
        BagVersion++;
    }

    void ReadMap(WireReader r)
    {
        int world = r.U16();
        if (!Maps.TryGetValue(world, out var map)) Maps[world] = map = new();
        for (int i = 0, n = r.U8(); i < n; i++)
        {
            int id = r.U16(), x = r.I8(), y = r.I8(), cw = r.U8(), ch = r.U8();
            int ring = r.U8();
            var kind = (RoomKind)r.U8();
            var theme = (Theme)r.U8();
            var exits = new ExitView[r.U8()];
            for (int k = 0; k < exits.Length; k++) exits[k] = new ExitView((Side)r.U8(), r.I8(), r.I8(), (Ability)r.U8(), r.Bool());
            map[id] = new RoomView(id, x, y, cw, ch, ring, kind, theme, exits);
        }
    }
}

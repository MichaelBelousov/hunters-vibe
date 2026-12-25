using System.Numerics;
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
    public Vector2 Pos, PrevPos, NextPos, Vel;
    public uint Seen;
    public float Age, HurtFlash;

    public bool Has(EntFlags f) => (Flags & f) != 0;
    public bool Left => Has(EntFlags.Left);
}

public readonly record struct HandView(int Mag, float Reload, float Heat, bool Overheated);
public readonly record struct ExitView(Side Side, int X, int Y, Ability Gate, bool Used);
public sealed record RoomView(int Id, int X, int Y, int CW, int CH, int Ring, RoomKind Kind, Theme Theme, ExitView[] Exits);
public readonly record struct RosterEntry(int Id, string Name, int World, int Home, int Ring, int Bounty, int Kills);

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
    const int History = 240;

    readonly ITransport _net;
    readonly string _name;
    readonly List<InputFrame> _pending = new();
    uint _seq, _lastSnap;
    float _sinceSnap;
    MoveState _move;

    public GameClient(ITransport net, string name)
    {
        _net = net;
        _name = name;
    }

    public LinkState Link { get; private set; }
    public string LinkError { get; private set; } = "";
    public int Session { get; private set; }
    public ClientRoom? Room { get; private set; }
    public MoveState Move => _move;
    public Vector2 Smoothing { get; private set; }
    public float Hp { get; private set; } = 100;
    public float MaxHp { get; private set; } = 100;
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
    public Dictionary<int, Dictionary<int, RoomView>> Maps { get; } = new();
    public Dictionary<int, List<(int X, int Y, RoomKind Kind)>> Markers { get; } = new();
    public List<RosterEntry> Roster { get; } = new();
    public List<string> Toasts { get; } = new();
    public List<Fx> Fx { get; } = new();
    public List<int> ChangedTiles { get; } = new();
    public (int Id, string Name)? Victor { get; private set; }

    public WeaponType LeftWeapon => Bag.Hand(0)?.Type ?? WeaponType.None;
    public WeaponType RightWeapon => Bag.Hand(1)?.Type ?? WeaponType.None;

    public void Tick(Btn buttons, float aim)
    {
        _net.Poll();
        for (int i = 0; i < 4096 && _net.TryNext(out NetEvent e); i++) Handle(e);
        if (Link != LinkState.Joined || Room == null) return;

        var f = new InputFrame { Seq = ++_seq, Buttons = buttons, Aim = InputFrame.PackAngle(aim) };
        _pending.Add(f);
        if (_pending.Count > History) _pending.RemoveAt(0);
        int n = Math.Min(Protocol.InputRedundancy, _pending.Count);
        var w = new PacketWriter(Ask.Input).U8(n);
        for (int i = _pending.Count - n; i < _pending.Count; i++) w.U32(_pending[i].Seq).U16((int)_pending[i].Buttons).U16(_pending[i].Aim);
        _net.Send(Protocol.ServerPeer, w.Done(), false);

        if (Alive) Predict(f);
        Smoothing *= 0.8f;
        _sinceSnap += PlayerMove.Dt;
        float t = Math.Clamp(_sinceSnap / (2.5f * PlayerMove.Dt), 0, 1);
        foreach (Ghost g in Room.Ghosts.Values)
        {
            g.Pos = Vector2.Lerp(g.PrevPos, g.NextPos, t);
            g.Age += PlayerMove.Dt;
            g.HurtFlash = MathF.Max(0, g.HurtFlash - PlayerMove.Dt);
        }
    }

    void Predict(InputFrame f)
    {
        if (Stunned) f.Buttons = Btn.None;
        PlayerMove.Step(ref _move, f, Room!.Grid, Room.Gates, Abilities);
    }

    public void MoveItem(int id, Zone z, int x, int y, int rot) => Send(new PacketWriter(Ask.Move).U8(id).U8((int)z).U8(x).U8(y).U8(rot));
    public void UseItem(int id) => Send(new PacketWriter(Ask.Use).U8(id));
    public void Spawn(PickupKind kind, int sub) => Send(new PacketWriter(Ask.Spawn).U8((int)kind).U8(sub));
    public void SelectLayout(int layout) => Send(new PacketWriter(Ask.Layout).U8(layout));
    public void ScrollLayout(int dir) => Send(new PacketWriter(Ask.Scroll).Bool(dir > 0));
    public void Craft(int recipe) => Send(new PacketWriter(Ask.Craft).U8(recipe));
    public void Discard(int id) => Send(new PacketWriter(Ask.Discard).U8(id));
    void Send(PacketWriter w) => _net.Send(Protocol.ServerPeer, w.Done(), true);
    public void Close() => _net.Close();

    void Handle(NetEvent e)
    {
        switch (e.Kind)
        {
            case NetEventKind.Connected:
                Send(new PacketWriter(Ask.Hello).U16(Protocol.Version).Str(_name));
                return;
            case NetEventKind.Disconnected:
                if (Link != LinkState.Refused) (Link, LinkError) = (LinkState.Lost, "CONNECTION LOST");
                return;
        }
        try
        {
            Dispatch(new PacketReader(e.Data));
        }
        catch (PacketException) { }
    }

    void Dispatch(PacketReader r)
    {
        switch ((Op)r.U8())
        {
            case Op.Welcome:
                Session = r.U8();
                Link = LinkState.Joined;
                break;
            case Op.Refused:
                (Link, LinkError) = (LinkState.Refused, r.Str());
                break;
            case Op.Room: ReadRoom(r); break;
            case Op.Tiles: ReadTiles(r); break;
            case Op.Snap: ReadSnap(r); break;
            case Op.Inventory: ReadInventory(r); break;
            case Op.Map: ReadMap(r); break;
            case Op.Marker:
                int marked = r.U16();
                Markers[marked] = new();
                for (int i = 0, n = r.U8(); i < n; i++)
                {
                    var kind = (RoomKind)r.U8();
                    Markers[marked].Add((r.I16(), r.I16(), kind));
                }
                break;
            case Op.Roster:
                Roster.Clear();
                for (int i = 0, n = r.U8(); i < n; i++)
                    Roster.Add(new RosterEntry(r.U8(), r.Str(), r.U16(), r.U16(), r.U8(), r.U8(), r.U8()));
                break;
            case Op.Toast: Toasts.Add(r.Str()); break;
            case Op.Died:
                KilledBy = r.Str();
                (Alive, Hp) = (false, 0);
                Room?.Ghosts.Remove(Room.SelfId);
                break;
            case Op.NewRun:
                Victor = null;
                Maps.Clear();
                Markers.Clear();
                break;
            case Op.Victory: Victor = (r.U8(), r.Str()); break;
        }
    }

    static Cell ReadCell(PacketReader r)
    {
        var mat = (Mat)r.U8();
        byte fl = r.U8();
        return new Cell { Mat = mat, Fluid = (Fluid)(fl >> 4), Level = (byte)(fl & 15), Fire = (byte)(r.Bool() ? 1 : 0) };
    }

    void ReadRoom(PacketReader r)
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
            Cell c = ReadCell(r);
            if (run == 0) throw new PacketException();
            for (int k = 0; k < run && i < grid.Cells.Length; k++) grid.Cells[i++] = c;
        }
        Room = new ClientRoom { Serial = serial, SelfId = self, World = world, Id = id, Ring = ring, Kind = kind, Theme = theme, Grid = grid, Gates = gates };
        KilledBy = null;
        ChangedTiles.Clear();
        Fx.Clear();
        Alive = false;
    }

    void ReadTiles(PacketReader r)
    {
        if (Room == null || r.U16() != Room.Serial) return;
        for (int i = 0, n = r.U16(); i < n; i++)
        {
            int k = r.U16();
            Cell c = ReadCell(r);
            if (k >= Room.Grid.Cells.Length) continue;
            Room.Grid.Cells[k] = c;
            ChangedTiles.Add(k);
        }
    }

    void ReadSnap(PacketReader r)
    {
        if (Room == null || KilledBy != null || r.U16() != Room.Serial) return;
        uint tick = r.U32();
        if (tick <= _lastSnap) return;
        _lastSnap = tick;
        _sinceSnap = 0;
        uint ack = r.U32();
        var m = new MoveState
        {
            Pos = r.V2(), Vel = r.V2(), DashDir = r.V2(), Coyote = r.F32(), Buffer = r.F32(), DashTime = r.F32(), DashCool = r.F32(),
            DropTime = r.F32(), Face = (sbyte)(r.U8() - 1), Wall = (sbyte)(r.U8() - 1), Kicked = (sbyte)(r.U8() - 1), AirJumps = r.U8(), Ground = r.Bool(), Climb = r.Bool(), Prev = (Btn)r.U16(),
        };
        Hp = r.F32();
        MaxHp = r.F32();
        Stunned = r.Bool();
        Scoped = r.Bool();
        Breath = r.U8() / 255f;
        LeftHand = new HandView(r.U8(), r.U8() / 255f, r.U8() / 255f, r.Bool());
        RightHand = new HandView(r.U8(), r.U8() / 255f, r.U8() / 255f, r.Bool());

        bool fresh = !Alive;
        Vector2 before = _move.Pos;
        _move = m;
        _pending.RemoveAll(f => f.Seq <= ack);
        foreach (InputFrame f in _pending) Predict(f);
        Vector2 err = before - _move.Pos;
        Smoothing = fresh || err.Length() > 48 ? Vector2.Zero : Smoothing + err;

        for (int i = 0, n = r.U16(); i < n; i++)
        {
            ushort id = r.U16();
            if (!Room.Ghosts.TryGetValue(id, out Ghost? g)) Room.Ghosts[id] = g = new Ghost { Id = id };
            g.Kind = (EntKind)r.U8();
            g.Sub = r.U8();
            Vector2 pos = r.Fix();
            g.PrevPos = g.Seen == 0 || Vector2.Distance(pos, g.Pos) > 64 ? pos : g.Pos;
            g.Vel = pos - g.NextPos;
            g.NextPos = pos;
            if (g.Seen == 0) g.Pos = pos;
            g.Flags = (EntFlags)r.U16();
            g.Anim = r.U8();
            float hp = r.U8() / 255f;
            if (g.Seen != 0 && hp < g.Hp - 0.002f) g.HurtFlash = 0.08f;
            g.Hp = hp;
            g.Angle = r.U8() / 256f * MathF.Tau;
            g.A = r.U8();
            g.B = r.U8();
            g.Seen = tick;
        }
        Alive = Room.Ghosts.TryGetValue(Room.SelfId, out Ghost? self) && self.Seen == tick;
        foreach (ushort id in Room.Ghosts.Where(k => k.Value.Seen != tick).Select(k => k.Key).ToArray()) Room.Ghosts.Remove(id);
        for (int i = 0, n = r.U8(); i < n; i++) Fx.Add(new Fx((FxKind)r.U8(), r.Fix(), r.Fix(), r.U8()));
        if (Fx.Count > 2000) Fx.RemoveRange(0, 1000);
    }

    void ReadInventory(PacketReader r)
    {
        Abilities = r.U8();
        Bag.Items.Clear();
        for (int i = 0, n = r.U8(); i < n; i++)
        {
            var item = new Item { Id = r.U8(), Kind = (PickupKind)r.U8(), Sub = r.U8(), Count = r.U8() };
            int level = r.U8();
            float condition = r.U8() / 255f;
            (item.Zone, item.X, item.Y, item.Rot) = ((Zone)r.U8(), r.U8(), r.U8(), r.U8());
            if (item.Kind == PickupKind.Weapon) item.Weapon = new Weapon((WeaponType)item.Sub, level) { Condition = condition };
            Bag.Items.Add(item);
        }
        Bag.Layout = Math.Min(r.U8(), (byte)(Inventory.Layouts - 1));
        for (int k = 0; k < Inventory.Layouts; k++) Bag.SetLayout(k, Bag.Find(r.U8()), Bag.Find(r.U8()));
        BagVersion++;
    }

    void ReadMap(PacketReader r)
    {
        int world = r.U16();
        if (!Maps.TryGetValue(world, out var map)) Maps[world] = map = new();
        for (int i = 0, n = r.U8(); i < n; i++)
        {
            int id = r.U16(), x = r.I16(), y = r.I16(), cw = r.U8(), ch = r.U8();
            int ring = r.U8();
            var kind = (RoomKind)r.U8();
            var theme = (Theme)r.U8();
            var exits = new ExitView[r.U8()];
            for (int k = 0; k < exits.Length; k++) exits[k] = new ExitView((Side)r.U8(), r.I16(), r.I16(), (Ability)r.U8(), r.Bool());
            map[id] = new RoomView(id, x, y, cw, ch, ring, kind, theme, exits);
        }
    }
}

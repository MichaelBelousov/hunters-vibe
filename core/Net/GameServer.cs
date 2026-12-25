using System.Numerics;
using Bounty.Core.Sim;
using Bounty.Core.World;

namespace Bounty.Core.Net;

public sealed record LegacyConfig
{
    public ulong Seed { get; init; } = 1;
    public int MaxPlayers { get; init; } = 16;
    public float RespawnSeconds { get; init; } = 3;
    public float RoundResetSeconds { get; init; } = 25;
    /// Lets every client spawn items. Only for debug builds and tests.
    public bool Cheats { get; init; }
}

public sealed class WorldInstance
{
    public required int Id;
    public required int Owner;
    public required WorldMap Map;
    public readonly Dictionary<int, RoomSim> Rooms = new();
    public readonly Dictionary<int, int> Tally = new();
    public bool Powered;
}

public sealed class Session
{
    public required int Peer, Id;
    public string Name = "";
    public required PlayerEnt Ent;
    public WorldInstance World = null!;
    public RoomSim? Room;
    public ushort Serial;
    public int Home;
    public uint Ack;
    public int Starved;
    public float RespawnIn;
    public bool InvDirty;
    public readonly SortedDictionary<uint, InputFrame> Inputs = new();
    public readonly Dictionary<int, HashSet<int>> Known = new();
}

/// Authoritative server. Each player owns a world; a room only simulates while someone is in it, and each client hears
/// only about the room it occupies.
public sealed partial class GameServer : IRoomHost
{
    const int SnapEvery = 2, MaxQueued = 12;

    readonly ITransport _net;
    readonly LegacyConfig _cfg;
    readonly Dictionary<int, Session> _sessions = new();
    readonly Dictionary<int, WorldInstance> _worlds = new();
    readonly List<Action> _after = new();
    int _nextWorld = 1, _round;
    uint _tick;
    bool _rosterDirty;
    float _resetIn;

    public GameServer(ITransport net, LegacyConfig cfg)
    {
        _net = net;
        _cfg = cfg;
    }

    public IReadOnlyCollection<Session> Sessions => _sessions.Values;
    public IReadOnlyDictionary<int, WorldInstance> Worlds => _worlds;
    public string? Winner { get; private set; }
    public Action<string>? Log { get; set; }

    public void Tick()
    {
        _tick++;
        _net.Poll();
        for (int i = 0; i < 4096 && _net.TryNext(out NetEvent e); i++) Handle(e);

        var active = new HashSet<RoomSim>();
        foreach (Session s in _sessions.Values.ToArray())
        {
            if (s.Room == null)
            {
                s.RespawnIn -= PlayerMove.Dt;
                if (s.RespawnIn <= 0) Respawn(s);
                continue;
            }
            Advance(s);
            if (s.Room != null) active.Add(s.Room);
        }
        foreach (RoomSim r in active) r.Tick();
        foreach (Action a in _after.ToArray()) a();
        _after.Clear();

        foreach (RoomSim r in active) Broadcast(r);
        foreach (Session s in _sessions.Values)
            if (s.InvDirty) SendInventory(s);
        if (_rosterDirty || _tick % 60 == 0) SendRoster();
        if (Winner != null && (_resetIn -= PlayerMove.Dt) <= 0) ResetRound();
    }

    void Handle(NetEvent e)
    {
        if (e.Kind == NetEventKind.Disconnected)
        {
            Drop(e.Peer);
            return;
        }
        if (e.Kind != NetEventKind.Data) return;
        try
        {
            Dispatch(e.Peer, new PacketReader(e.Data));
        }
        catch (PacketException) { }
    }

    void Dispatch(int peer, PacketReader r)
    {
        var op = (Ask)r.U8();
        if (op == Ask.Hello)
        {
            Join(peer, r);
            return;
        }
        if (!_sessions.TryGetValue(peer, out Session? s)) return;
        PlayerEnt p = s.Ent;
        switch (op)
        {
            case Ask.Input:
                int n = r.U8();
                for (int i = 0; i < Math.Min(n, LegacyProtocol.InputRedundancy); i++)
                {
                    var f = new InputFrame { Seq = r.U32(), Buttons = (Btn)r.U16(), Aim = r.U16() };
                    if (f.Seq > s.Ack && f.Seq < s.Ack + 600) s.Inputs[f.Seq] = f;
                }
                break;
            case Ask.Move:
                Item? moved = p.Bag.Find(r.U8());
                var zone = (Zone)r.U8();
                int x = r.U8(), y = r.U8(), rot = r.U8() & 3;
                if (moved == null || zone > Zone.Pack) break;
                p.Bag.Move(moved, zone, x, y, rot);
                p.Refresh();
                s.InvDirty = true;
                break;
            case Ask.Use:
                s.Room?.UseItem(p, p.Bag.Find(r.U8()));
                break;
            case Ask.Layout:
                int layout = r.U8();
                if (layout < Inventory.Layouts) s.Room?.SelectLayout(p, layout);
                break;
            case Ask.Scroll:
                s.Room?.ScrollLayout(p, r.Bool() ? 1 : -1);
                break;
            case Ask.Spawn:
                var spawn = ((PickupKind)r.U8(), (int)r.U8());
                if (!_cfg.Cheats) Toast(s, "CHEATS ARE OFF ON THIS SERVER");
                else if (!p.Dead && ItemInfo.All.Contains(spawn)) s.Room?.Conjure(p, spawn.Item1, spawn.Item2);
                break;
            case Ask.Craft:
                int c = r.U8();
                if (c < Recipe.All.Length && s.Room != null) s.Room.Craft(p, Recipe.All[c]);
                break;
            case Ask.Discard:
                if (p.Bag.Find(r.U8()) is { } dropped) s.Room?.PutDown(p, dropped);
                break;
        }
    }

    void Join(int peer, PacketReader r)
    {
        if (_sessions.ContainsKey(peer)) return;
        int version = r.U16();
        string name = r.Str();
        if (version != LegacyProtocol.Version || _sessions.Count >= _cfg.MaxPlayers)
        {
            _net.Send(peer, new PacketWriter(Op.Refused).Str(version != LegacyProtocol.Version ? "VERSION MISMATCH" : "SERVER FULL").Done(), true);
            return;
        }
        int id = Enumerable.Range(1, 255).First(i => _sessions.Values.All(o => o.Id != i));
        name = new string(name.Where(ch => ch is >= ' ' and <= '~').Take(12).ToArray()).Trim().ToUpperInvariant();
        var s = new Session { Peer = peer, Id = id, Name = name.Length == 0 ? $"HUNTER {id}" : name, Ent = NewPlayer(id) };
        _sessions[peer] = s;
        _net.Send(peer, new PacketWriter(Op.Welcome).U8(id).Done(), true);
        StartWorld(s);
        ToastAll($"{s.Name} OPENED A WORLD");
    }

    static PlayerEnt NewPlayer(int id)
    {
        var p = new PlayerEnt { Kind = EntKind.Player, Sub = (byte)id, Session = id, Half = PlayerMove.Half, Hp = 100, MaxHp = 100 };
        p.Give(PickupKind.Weapon, (int)WeaponType.Sidearm);
        return p;
    }

    /// Null once the owner has died and moved on to a new world.
    Session? OwnerOf(WorldInstance w) => _sessions.Values.FirstOrDefault(s => s.Id == w.Owner && s.Home == w.Id);

    /// Begins a run from nothing: fresh hunter, fresh world, no map knowledge.
    void StartWorld(Session s)
    {
        s.Ent = NewPlayer(s.Id);
        s.Known.Clear();
        s.Inputs.Clear();
        _net.Send(s.Peer, new PacketWriter(Op.NewRun).Done(), true);
        int id = _nextWorld++;
        var w = new WorldInstance { Id = id, Owner = s.Id, Map = new WorldMap(Rng.Hash(_cfg.Seed, s.Id, _round, id)) };
        _worlds[id] = w;
        s.Home = id;
        s.World = w;
        Place(s, w, w.Map.Start.Id, null);
        s.InvDirty = _rosterDirty = true;
    }

    RoomSim RoomOf(WorldInstance w, int id)
    {
        if (w.Rooms.TryGetValue(id, out RoomSim? r)) return r;
        RoomNode node = w.Map.Rooms[id];
        r = new RoomSim(node, RoomBuilder.Build(w.Map, node), this, Rng.Hash(w.Map.Seed, id, 77));
        w.Rooms[id] = r;
        ShowState(w, id);
        if (node.Kind == RoomKind.Portal) JoinPortals();
        return r;
    }

    public void Place(Session s, WorldInstance w, int roomId, Vector2? at)
    {
        PlayerEnt p = s.Ent;
        RoomSim? old = s.Room;
        old?.Leave(p);
        RoomSim room = RoomOf(w, roomId);
        s.World = w;
        s.Room = room;
        s.Serial++;
        SetPower(s);
        if (at == null)
        {
            p.M = new MoveState { Pos = room.Hub - new Vector2(0, PlayerMove.Half.Y), Face = 1, Prev = p.M.Prev };
            p.Invuln = 2;
        }
        else p.M.Pos = at.Value;
        p.Pos = p.M.Pos;
        room.Enter(p);
        SendRoom(s, room);
        Learn(s, w, room.Node);
        _rosterDirty = true;
    }

    void Learn(Session s, WorldInstance w, RoomNode node)
    {
        if (!s.Known.TryGetValue(w.Id, out var known)) s.Known[w.Id] = known = new HashSet<int>();
        known.Add(node.Id);
        SendMap(s, w, node.Exits.Select(e => e.Neighbor).Where(known.Contains).Append(node.Id).Distinct().Select(id => w.Map.Rooms[id]).ToList(), known);
    }

    void Advance(Session s)
    {
        int budget = s.Inputs.Count > 6 ? 3 : s.Inputs.Count > 3 ? 2 : 1;
        for (int i = 0; i < budget; i++)
        {
            InputFrame f;
            if (s.Inputs.Count > 0)
            {
                f = s.Inputs.First().Value;
                s.Inputs.Remove(f.Seq);
                s.Ack = f.Seq;
                s.Starved = 0;
                for (int k = 0; k < MaxQueued && s.Inputs.Count > MaxQueued; k++) s.Inputs.Remove(s.Inputs.First().Key);
            }
            else
            {
                if (++s.Starved < 12) return;
                f = new InputFrame { Seq = s.Ack };
            }
            Step(s, f);
            if (s.Room == null) return;
        }
    }

    void Step(Session s, InputFrame f)
    {
        PlayerEnt p = s.Ent;
        if (p.Dead) return;
        RoomSim room = s.Room!;
        Btn prev = p.M.Prev;
        if (p.Stun > 0) f.Buttons = Btn.None;
        PlayerMove.Step(ref p.M, f, room.Grid, room.Gates, p.Abilities);
        p.Pos = p.M.Pos;
        p.Vel = p.M.Vel;
        p.Ground = p.M.Ground;
        p.Angle = f.AimAngle;
        p.Left = f.AimDir.X < 0;

        room.UsePlayer(p, f, prev);
        room.AutoPickup(p);
        if ((f.Buttons & ~prev & Btn.Interact) != 0) Interact(s);
        Cross(s);
    }

    void Interact(Session s)
    {
        RoomSim room = s.Room!;
        Ent? e = RoomSim.Usable(room.Ents, s.Ent);
        if (e is PickupEnt k) room.Take(s.Ent, k);
        else if (e?.Kind == EntKind.Portal) UsePortal(s);
        else if (e?.Kind == EntKind.Generator) PowerOn(s.World);
        else if (e?.Kind == EntKind.Terminal) ReadTerminal(s);
    }

    void ReadTerminal(Session s)
    {
        RoomNode n = s.Room!.Node;
        if (s.World.Map.Targets(n.Ring) is not { } t) return;
        var marks = new List<(RoomKind Kind, (int X, int Y) At)> { (RoomKind.Vault, t.Vault) };
        if (n.Kind != RoomKind.Portal) marks.Add((RoomKind.Portal, t.Portal));
        var w = new PacketWriter(Op.Marker).U16(s.World.Id).U8(marks.Count);
        foreach (var (kind, at) in marks) w.U8((int)kind).I16(at.X).I16(at.Y);
        _net.Send(s.Peer, w.Done(), true);
        Toast(s, $"SURVEY: {string.Join(", ", marks.Select(m => m.Kind.ToString().ToUpperInvariant()))} MARKED");
    }

    /// Hands a player to the neighbouring room once their centre passes a doorway.
    void Cross(Session s)
    {
        PlayerEnt p = s.Ent;
        RoomSim room = s.Room!;
        RoomNode n = room.Node;
        Vector2 at = p.M.Pos;
        Side side;
        if (at.X < 0) side = Side.Left;
        else if (at.X >= room.WidthPx) side = Side.Right;
        else if (at.Y < 0) side = Side.Up;
        else if (at.Y >= room.HeightPx) side = Side.Down;
        else return;

        const float cw = RoomBuilder.CellW * TileGrid.Tile, ch = RoomBuilder.CellH * TileGrid.Tile;
        int cx = n.X + Math.Clamp((int)(at.X / cw), 0, n.CW - 1), cy = n.Y + Math.Clamp((int)(at.Y / ch), 0, n.CH - 1);
        Exit? exit = n.Exits.Find(e => e.Side == side && e.CellX == cx && e.CellY == cy);
        if (exit == null)
        {
            p.M.Pos = p.Pos = Vector2.Clamp(at, new Vector2(12, 12), new Vector2(room.WidthPx - 12, room.HeightPx - 12));
            return;
        }
        RoomNode to = s.World.Map.Rooms[exit.Neighbor];
        if (exit.Secret)
            RoomBuilder.SetPlug(RoomOf(s.World, to.Id).Grid, to, to.Exits.Find(e => e.Neighbor == n.Id && e.Side == WorldMap.Opposite(side))!, Mat.Empty);
        Vector2 pos = at + new Vector2((n.X - to.X) * cw, (n.Y - to.Y) * ch);
        if (side == Side.Up) p.M.Vel.Y = MathF.Min(p.M.Vel.Y, -250);
        Place(s, s.World, to.Id, pos);
    }

    void Respawn(Session s)
    {
        StartWorld(s);
        Prune();
    }

    void Drop(int peer)
    {
        if (!_sessions.Remove(peer, out Session? s)) return;
        s.Room?.Leave(s.Ent);
        ToastAll($"{s.Name} LEFT");
        Prune();
        _rosterDirty = true;
    }

    void ResetRound()
    {
        Winner = null;
        _round++;
        _worlds.Clear();
        _joins.Clear();
        foreach (Session s in _sessions.Values)
        {
            s.Room = null;
            StartWorld(s);
        }
        ToastAll("NEW ROUND: FIND YOUR CORE");
    }

    public void PlayerDied(RoomSim room, PlayerEnt victim, Ent? killer) => _after.Add(() =>
    {
        Session? s = _sessions.Values.FirstOrDefault(o => o.Ent == victim);
        if (s == null) return;
        room.Leave(victim);
        s.Room = null;
        s.RespawnIn = _cfg.RespawnSeconds;
        string by = killer switch
        {
            PlayerEnt p when p != victim => _sessions.Values.FirstOrDefault(o => o.Ent == p)?.Name ?? "A HUNTER",
            CreatureEnt c => "A " + c.Info.Name,
            BossEnt => "THE LEDGER",
            _ => "THE PLANET",
        };
        _net.Send(s.Peer, new PacketWriter(Op.Died).Str(by).Done(), true);
        ToastAll($"{s.Name} WAS CLAIMED BY {by}");
    });

    public void BossDied(RoomSim room, BossEnt boss) => _after.Add(() =>
    {
        WorldInstance? w = _worlds.Values.FirstOrDefault(o => o.Rooms.ContainsValue(room));
        Session? s = w == null ? null : OwnerOf(w);
        if (s == null || Winner != null) return;
        Winner = s.Name;
        Log?.Invoke($"{s.Name} WINS THE ROUND");
        _resetIn = _cfg.RoundResetSeconds;
        SendAll(new PacketWriter(Op.Victory).U8(s.Id).Str(s.Name).U8((int)_cfg.RoundResetSeconds).Done());
    });

    public void InventoryChanged(PlayerEnt p)
    {
        if (_sessions.Values.FirstOrDefault(o => o.Ent == p) is { } s) s.InvDirty = true;
    }

    public void Notify(PlayerEnt p, string text)
    {
        if (_sessions.Values.FirstOrDefault(o => o.Ent == p) is { } s) Toast(s, text);
    }

    public bool IsWorldOwner(RoomSim room, PlayerEnt p) =>
        _sessions.Values.Any(s => s.Ent == p && s.Room == room && OwnerOf(s.World) == s);

    void SendAll(byte[] data)
    {
        foreach (int peer in _sessions.Keys) _net.Send(peer, data, true);
    }

    void Toast(Session s, string text) => _net.Send(s.Peer, new PacketWriter(Op.Toast).Str(text).Done(), true);
    void ToastAll(string text)
    {
        Log?.Invoke(text);
        SendAll(new PacketWriter(Op.Toast).Str(text).Done());
    }

    static void WriteCell(PacketWriter w, Cell c) => w.U8((int)c.Mat).U8((int)c.Fluid << 4 | c.Level).Bool(c.Fire > 0);

    void SendRoom(Session s, RoomSim room)
    {
        TileGrid g = room.Grid;
        RoomNode n = room.Node;
        var w = new PacketWriter(Op.Room).U16(s.Serial).U16(s.World.Id).U16(n.Id).U8((int)n.Kind).U8((int)n.Theme).U8(n.Ring)
            .U16(s.Ent.Id).U16(g.W).U16(g.H).U8(room.Gates.Count);
        foreach (Gate gate in room.Gates) w.U8((int)gate.Ability).F32(gate.X0).F32(gate.Y0).F32(gate.X1).F32(gate.Y1);
        for (int i = 0; i < g.Cells.Length;)
        {
            Cell c = g.Cells[i];
            int run = 1;
            while (run < 255 && i + run < g.Cells.Length && Same(g.Cells[i + run], c)) run++;
            w.U8(run);
            WriteCell(w, c);
            i += run;
        }
        _net.Send(s.Peer, w.Done(), true);
    }

    static bool Same(Cell a, Cell b) => a.Mat == b.Mat && a.Fluid == b.Fluid && a.Level == b.Level && a.Fire > 0 == b.Fire > 0;

    /// Only visited rooms are ever sent. Their doors come with them, except secret ones nobody has used yet.
    void SendMap(Session s, WorldInstance world, List<RoomNode> rooms, HashSet<int> known)
    {
        var w = new PacketWriter(Op.Map).U16(world.Id).U8(rooms.Count);
        foreach (RoomNode n in rooms)
        {
            var doors = n.Exits.Where(e => !e.Secret || known.Contains(e.Neighbor)).ToList();
            w.U16(n.Id).I16(n.X).I16(n.Y).U8(n.CW).U8(n.CH).U8(n.Ring).U8((int)n.Kind).U8((int)n.Theme).U8(doors.Count);
            foreach (Exit e in doors) w.U8((int)e.Side).I16(e.CellX).I16(e.CellY).U8((int)e.Gate).Bool(known.Contains(e.Neighbor));
        }
        _net.Send(s.Peer, w.Done(), true);
    }

    void SendInventory(Session s)
    {
        s.InvDirty = false;
        PlayerEnt p = s.Ent;
        var w = new PacketWriter(Op.Inventory).U8(p.Abilities).U8(p.Bag.Items.Count);
        foreach (Item i in p.Bag.Items) w.U8(i.Id).U8((int)i.Kind).U8(i.Sub).U8(i.Count).U8(i.Level).U8((int)MathF.Ceiling(Math.Clamp(i.Weapon?.Condition ?? 1, 0, 1) * 255)).U8((int)i.Zone).U8(i.X).U8(i.Y).U8(i.Rot);
        w.U8(p.Bag.Layout);
        for (int k = 0; k < Inventory.Layouts; k++) w.U8(p.Bag.InLayout(k, 0)?.Id ?? 0).U8(p.Bag.InLayout(k, 1)?.Id ?? 0);
        _net.Send(s.Peer, w.Done(), true);
    }

    void SendRoster()
    {
        _rosterDirty = false;
        var w = new PacketWriter(Op.Roster).U8(_sessions.Count);
        foreach (Session s in _sessions.Values)
            w.U8(s.Id).Str(s.Name).U16(s.World.Id).U16(s.Home).U8(s.Room?.Node.Ring ?? 0).U8(s.Ent.Bounty).U8(s.Ent.Kills);
        SendAll(w.Done());
    }

    static void WriteHand(PacketWriter w, Weapon? k)
    {
        float reload = k is { Reload: > 0 } ? 1 - k.Reload / k.Info.Reload : 0;
        w.U8(k?.Mag ?? 0).U8((int)(Math.Clamp(reload, 0, 1) * 255)).U8((int)(Math.Clamp(k?.Heat ?? 0, 0, 1) * 255)).Bool(k?.Overheated ?? false);
    }

    void Broadcast(RoomSim room)
    {
        var here = _sessions.Values.Where(s => s.Room == room).ToList();
        if (here.Count > 0 && room.Grid.Dirty.Count > 0 && _tick % 3 == 0)
        {
            var body = new List<int>(room.Grid.Dirty);
            foreach (Session s in here)
            {
                var w = new PacketWriter(Op.Tiles).U16(s.Serial).U16(body.Count);
                foreach (int i in body)
                {
                    w.U16(i);
                    WriteCell(w, room.Grid.Cells[i]);
                }
                _net.Send(s.Peer, w.Done(), true);
            }
            room.Grid.ClearDirty();
        }
        if (_tick % SnapEvery != 0) return;
        foreach (Session s in here)
        {
            PlayerEnt p = s.Ent;
            ref MoveState m = ref p.M;
            var w = new PacketWriter(Op.Snap).U16(s.Serial).U32(_tick).U32(s.Ack);
            w.V2(m.Pos).V2(m.Vel).V2(m.DashDir).F32(m.Coyote).F32(m.Buffer).F32(m.DashTime).F32(m.DashCool).F32(m.DropTime)
                .U8(m.Face + 1).U8(m.Wall + 1).U8(m.Kicked + 1).U8(m.AirJumps).Bool(m.Ground).Bool(m.Climb).U16((int)m.Prev);
            w.F32(p.Hp).F32(p.MaxHp).Bool(p.Stun > 0).Bool(p.Scoped).U8((int)MathF.Ceiling(p.Breath * 255));
            WriteHand(w, p.Left_);
            WriteHand(w, p.Right_);
            w.U16(room.Ents.Count);
            foreach (Ent e in room.Ents)
                w.U16(e.Id).U8((int)e.Kind).U8(e.Sub).Fix(e.Pos).U16((int)e.Flags | (e is PlayerEnt { M.Dashing: true } ? (int)EntFlags.Hidden : 0))
                    .U8(e.Anim).U8((int)(Math.Clamp(e.Hp / e.MaxHp, 0, 1) * 255)).U8(InputFrame.PackAngle(e.Angle) >> 8).U8(e.A).U8(e.B);
            w.U8(room.Fx.Count);
            foreach (Fx f in room.Fx) w.U8((int)f.Kind).Fix(f.A).Fix(f.B).U8(f.P);
            _net.Send(s.Peer, w.Done(), false);
        }
        room.Fx.Clear();
    }
}

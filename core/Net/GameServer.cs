using System.Numerics;
using Bounty.Core.Sim;
using Bounty.Core.World;

namespace Bounty.Core.Net;

public sealed record ServerConfig
{
    public ulong Seed { get; init; } = 1;
    public int MaxPlayers { get; init; } = 16;
    public float RespawnSeconds { get; init; } = 3;
    public float RoundResetSeconds { get; init; } = 25;
}

public sealed class WorldInstance
{
    public required int Id;
    public required int Owner;
    public required WorldMap Map;
    public readonly Dictionary<int, RoomSim> Rooms = new();
    public readonly Dictionary<int, int> Tally = new();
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
public sealed class GameServer : IRoomHost
{
    const int SnapEvery = 2, MaxQueued = 12;

    readonly ITransport _net;
    readonly ServerConfig _cfg;
    readonly Dictionary<int, Session> _sessions = new();
    readonly Dictionary<int, WorldInstance> _worlds = new();
    readonly List<Action> _after = new();
    int _nextWorld = 1, _round;
    uint _tick;
    bool _rosterDirty;
    float _resetIn;

    public GameServer(ITransport net, ServerConfig cfg)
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
                for (int i = 0; i < Math.Min(n, Protocol.InputRedundancy); i++)
                {
                    var f = new InputFrame { Seq = r.U32(), Buttons = (Btn)r.U16(), Aim = r.U16() };
                    if (f.Seq > s.Ack && f.Seq < s.Ack + 600) s.Inputs[f.Seq] = f;
                }
                break;
            case Ask.Equip:
                RoomSim.Equip(p, r.U8(), r.Bool());
                s.InvDirty = true;
                break;
            case Ask.Craft:
                int c = r.U8();
                if (c < Recipe.All.Length && s.Room != null) s.Room.Craft(p, Recipe.All[c]);
                break;
            case Ask.Travel:
                Travel(s, r.U16(), r.U16());
                break;
            case Ask.Discard:
                Discard(s, r.U8());
                break;
        }
    }

    void Join(int peer, PacketReader r)
    {
        if (_sessions.ContainsKey(peer)) return;
        int version = r.U16();
        string name = r.Str();
        if (version != Protocol.Version || _sessions.Count >= _cfg.MaxPlayers)
        {
            _net.Send(peer, new PacketWriter(Op.Refused).Str(version != Protocol.Version ? "VERSION MISMATCH" : "SERVER FULL").Done(), true);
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
        p.Weapons.Add(new Weapon(WeaponType.Sidearm));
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
        w.Map.Realize(id);
        RoomNode node = w.Map.Rooms[id];
        r = new RoomSim(node, RoomBuilder.Build(w.Map, node), this, Rng.Hash(w.Map.Seed, id, 77));
        w.Rooms[id] = r;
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
        if (at == null)
        {
            p.M = new MoveState { Pos = room.Hub - new Vector2(0, PlayerMove.Half.Y), Face = 1 };
            p.Invuln = 2;
        }
        else p.M.Pos = at.Value;
        p.Pos = p.M.Pos;
        room.Enter(p);
        if (room.Portal is { } portal) portal.Tally = w.Tally.GetValueOrDefault(roomId);
        SendRoom(s, room);
        Learn(s, w, room.Node);
        _rosterDirty = true;
    }

    void Learn(Session s, WorldInstance w, RoomNode node)
    {
        if (!s.Known.TryGetValue(w.Id, out var known)) s.Known[w.Id] = known = new HashSet<int>();
        known.Add(node.Id);
        SendMap(s, w, new[] { node }.Concat(node.Exits.Select(e => w.Map.Rooms[e.Neighbor])).DistinctBy(n => n.Id), known);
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

        int l = p.L, r = p.R;
        room.UsePlayer(p, f, prev);
        if (l != p.L || r != p.R) s.InvDirty = true;
        room.AutoPickup(p);
        if ((f.Buttons & ~prev & Btn.Interact) != 0) Interact(s);
        Cross(s);
    }

    void Interact(Session s)
    {
        RoomSim room = s.Room!;
        Ent? e = RoomSim.Usable(room.Ents, s.Ent.Pos);
        if (e is PickupEnt k) room.Take(s.Ent, k);
        else if (e?.Kind == EntKind.Portal) SendPortals(s);
        else if (e?.Kind == EntKind.Terminal) ReadTerminal(s);
    }

    void ReadTerminal(Session s)
    {
        RoomNode n = s.Room!.Node;
        if (s.World.Map.Targets(n.Ring) is not { } t) return;
        _net.Send(s.Peer, new PacketWriter(Op.Marker).U16(s.World.Id).I16(t.Vault.X).I16(t.Vault.Y).I16(t.Portal.X).I16(t.Portal.Y).Done(), true);
        Toast(s, $"SURVEY: VAULT AND PORTAL MARKED. CORE {WorldMap.Dist(n.X, n.Y)} SECTORS AWAY");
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
        Vector2 pos = at + new Vector2((n.X - to.X) * cw, (n.Y - to.Y) * ch);
        if (side == Side.Up) p.M.Vel.Y = MathF.Min(p.M.Vel.Y, -250);
        Place(s, s.World, to.Id, pos);
    }

    void Travel(Session s, int worldId, int roomId)
    {
        if (s.Room is not { } room || RoomSim.Usable(room.Ents, s.Ent.Pos)?.Kind != EntKind.Portal) return;
        if (!Destinations(s).Any(d => d.World.Id == worldId && d.Room == roomId)) return;
        WorldInstance from = s.World, to = _worlds[worldId];
        Bump(from, room.Node.Id);
        Bump(to, roomId);
        room.Emit(FxKind.Teleport, s.Ent.Pos);
        Place(s, to, roomId, null);
        s.Room!.Emit(FxKind.Teleport, s.Ent.Pos);
        s.Ent.Invuln = 3;
        if (OwnerOf(to) is { } owner && owner != s)
            Toast(owner, "A PORTAL TALLY IN YOUR WORLD JUST CHANGED");
        Prune();
    }

    static void Bump(WorldInstance w, int room)
    {
        int n = w.Tally[room] = w.Tally.GetValueOrDefault(room) + 1;
        if (w.Rooms.TryGetValue(room, out RoomSim? r) && r.Portal is { } p) p.Tally = n;
    }

    /// Portals the traveller has seen, plus any opened by the owner of each world.
    IEnumerable<(WorldInstance World, int Room)> Destinations(Session s)
    {
        foreach (WorldInstance w in _worlds.Values)
        {
            var seen = new HashSet<int>(s.Known.GetValueOrDefault(w.Id) ?? new());
            if (OwnerOf(w) is { } o)
                seen.UnionWith(o.Known.GetValueOrDefault(w.Id) ?? new());
            foreach (int id in seen.Order())
                if (w.Map.Rooms[id].Kind == RoomKind.Portal && !(w == s.World && id == s.Room?.Node.Id)) yield return (w, id);
        }
    }

    void Discard(Session s, int index)
    {
        PlayerEnt p = s.Ent;
        if (s.Room == null || index >= p.Weapons.Count || p.Weapons[index].Type == WeaponType.Sidearm) return;
        Weapon w = p.Weapons[index];
        int Fix(int i) => i == index ? -1 : i > index ? i - 1 : i;
        p.Weapons.RemoveAt(index);
        p.L = Fix(p.L);
        p.R = Fix(p.R);
        if (p.L < 0 && p.R != 0) p.L = 0;
        s.Room.Drop(PickupKind.Weapon, (int)w.Type, 1, p.Pos, false, w.Level);
        s.InvDirty = true;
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

    void Prune()
    {
        foreach (WorldInstance w in _worlds.Values.ToArray())
            if (_sessions.Values.All(s => s.Home != w.Id && s.World != w)) _worlds.Remove(w.Id);
    }

    void ResetRound()
    {
        Winner = null;
        _round++;
        _worlds.Clear();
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

    void SendMap(Session s, WorldInstance world, IEnumerable<RoomNode> rooms, HashSet<int> known)
    {
        var list = rooms.ToList();
        var w = new PacketWriter(Op.Map).U16(world.Id).U8(list.Count);
        foreach (RoomNode n in list)
        {
            bool seen = known.Contains(n.Id);
            w.U16(n.Id).I16(n.X).I16(n.Y).U8(n.CW).U8(n.CH).Bool(seen).U8(n.Ring).U8(seen ? (int)n.Kind : 0).U8(seen ? (int)n.Theme : 0);
            w.U8(seen ? n.Exits.Count : 0);
            if (seen) foreach (Exit e in n.Exits) w.U8((int)e.Side).I16(e.CellX).I16(e.CellY).U8((int)e.Gate);
        }
        _net.Send(s.Peer, w.Done(), true);
    }

    void SendInventory(Session s)
    {
        s.InvDirty = false;
        PlayerEnt p = s.Ent;
        var w = new PacketWriter(Op.Inventory).U8(p.Abilities).U8(p.L).U8(p.R).U8(p.Weapons.Count);
        foreach (Weapon k in p.Weapons) w.U8((int)k.Type).U8(k.Level);
        foreach (int i in p.Ingredients) w.U16(i);
        foreach (int i in p.Modules) w.U8(i);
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

    void SendPortals(Session s)
    {
        var list = Destinations(s).ToList();
        var w = new PacketWriter(Op.Portals).U8(list.Count);
        foreach (var (world, room) in list)
        {
            string owner = OwnerOf(world)?.Name ?? "ABANDONED";
            w.U16(world.Id).U16(room).U8(world.Map.Rooms[room].Ring).U16(world.Tally.GetValueOrDefault(room)).Bool(world.Id == s.Home).Str(owner);
        }
        _net.Send(s.Peer, w.Done(), true);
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
                .U8(m.Face + 1).U8(m.Wall + 1).U8(m.AirJumps).Bool(m.Ground).U16((int)m.Prev);
            w.F32(p.Hp).F32(p.MaxHp).Bool(p.Stun > 0).Bool(p.Scoped);
            WriteHand(w, p.Left_);
            WriteHand(w, p.Right_);
            w.U16(room.Ents.Count);
            foreach (Ent e in room.Ents)
                w.U16(e.Id).U8((int)e.Kind).U8(e.Sub).Fix(e.Pos).U8((int)e.Flags | (e is PlayerEnt { M.Dashing: true } ? (int)EntFlags.Hidden : 0))
                    .U8(e.Anim).U8((int)(Math.Clamp(e.Hp / e.MaxHp, 0, 1) * 255)).U8(InputFrame.PackAngle(e.Angle) >> 8).U8(e.A).U8(e.B);
            w.U8(room.Fx.Count);
            foreach (Fx f in room.Fx) w.U8((int)f.Kind).Fix(f.A).Fix(f.B).U8(f.P);
            _net.Send(s.Peer, w.Done(), false);
        }
        room.Fx.Clear();
    }
}

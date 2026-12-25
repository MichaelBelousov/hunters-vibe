using System.Numerics;
using System.Runtime.InteropServices;
using Bounty.Core.Sim;
using Bounty.Core.World;

namespace Bounty.Core.Native;

/// A whole room simulated by sim/. Players are named by the id they enter with.
sealed unsafe class ZigRoom : IDisposable
{
    readonly struct SpawnRow
    {
        readonly SpawnKind _kind;
        readonly byte _sub;
        readonly bool _elite;
        readonly Vector2 _pos;

        public SpawnRow(Spawn s) => (_kind, _sub, _elite, _pos) = (s.Kind, s.Sub, s.Elite, s.Pos);
    }

    public enum Ask : byte { Move, Use, SelectLayout, ScrollLayout, Craft, Discard }

    [DllImport(SimLib.Lib)] static extern nint bh_room_create(SimLib.GridView g, Gate* gates, uint gateCount, SpawnRow* spawns, uint spawnCount, uint ring, ulong seed);
    [DllImport(SimLib.Lib)] static extern void bh_room_destroy(nint room);
    [DllImport(SimLib.Lib)] static extern bool bh_room_enter(nint room, uint id, byte sub, Vector2* at, bool atHome, bool corePower);
    [DllImport(SimLib.Lib)] static extern bool bh_room_transfer(nint from, nint to, uint id, Vector2* at);
    [DllImport(SimLib.Lib)] static extern int bh_room_step(nint room, uint id, InputFrame* input);
    [DllImport(SimLib.Lib)] static extern void bh_room_command(nint room, uint id, byte* command);
    [DllImport(SimLib.Lib)] static extern void bh_room_conjure(nint room, uint id, byte kind, byte sub);
    [DllImport(SimLib.Lib)] static extern void bh_room_tick(nint room);
    [DllImport(SimLib.Lib)] static extern void bh_room_clear(nint room);
    [DllImport(SimLib.Lib)] static extern Cell* bh_room_cells(nint room);
    [DllImport(SimLib.Lib)] static extern uint bh_room_dump(nint room, uint* words, uint capacity);

    nint _room;
    readonly int _cells;

    public ZigRoom(TileGrid g, IReadOnlyList<Gate> gates, IReadOnlyList<Spawn> spawns, int ring, ulong seed)
    {
        SimLib.Load();
        _cells = g.Cells.Length;
        fixed (Cell* cells = g.Cells)
        fixed (Gate* gate = gates.ToArray())
        fixed (SpawnRow* spawn = spawns.Select(s => new SpawnRow(s)).ToArray())
            _room = bh_room_create(new SimLib.GridView(cells, g), gate, (uint)gates.Count, spawn, (uint)spawns.Count, (uint)ring, seed);
        if (_room == 0) throw new OutOfMemoryException();
    }

    public void Dispose()
    {
        if (_room != 0) bh_room_destroy(_room);
        _room = 0;
    }

    public ReadOnlySpan<Cell> Cells => new(bh_room_cells(_room), _cells);

    /// `id` is unique to this life, `sub` is what others see.
    public bool Enter(int id, int sub, Vector2 at, bool atHome, bool corePower) => bh_room_enter(_room, (uint)id, (byte)sub, &at, atHome, corePower);
    public bool Transfer(ZigRoom to, int id, Vector2 at) => bh_room_transfer(_room, to._room, (uint)id, &at);

    /// Returns the kind of fixture the player used, if any. What it does is up to the owner of the room.
    public EntKind? Step(int id, InputFrame input)
    {
        int used = bh_room_step(_room, (uint)id, &input);
        return used < 0 ? null : (EntKind)used;
    }

    public void Command(int id, Ask ask, byte a, byte b = 0, byte c = 0, byte d = 0, byte e = 0)
    {
        byte* bytes = stackalloc byte[] { (byte)ask, a, b, c, d, e };
        bh_room_command(_room, (uint)id, bytes);
    }

    public void Conjure(int id, PickupKind kind, int sub) => bh_room_conjure(_room, (uint)id, (byte)kind, (byte)sub);
    public void Tick() => bh_room_tick(_room);

    /// Forgets effects, notices and events.
    public void Clear() => bh_room_clear(_room);

    /// The whole state, in the order written by sim/src/dump.zig. Returns how many words there are.
    public int Dump(Span<uint> words)
    {
        fixed (uint* w = words) return (int)bh_room_dump(_room, w, (uint)words.Length);
    }
}

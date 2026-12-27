using System.Numerics;
using System.Runtime.InteropServices;
using Bounty.Core.Native;
using Bounty.Core.Sim;
using Bounty.Core.World;

namespace Bounty.Core.Net;

/// Looking at and meddling with players, for tests and staged screenshots.
public sealed unsafe partial class LocalServer
{
    [StructLayout(LayoutKind.Sequential)]
    public struct PlayerInfo
    {
        public Vector2 Pos;
        public float Hp, Invuln;
        /// -1 while dead.
        public int Room;
        public uint Life;
        public int Kills;
        public ushort Serial, World, Home, Rooms, Worlds;
        public bool Powered, Ground;
        public readonly bool Alive => Room >= 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RoomInfo
    {
        public RoomKind Kind;
        public Theme Theme;
        public byte Ring, Exits;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ExitInfo
    {
        public Side Side;
        public Ability Gate;
        public bool Secret;
        public ushort Neighbor;
        /// The tile where a body stands when using the exit.
        public int X, Y;
    }

    [DllImport(SimLib.Lib)] static extern bool bh_debug_player(nint server, uint slot, PlayerInfo* info);
    [DllImport(SimLib.Lib)] static extern bool bh_debug_room(nint server, uint slot, uint room, RoomInfo* info);
    [DllImport(SimLib.Lib)] static extern bool bh_debug_exit(nint server, uint slot, uint room, uint exit, ExitInfo* info);
    [DllImport(SimLib.Lib)] static extern bool bh_debug_place(nint server, uint slot, uint room);
    [DllImport(SimLib.Lib)] static extern void bh_debug_warp(nint server, uint slot, Vector2* to);
    [DllImport(SimLib.Lib)] static extern void bh_debug_body(nint server, uint slot, float hp, float invuln);
    [DllImport(SimLib.Lib)] static extern void bh_debug_give(nint server, uint slot, byte kind, byte sub, int count, int level, float condition);
    [DllImport(SimLib.Lib)] static extern void bh_debug_empty_bag(nint server, uint slot);
    [DllImport(SimLib.Lib)] static extern void bh_debug_hurt(nint server, uint slot, float amount, uint by);
    [DllImport(SimLib.Lib)] static extern void bh_debug_power(nint server, uint slot);
    [DllImport(SimLib.Lib)] static extern int bh_debug_portal(nint server, uint slot);
    [DllImport(SimLib.Lib)] static extern void bh_debug_win(nint server, uint slot);
    [DllImport(SimLib.Lib)] static extern byte bh_debug_summon(nint server, uint slot, Vector2* at);
    [DllImport(SimLib.Lib)] static extern void bh_debug_clear(nint server, uint slot);
    [DllImport(SimLib.Lib)] static extern int bh_debug_find(nint server, uint slot, byte kind, int sub, Vector2* pos);
    [DllImport(SimLib.Lib)] static extern void bh_debug_set_tile(nint server, uint slot, int x, int y, byte mat, byte fluid, byte level);
    [DllImport(SimLib.Lib)] static extern uint bh_debug_tiles(nint server, uint slot, Cell* cells, uint capacity);
    [DllImport(SimLib.Lib)] static extern bool bh_debug_dummy(nint server, uint slot, uint life, byte color, byte weapon, Vector2* at);
    [DllImport(SimLib.Lib)] static extern void bh_debug_remove(nint server, uint slot, uint life);

    /// Throws if nobody has this slot.
    public PlayerInfo Player(uint slot)
    {
        PlayerInfo p;
        return bh_debug_player(Server, slot, &p) ? p : throw new ArgumentException($"no player in slot {slot}");
    }

    /// Rooms of the world the player is in, numbered from the start.
    public IEnumerable<RoomInfo> Rooms(uint slot) => Enumerable.Range(0, Player(slot).Rooms).Select(i => Room(slot, i));

    RoomInfo Room(uint slot, int room)
    {
        RoomInfo r;
        return bh_debug_room(Server, slot, (uint)room, &r) ? r : throw new ArgumentException($"no room {room}");
    }

    public ExitInfo[] Exits(uint slot, int room)
    {
        var exits = new ExitInfo[Room(slot, room).Exits];
        fixed (ExitInfo* e = exits)
            for (int i = 0; i < exits.Length; i++) bh_debug_exit(Server, slot, (uint)room, (uint)i, e + i);
        return exits;
    }

    public bool Place(uint slot, int room) => bh_debug_place(Server, slot, (uint)room);
    public void Warp(uint slot, Vector2 to) => bh_debug_warp(Server, slot, &to);
    public void SetBody(uint slot, float hp, float invuln) => bh_debug_body(Server, slot, hp, invuln);
    public void Give(uint slot, PickupKind kind, int sub, int count = 1, int level = 1, float condition = 1) => bh_debug_give(Server, slot, (byte)kind, (byte)sub, count, level, condition);
    public void EmptyBag(uint slot) => bh_debug_empty_bag(Server, slot);
    public void Hurt(uint slot, float amount, uint by = uint.MaxValue) => bh_debug_hurt(Server, slot, amount, by);
    public void PowerOn(uint slot) => bh_debug_power(Server, slot);
    /// Opens the portal in the player's room. 1 if it is open now, 0 if there is none, -1 if it failed.
    public int OpenPortal(uint slot) => bh_debug_portal(Server, slot);
    public void Win(uint slot) => bh_debug_win(Server, slot);
    /// Brings the unoxcyte of the player's world to a point in their room.
    public bool Summon(uint slot, Vector2 at) => bh_debug_summon(Server, slot, &at) != 0;
    public void ClearCreatures(uint slot) => bh_debug_clear(Server, slot);

    /// The first entity of a kind in the player's room, if any.
    public (Vector2 Pos, int Sub)? Find(uint slot, EntKind kind)
    {
        Vector2 pos;
        int sub = bh_debug_find(Server, slot, (byte)kind, -1, &pos);
        return sub < 0 ? null : (pos, sub);
    }

    public void SetSub(uint slot, EntKind kind, int sub)
    {
        Vector2 pos;
        bh_debug_find(Server, slot, (byte)kind, sub, &pos);
    }

    public void SetTile(uint slot, int x, int y, Mat mat, Fluid fluid = Fluid.None, int level = 0) => bh_debug_set_tile(Server, slot, x, y, (byte)mat, (byte)fluid, (byte)level);

    public Cell[] Tiles(uint slot)
    {
        var cells = new Cell[bh_debug_tiles(Server, slot, null, 0)];
        fixed (Cell* c = cells) bh_debug_tiles(Server, slot, c, (uint)cells.Length);
        return cells;
    }

    /// Adds a body nobody controls, named by `life`, holding a weapon.
    public bool AddDummy(uint slot, uint life, int color, WeaponType weapon, Vector2 at) => bh_debug_dummy(Server, slot, life, (byte)color, (byte)weapon, &at);
    public void RemoveDummy(uint slot, uint life) => bh_debug_remove(Server, slot, life);
}

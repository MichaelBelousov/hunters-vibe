//! C ABI for a server inside another process, which owns the socket and the clock.
const std = @import("std");
const sim = @import("sim");
const Server = @import("Server.zig");
const protocol = @import("protocol.zig");
const Records = @import("Records.zig");
const Match = Server.Match;
const Address = std.Io.net.IpAddress;
const Vec2 = sim.Vec2;

const gpa = std.heap.smp_allocator;

const Peer = extern struct { ip: [16]u8, port: u16 };

const Host = struct {
    keys: std.Random.DefaultCsprng,
    server: Server,
    /// Packets on their way out, each behind its `Head`.
    outgoing: std.ArrayList(u8) = .empty,
    taken: usize = 0,

    const Head = extern struct { to: Peer, len: u16 };

    /// Without memory the packet is lost, like any other datagram may be.
    pub fn send(h: *Host, to: Address, data: []const u8) void {
        const head: Head = .{ .to = .{ .ip = to.ip6.bytes, .port = to.ip6.port }, .len = @intCast(data.len) };
        h.outgoing.ensureUnusedCapacity(gpa, @sizeOf(Head) + data.len) catch return;
        h.outgoing.appendSliceAssumeCapacity(std.mem.asBytes(&head));
        h.outgoing.appendSliceAssumeCapacity(data);
    }

    fn seat(h: *Host, slot: u32) ?*Match.Seat {
        if (slot >= h.server.players.len or !h.server.players[slot].live) return null;
        return h.server.seatOf(slot);
    }

    /// The player's body, if alive.
    fn ent(h: *Host, slot: u32) ?struct { *Match, *Match.Seat, *sim.Room, *sim.entity.Ent } {
        const s = h.seat(slot) orelse return null;
        const m = h.server.matchOf(slot);
        const e = m.entOf(s) orelse return null;
        return .{ m, s, m.roomOf(s).?, e };
    }
};

const Config = extern struct { seed: u64, capacity: u32, respawn_ticks: u32, reset_ticks: u32, grace_ticks: u32, cheats: bool };

/// Returns null without memory. `entropy` keeps keys from being guessed. `scores` is where to keep lifetime scores, if at all.
export fn bh_server_create(cfg: *const Config, entropy: *const [std.Random.DefaultCsprng.secret_seed_length]u8, scores: ?[*:0]const u8) ?*Host {
    const h = gpa.create(Host) catch return null;
    h.* = .{ .keys = .init(entropy.*), .server = undefined };
    h.server = Server.init(gpa, .{ .capacity = cfg.capacity, .match = .{
        .seed = cfg.seed,
        .respawn_ticks = cfg.respawn_ticks,
        .reset_ticks = cfg.reset_ticks,
        .grace_ticks = cfg.grace_ticks,
        .cheats = cfg.cheats,
    } }, h.keys.random()) catch {
        gpa.destroy(h);
        return null;
    };
    var why: [256]u8 = undefined;
    if (scores) |path| h.server.tools.records = Records.open(path, h.keys.random(), &why) catch blk: {
        h.server.tools.log.add("CANNOT KEEP SCORES: {s}", .{std.mem.sliceTo(&why, 0)});
        break :blk null;
    };
    return h;
}

export fn bh_server_destroy(h: *Host) void {
    h.server.deinit();
    h.outgoing.deinit(gpa);
    gpa.destroy(h);
}

export fn bh_server_receive(h: *Host, from: *const Peer, data: [*]const u8, len: u32) void {
    h.server.receive(.{ .ip6 = .{ .bytes = from.ip, .port = from.port } }, data[0..len], h);
}

export fn bh_server_tick(h: *Host) void {
    h.server.tick(h);
}

/// Copies the next packet to send into `out`, which holds `protocol.max_packet` bytes, and returns its length, or 0.
export fn bh_server_next(h: *Host, to: *Peer, out: *[protocol.max_packet]u8) u32 {
    const left = h.outgoing.items[h.taken..];
    if (left.len == 0) {
        h.outgoing.clearRetainingCapacity();
        h.taken = 0;
        return 0;
    }
    const head = std.mem.bytesToValue(Host.Head, left[0..@sizeOf(Host.Head)]);
    @memcpy(out[0..head.len], left[@sizeOf(Host.Head)..][0..head.len]);
    h.taken += @sizeOf(Host.Head) + head.len;
    to.* = head.to;
    return head.len;
}

export fn bh_server_online(h: *const Host) u32 {
    return @intCast(h.server.online());
}

/// Copies what was logged since the last time, as lines, and returns its length.
export fn bh_server_log(h: *Host, out: [*]u8, capacity: u32) u32 {
    const text = h.server.tools.log.take();
    const n = @min(text.len, capacity);
    @memcpy(out[0..n], text[0..n]);
    return @intCast(n);
}

// For tests and staged screenshots only: looking at and meddling with a player by slot.

const PlayerInfo = extern struct {
    pos: Vec2,
    hp: f32,
    invuln: f32,
    /// -1 while dead.
    room: i32,
    life: u32,
    kills: i32,
    serial: u16,
    world: u16,
    home: u16,
    rooms: u16,
    worlds: u16,
    powered: bool,
    ground: bool,
};

export fn bh_debug_player(h: *Host, slot: u32, out: *PlayerInfo) bool {
    const s = h.seat(slot) orelse return false;
    out.* = std.mem.zeroes(PlayerInfo);
    out.room = -1;
    out.life = s.life;
    out.home = s.home;
    out.serial = s.serial;
    out.worlds = @intCast(h.server.matchOf(slot).lands.items.len);
    _, _, const r, const e = h.ent(slot) orelse return true;
    const p = r.playerOf(e).?;
    out.pos = e.pos;
    out.hp = e.hp;
    out.invuln = e.invuln;
    out.room = s.room.?;
    out.kills = @intCast(p.kills);
    out.world = s.land.id;
    out.rooms = @intCast(s.land.rooms.len);
    out.powered = s.land.powered;
    out.ground = p.move.ground;
    return true;
}

const RoomInfo = extern struct { kind: sim.World.Kind, theme: sim.World.Theme, ring: u8, exits: u8 };

/// A room of the world the player is in.
export fn bh_debug_room(h: *Host, slot: u32, room: u32, out: *RoomInfo) bool {
    _, const s, _, _ = h.ent(slot) orelse return false;
    if (room >= s.land.world.rooms.len) return false;
    const n = &s.land.world.rooms[room];
    out.* = .{ .kind = n.kind, .theme = n.theme, .ring = n.ring, .exits = n.exit_len };
    return true;
}

/// The tile is where a body stands when using the exit.
const ExitInfo = extern struct { side: sim.World.Side, gate: sim.Ability, secret: bool, neighbor: u16, x: i32, y: i32 };

export fn bh_debug_exit(h: *Host, slot: u32, room: u32, exit: u32, out: *ExitInfo) bool {
    _, const s, _, _ = h.ent(slot) orelse return false;
    if (room >= s.land.world.rooms.len) return false;
    const n = &s.land.world.rooms[room];
    if (exit >= n.exit_len) return false;
    const e = n.exits()[exit];
    const t = sim.RoomBuilder.doorTile(n, e);
    out.* = .{ .side = e.side, .gate = e.gate, .secret = e.secret, .neighbor = e.neighbor, .x = t.x, .y = t.y };
    return true;
}

export fn bh_debug_place(h: *Host, slot: u32, room: u32) bool {
    const m, const s, _, _ = h.ent(slot) orelse return false;
    if (room >= s.land.world.rooms.len) return false;
    return m.place(s, s.land, @intCast(room), null);
}

export fn bh_debug_warp(h: *Host, slot: u32, to: *const Vec2) void {
    _, _, const r, const e = h.ent(slot) orelse return;
    const p = r.playerOf(e).?;
    e.pos = to.*;
    p.move.pos = to.*;
    p.move.vel = .zero;
}

export fn bh_debug_body(h: *Host, slot: u32, hp: f32, invuln: f32) void {
    _, _, _, const e = h.ent(slot) orelse return;
    e.hp = hp;
    e.invuln = invuln;
}

export fn bh_debug_give(h: *Host, slot: u32, kind: u8, sub: u8, count: i32, level: i32, condition: f32) void {
    _, _, const r, const e = h.ent(slot) orelse return;
    if (!sim.command.isItem(kind, sub)) return;
    const p = r.playerOf(e).?;
    _ = sim.Room.give(e, p, @fromBackingInt(@intCast(kind)), sub, .{ .count = count, .level = level, .condition = condition });
    p.bag_changed = true;
}

export fn bh_debug_empty_bag(h: *Host, slot: u32) void {
    _, _, const r, const e = h.ent(slot) orelse return;
    const p = r.playerOf(e).?;
    p.bag.len = 0;
    sim.Room.refresh(e, p);
    p.bag_changed = true;
}

/// By another player's hand if `by` is one in the same room.
export fn bh_debug_hurt(h: *Host, slot: u32, amount: f32, by: u32) void {
    _, _, const r, const e = h.ent(slot) orelse return;
    const source: sim.entity.Ref = if (h.ent(by)) |other| (if (other[2] == r) other[3].ref() else .none) else .none;
    e.invuln = 0;
    _ = r.hurt(e, amount, .kinetic, source, .zero);
}

export fn bh_debug_power(h: *Host, slot: u32) void {
    const m, const s, _, _ = h.ent(slot) orelse return;
    m.powerOn(s.land);
}

/// Returns 1 if the portal in the player's room is open now, 0 if there is none, and -1 if it could not be opened.
export fn bh_debug_portal(h: *Host, slot: u32) i32 {
    const m, const s, _, _ = h.ent(slot) orelse return -1;
    return @intFromBool(m.forcePortal(s) catch return -1);
}

export fn bh_debug_win(h: *Host, slot: u32) void {
    const m, const s, _, _ = h.ent(slot) orelse return;
    m.bossDied(s.land);
}

/// Brings the unoxcyte of the player's world to a point in their room.
export fn bh_debug_summon(h: *Host, slot: u32, at: *const Vec2) bool {
    _, const s, const r, _ = h.ent(slot) orelse return false;
    const p = &s.land.prowler;
    return p.summon(s.land.rooms[p.room], r, s.room.?, at.*);
}

/// Removes every creature from the player's room.
export fn bh_debug_clear(h: *Host, slot: u32) void {
    _, _, const r, _ = h.ent(slot) orelse return;
    for (r.ents()) |*e| {
        if (e.kind == .creature) e.dead = true;
    }
    r.flush();
}

/// The first entity of a kind in the player's room. With a `sub` of 0 or more, changes it to that.
export fn bh_debug_find(h: *Host, slot: u32, kind: u8, sub: i32, pos: *Vec2) i32 {
    _, _, const r, _ = h.ent(slot) orelse return -1;
    for (r.ents()) |*e| {
        if (@backingInt(e.kind) != kind) continue;
        if (sub >= 0) e.sub = @intCast(sub);
        pos.* = e.pos;
        return e.sub;
    }
    return -1;
}

export fn bh_debug_set_tile(h: *Host, slot: u32, x: i32, y: i32, mat: u8, fluid: u8, level: u8) void {
    _, _, const r, _ = h.ent(slot) orelse return;
    r.field.setMat(x, y, @fromBackingInt(@intCast(mat)));
    r.field.setFluid(x, y, @fromBackingInt(@intCast(fluid)), level);
}

/// Copies the tiles of the player's room and returns how many there are.
export fn bh_debug_tiles(h: *Host, slot: u32, out: ?[*]sim.Cell, capacity: u32) u32 {
    _, _, const r, _ = h.ent(slot) orelse return 0;
    const n = @min(capacity, r.field.cells.len);
    if (out) |o| @memcpy(o[0..n], r.field.cells[0..n]);
    return @intCast(r.field.cells.len);
}

/// Adds a body nobody controls, named by `life`, holding a weapon.
export fn bh_debug_dummy(h: *Host, slot: u32, life: u32, color: u8, weapon: u8, at: *const Vec2) bool {
    _, _, const r, _ = h.ent(slot) orelse return false;
    var t: sim.Room.Traveler = .init(life, color);
    t.player.bag.len = 0;
    _ = sim.Room.give(&t.ent, &t.player, .weapon, weapon, .{});
    return r.enter(t, at.*) != null;
}

export fn bh_debug_remove(h: *Host, slot: u32, life: u32) void {
    _, _, const r, _ = h.ent(slot) orelse return;
    _ = r.leave(r.playerById(life) orelse return);
}

/// Sizes of what crosses the border, so a caller built against another layout can refuse to start.
export fn bh_server_layout() u64 {
    return @as(u64, protocol.version) | @as(u64, @sizeOf(PlayerInfo)) << 16 | @as(u64, @sizeOf(ExitInfo)) << 32 | @as(u64, @sizeOf(Config)) << 48;
}

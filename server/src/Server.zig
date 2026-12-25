//! Authoritative state for every connected player, in tables allocated once at startup. Knows nothing about sockets:
//! packets go in through `receive` and come out through any `out` with `send(address, bytes)`.
const std = @import("std");
const sim = @import("sim");
const protocol = @import("protocol.zig");
const arena = @import("arena.zig");
const Room = sim.Room;
const Address = std.Io.net.IpAddress;

const Server = @This();

/// Until worlds are ported, neighbouring slots share a room and every room starts as the same arena.
pub const room_seats = 8;
const rate = sim.player.ticks_per_second;
/// How often players get updates, and how often when nothing but themselves can move.
const lively_hz = 24;
const quiet_hz = 1;
/// How often bags are repeated, and one more stretch of tiles.
const bag_hz = 1;
const tiles_hz = 8;
/// Tiles sent per packet to those who have yet to see the whole room, and to everyone else in case some were lost.
const catch_up_tiles: usize = 480;
const refresh_tiles: usize = 64;
const max_tile_changes = 48;
const max_notices = 8;
/// Bytes of a state packet that entities may not use, so effects always get a share.
const fx_reserve = 20 * protocol.fx_size;
pub const respawn_ticks = 3 * rate;
const timeout_ticks = 10 * rate;
/// Ticks without input before a player is simulated as standing still.
const starve_ticks = 12;
/// Steps a player may run in one tick to catch up after a gap.
const max_burst = 3;
const max_credit = 12;
/// How far ahead of the last simulated input a client may be.
const max_lead = 10 * rate;

const Player = struct {
    live: bool = false,
    address: Address,
    key: u64,
    heard: u64,
    /// Set by the first packet carrying the right key. Until then the address may be forged, and gets nothing.
    proven: bool = false,
    ack: u32 = 0,
    starved: u8 = 0,
    /// Earned one per tick and spent one per step, so sending input faster does not move anyone faster.
    credit: u8 = 0,
    /// Names this player within their room. New with every life, 0 while dead.
    life: u32 = 0,
    respawn_in: u16 = 0,
    killer: sim.entity.Ref = .none,
    /// The last command carried out.
    command: u16 = 0,
    next_tile: u16 = 0,
    tiles_owed: u16 = 0,
    /// Indexed by sequence number. Entries at or below `ack` are spent.
    inputs: [protocol.max_inputs]sim.Input = @splat(.{}),

    fn nextInput(p: *const Player) ?sim.Input {
        var best: ?sim.Input = null;
        for (p.inputs) |i| {
            if (i.seq > p.ack and (best == null or i.seq < best.?.seq)) best = i;
        }
        return best;
    }

    fn advance(p: *Player, r: *Room) void {
        p.credit = @min(max_credit, p.credit + 1);
        for (0..@min(max_burst, p.credit)) |_| {
            const input = p.nextInput() orelse {
                p.starved +|= 1;
                if (p.starved >= starve_ticks) p.step(.{ .seq = p.ack }, r);
                return;
            };
            p.starved = 0;
            p.ack = input.seq;
            p.step(input, r);
        }
    }

    fn step(p: *Player, input: sim.Input, r: *Room) void {
        p.credit -= 1;
        // Portals, terminals and generators do nothing until worlds are ported.
        if (r.playerById(p.life)) |e| _ = r.stepPlayer(e, input);
    }
};

gpa: std.mem.Allocator,
players: []Player,
/// Slots not in use, as a stack.
free: []u32,
free_len: usize,
now: u64 = 0,
keys: std.Random,
/// One for every `room_seats` slots, there only while someone is in it.
rooms: []?Room,
lives: u32 = 0,

pub fn init(gpa: std.mem.Allocator, capacity: u32, keys: std.Random) !Server {
    const players = try gpa.alloc(Player, capacity);
    errdefer gpa.free(players);
    for (players) |*p| p.live = false;
    const free = try gpa.alloc(u32, capacity);
    errdefer gpa.free(free);
    for (free, 0..) |*f, i| f.* = @intCast(capacity - 1 - i);
    const rooms = try gpa.alloc(?Room, try std.math.divCeil(u32, capacity, room_seats));
    for (rooms) |*r| r.* = null;
    return .{ .gpa = gpa, .players = players, .free = free, .free_len = capacity, .keys = keys, .rooms = rooms };
}

pub fn deinit(s: *Server) void {
    for (s.rooms) |*r| {
        if (r.*) |*room| room.deinit(s.gpa);
    }
    s.gpa.free(s.rooms);
    s.gpa.free(s.players);
    s.gpa.free(s.free);
}

pub fn online(s: *const Server) usize {
    return s.players.len - s.free_len;
}

/// Malformed or unauthenticated packets are dropped.
pub fn receive(s: *Server, from: Address, data: []const u8, out: anytype) void {
    s.dispatch(from, data, out) catch |err| switch (err) {
        error.Truncated, error.BadKey => {},
    };
}

fn dispatch(s: *Server, from: Address, data: []const u8, out: anytype) error{ Truncated, BadKey }!void {
    var r: protocol.Reader = .{ .data = data };
    switch (@as(protocol.Ask, @fromBackingInt(@intCast(try r.int(u8))))) {
        .hello => {
            if (data.len < protocol.hello_size or try r.int(u16) != protocol.version) return;
            s.join(from, out);
        },
        .input => {
            const p = try s.authenticate(from, &r);
            for (0..@min(try r.int(u8), protocol.max_inputs)) |_| {
                const input: sim.Input = .{ .seq = try r.int(u32), .buttons = @bitCast(try r.int(u16)), .aim = try r.int(u16) };
                if (input.seq <= p.ack or input.seq - p.ack > max_lead) continue;
                const slot = &p.inputs[input.seq % protocol.max_inputs];
                if (input.seq > slot.seq) slot.* = input;
            }
        },
        .leave => s.drop(try s.authenticate(from, &r)),
        .command => {
            const p = try s.authenticate(from, &r);
            // Repeated by the client until acknowledged.
            if (try r.int(u16) != p.command +% 1) return;
            var bytes: [sim.Command.size]u8 = undefined;
            for (&bytes) |*b| b.* = try r.int(u8);
            const room = s.roomOf(p);
            const e = room.playerById(p.life) orelse return;
            p.command +%= 1;
            if (sim.Command.decode(bytes)) |c| room.run(e, c);
        },
        _ => {},
    }
}

fn authenticate(s: *Server, from: Address, r: *protocol.Reader) error{ Truncated, BadKey }!*Player {
    const slot = try r.int(u32);
    const key = try r.int(u64);
    if (slot >= s.players.len or !s.players[slot].live or s.players[slot].key != key) return error.BadKey;
    const p = &s.players[slot];
    p.address = from;
    p.heard = s.now;
    p.proven = true;
    return p;
}

fn slotOf(s: *const Server, p: *const Player) u32 {
    return @intCast(p - s.players.ptr);
}

/// Every player has a room, even while waiting to respawn.
fn roomOf(s: *Server, p: *const Player) *Room {
    return &s.rooms[s.slotOf(p) / room_seats].?;
}

fn join(s: *Server, from: Address, out: anytype) void {
    var w: protocol.Writer = .{};
    const slot = s.open() orelse {
        w.int(u8, @backingInt(protocol.Tell.full));
        return out.send(from, w.written());
    };
    s.players[slot] = .{ .live = true, .address = from, .key = s.keys.int(u64), .heard = s.now };
    s.enter(&s.players[slot]);
    w.int(u8, @backingInt(protocol.Tell.welcome));
    w.int(u32, slot);
    w.int(u64, s.players[slot].key);
    out.send(from, w.written());
}

/// Takes a slot whose room exists, or null if there are none or there is no memory for the room.
fn open(s: *Server) ?u32 {
    if (s.free_len == 0) return null;
    const slot = s.free[s.free_len - 1];
    const room = &s.rooms[slot / room_seats];
    if (room.* == null) room.* = arena.build(s.gpa, s.keys.int(u64)) catch return null;
    s.free_len -= 1;
    return slot;
}

/// Starts a new life. Tries again next tick if the room has no space.
fn enter(s: *Server, p: *Player) void {
    const seat = s.slotOf(p) % room_seats;
    s.lives = s.lives % std.math.maxInt(u31) + 1;
    var t: Room.Traveler = .init(s.lives, @intCast(seat));
    t.ent.invuln = 2;
    const at: sim.Vec2 = .init(arena.entrance.x + 14 * (@as(f32, @floatFromInt(seat)) - room_seats / 2), arena.entrance.y - sim.player.half.y);
    if (s.roomOf(p).enter(t, at) == null) return;
    p.life = s.lives;
    p.tiles_owed = @intCast(s.roomOf(p).field.cells.len);
}

fn drop(s: *Server, p: *Player) void {
    const slot = s.slotOf(p);
    const room = s.roomOf(p);
    if (room.playerById(p.life)) |e| _ = room.leave(e);
    p.live = false;
    s.free[s.free_len] = slot;
    s.free_len += 1;
    const first = slot - slot % room_seats;
    for (s.players[first..@min(first + room_seats, s.players.len)]) |*o| {
        if (o.live) return;
    }
    room.deinit(s.gpa);
    s.rooms[slot / room_seats] = null;
}

pub fn tick(s: *Server, out: anytype) void {
    s.now += 1;
    for (s.rooms, 0..) |*slot, i| {
        const here = s.players[i * room_seats ..][0..@min(room_seats, s.players.len - i * room_seats)];
        for (here) |*p| {
            if (p.live and s.now - p.heard > timeout_ticks) s.drop(p);
        }
        if (slot.*) |*room| {
            s.tickRoom(room, here);
            s.broadcast(room, here, out);
        }
    }
}

fn tickRoom(s: *Server, room: *Room, here: []Player) void {
    for (here) |*p| {
        if (!p.live) continue;
        if (p.life == 0) {
            p.respawn_in -|= 1;
            if (p.respawn_in == 0) s.enter(p);
        }
        p.advance(room);
    }
    room.tick();
    for (room.events.slice()) |e| {
        // Winning the round comes with worlds.
        if (e.kind != .player_died) continue;
        const p = &here[e.who.sub];
        p.life = 0;
        p.respawn_in = respawn_ticks;
        p.killer = if (e.killer.eql(e.who)) .none else e.killer;
    }
    room.events.len = 0;
}

/// Spreads `hz` updates evenly over each second of ticks.
fn due(now: u64, hz: u64) bool {
    return now * hz / rate != (now - 1) * hz / rate;
}

/// Whether anything in the room could move without its players' own input.
fn isLively(room: *Room, here: []const Player) bool {
    var players: usize = 0;
    for (here) |*p| players += @intFromBool(p.live);
    if (players > 1) return true;
    for (room.ents()) |*e| {
        if (e.kind == .creature or e.kind == .shot or e.kind == .boss) return true;
    }
    return room.fx.len > 0;
}

fn broadcast(s: *Server, room: *Room, here: []Player, out: anytype) void {
    if (!due(s.now, if (isLively(room, here)) lively_hz else quiet_hz)) return;
    // Changes beyond what one packet holds stay queued.
    const changes = room.field.changed()[0..@min(max_tile_changes, room.field.changed().len)];
    const refresh = due(s.now, tiles_hz);
    for (here) |*p| {
        if (!p.live or !p.proven) continue;
        if (changes.len > 0 or p.tiles_owed > 0 or refresh) sendTiles(room, p, changes, out);
        const e = room.playerById(p.life) orelse {
            sendDead(p, out);
            continue;
        };
        s.sendState(room, p, e, out);
        const body = room.playerOf(e).?;
        if (!body.bag_changed and !due(s.now, bag_hz)) continue;
        body.bag_changed = false;
        var w: protocol.Writer = .{};
        w.int(u8, @backingInt(protocol.Tell.bag));
        w.bag(body);
        out.send(p.address, w.written());
    }
    room.field.settle(changes.len);
    room.fx.len = 0;
    room.notices.len = 0;
}

fn sendDead(p: *const Player, out: anytype) void {
    var w: protocol.Writer = .{};
    w.int(u8, @backingInt(protocol.Tell.dead));
    w.int(u16, p.respawn_in);
    w.int(u8, @intFromBool(!p.killer.isNone()));
    w.int(u8, @backingInt(p.killer.kind));
    w.int(u8, p.killer.sub);
    out.send(p.address, w.written());
}

/// A stretch of the room, then single tiles that just changed.
fn sendTiles(room: *const Room, p: *Player, changes: []const u16, out: anytype) void {
    const cells = room.field.cells;
    const n: u16 = @intCast(@min(cells.len - p.next_tile, if (p.tiles_owed > 0) catch_up_tiles else refresh_tiles));
    var w: protocol.Writer = .{};
    w.int(u8, @backingInt(protocol.Tell.tiles));
    w.int(u16, @intCast(room.field.w));
    w.int(u16, @intCast(room.field.h));
    w.int(u16, p.next_tile);
    w.int(u16, n);
    for (cells[p.next_tile..][0..n]) |c| w.tile(c);
    w.int(u8, @intCast(changes.len));
    for (changes) |i| {
        w.int(u16, i);
        w.tile(cells[i]);
    }
    p.next_tile = @intCast((p.next_tile + n) % cells.len);
    p.tiles_owed -|= n;
    out.send(p.address, w.written());
}

fn sendState(s: *const Server, room: *Room, p: *const Player, me: *sim.entity.Ent, out: anytype) void {
    const body = room.playerOf(me).?;
    var w: protocol.Writer = .{};
    w.int(u8, @backingInt(protocol.Tell.state));
    w.int(u32, @truncate(s.now));
    w.int(u32, p.ack);
    w.int(u16, p.command);
    w.int(u16, me.id);
    w.moveState(&body.move);
    w.float(me.hp);
    w.float(me.max_hp);
    w.int(u8, protocol.fraction(body.breath));
    w.int(u8, @as(u8, @intFromBool(me.stun > 0)) | @as(u8, @intFromBool(body.scoped)) << 1);
    w.hand(body.bag.hand(0));
    w.hand(body.bag.hand(1));

    const told = w.reserve();
    for (room.notices.slice()) |n| {
        if (n.player != p.life or told.* == max_notices) continue;
        told.* += 1;
        for ([_]u8{ @backingInt(n.kind), n.item_kind, n.item, n.level }) |v| w.int(u8, v);
    }

    // Players first, then whatever else can move. The rest takes turns, and is gone if not mentioned for two seconds.
    const shown = w.reserve();
    const ents = room.ents();
    const turn = @as(usize, @truncate(s.now)) * 7;
    for ([_]Urgency{ .player, .mobile, .still }) |u| for (0..ents.len) |k| {
        const e = &ents[if (u == .still) (k + turn) % ents.len else k];
        if (urgency(e) != u) continue;
        if (w.room() < protocol.ent_size + fx_reserve) break;
        w.ent(room, e);
        shown.* += 1;
    };
    const effects = w.reserve();
    for (room.fx.slice()) |f| {
        if (w.room() < protocol.fx_size) break;
        w.effect(f);
        effects.* += 1;
    }
    out.send(p.address, w.written());
}

const Urgency = enum { player, mobile, still };

fn urgency(e: *const sim.entity.Ent) Urgency {
    return switch (e.kind) {
        .player => .player,
        .creature, .shot, .boss => .mobile,
        else => .still,
    };
}

const testing = std.testing;

/// Keeps the last packet of each kind sent to each port.
const Inbox = struct {
    const kinds = @typeInfo(protocol.Tell).@"enum".field_names.len;
    last: [64][kinds][protocol.max_packet]u8 = undefined,
    len: [64][kinds]usize = @splat(@splat(0)),
    sent: [64][kinds]usize = @splat(@splat(0)),

    fn send(b: *Inbox, to: Address, data: []const u8) void {
        const i = to.getPort();
        @memcpy(b.last[i][data[0]][0..data.len], data);
        b.len[i][data[0]] = data.len;
        b.sent[i][data[0]] += 1;
    }

    /// Reads from after the byte that says what kind it is.
    fn reader(b: *const Inbox, port: usize, kind: protocol.Tell) error{NothingSent}!protocol.Reader {
        const k = @backingInt(kind);
        if (b.len[port][k] == 0) return error.NothingSent;
        return .{ .data = b.last[port][k][1..b.len[port][k]] };
    }

    fn count(b: *const Inbox, port: usize, kind: protocol.Tell) usize {
        return b.sent[port][@backingInt(kind)];
    }
};

const Client = struct {
    address: Address,
    slot: u32,
    key: u64,
    seq: u32 = 0,
    commands: u16 = 0,

    fn join(s: *Server, b: *Inbox, port: u16) !Client {
        const address: Address = .{ .ip4 = .loopback(port) };
        var hello: [protocol.hello_size]u8 = @splat(0);
        hello[1] = protocol.version;
        s.receive(address, &hello, b);
        var r = b.reader(port, .welcome) catch return error.Refused;
        return .{ .address = address, .slot = try r.int(u32), .key = try r.int(u64) };
    }

    fn start(c: *const Client, w: *protocol.Writer, ask: protocol.Ask) void {
        w.int(u8, @backingInt(ask));
        w.int(u32, c.slot);
        w.int(u64, c.key);
    }

    fn press(c: *Client, s: *Server, b: *Inbox, buttons: sim.Buttons, aim: u16, times: u8) void {
        var w: protocol.Writer = .{};
        c.start(&w, .input);
        w.int(u8, times);
        for (0..times) |_| {
            c.seq += 1;
            w.int(u32, c.seq);
            w.int(u16, @bitCast(buttons));
            w.int(u16, aim);
        }
        s.receive(c.address, w.written(), b);
    }

    fn command(c: *Client, s: *Server, b: *Inbox, bytes: [sim.Command.size]u8) void {
        var w: protocol.Writer = .{};
        c.start(&w, .command);
        w.int(u16, c.commands +% 1);
        for (bytes) |v| w.int(u8, v);
        s.receive(c.address, w.written(), b);
    }

    fn ent(c: *const Client, s: *Server) ?*sim.entity.Ent {
        const p = &s.players[c.slot];
        return s.roomOf(p).playerById(p.life);
    }
};

const Fixture = struct {
    prng: std.Random.DefaultPrng = .init(1),
    server: Server = undefined,
    inbox: Inbox = .{},

    fn start(f: *Fixture, capacity: u32) !void {
        f.server = try .init(testing.allocator, capacity, f.prng.random());
    }

    fn join(f: *Fixture, port: u16) !Client {
        return .join(&f.server, &f.inbox, port);
    }

    /// Leaves only players in a room, so nothing happens by itself.
    fn clear(f: *Fixture, room: usize) void {
        for (f.server.rooms[room].?.ents()) |*e| {
            if (e.kind != .player) e.dead = true;
        }
    }
};

test "players in a room see each other, at the lively rate" {
    var f: Fixture = .{};
    try f.start(16);
    defer f.server.deinit();
    var a = try f.join(1);
    var b = try f.join(2);
    f.clear(0);
    for (0..60) |_| {
        a.press(&f.server, &f.inbox, .{ .right = true }, 0, 1);
        b.press(&f.server, &f.inbox, .{}, 0, 1);
        f.server.tick(&f.inbox);
    }
    try testing.expectEqual(lively_hz, f.inbox.count(1, .state));

    const walker = a.ent(&f.server).?;
    try testing.expect(walker.pos.x > arena.entrance.x + 50);
    // Somewhere in what the other player was told is exactly this.
    var w: protocol.Writer = .{};
    w.ent(&f.server.rooms[0].?, walker);
    try testing.expect(std.mem.find(u8, (try f.inbox.reader(2, .state)).data, w.written()) != null);
}

test "someone alone with nothing alive hears once a second" {
    var f: Fixture = .{};
    try f.start(8);
    defer f.server.deinit();
    var a = try f.join(1);
    f.clear(0);
    for (0..180) |_| {
        a.press(&f.server, &f.inbox, .{}, 0, 1);
        f.server.tick(&f.inbox);
    }
    try testing.expectEqual(3, f.inbox.count(1, .state));
}

test "nothing but the key is sent to an address that has not used it" {
    var f: Fixture = .{};
    try f.start(8);
    defer f.server.deinit();
    var a = try f.join(1);
    for (0..60) |_| f.server.tick(&f.inbox);
    for (f.inbox.sent[1], 0..) |n, kind| try testing.expectEqual(@intFromBool(kind == @backingInt(protocol.Tell.welcome)), n);
    a.press(&f.server, &f.inbox, .{}, 0, 1);
    for (0..60) |_| f.server.tick(&f.inbox);
    try testing.expect(f.inbox.count(1, .state) > 0);
}

test "sending input faster does not move a player faster" {
    var f: Fixture = .{};
    try f.start(8);
    defer f.server.deinit();
    var honest = try f.join(1);
    var cheat = try f.join(2);
    f.clear(0);
    const starts = [2]f32{ honest.ent(&f.server).?.pos.x, cheat.ent(&f.server).?.pos.x };
    for (0..40) |_| {
        honest.press(&f.server, &f.inbox, .{ .left = true }, 0, 1);
        cheat.press(&f.server, &f.inbox, .{ .left = true }, 0, 3);
        f.server.tick(&f.inbox);
    }
    try testing.expectApproxEqAbs(honest.ent(&f.server).?.pos.x - starts[0], cheat.ent(&f.server).?.pos.x - starts[1], 0.01);
}

test "input batched into one packet is caught up" {
    var f: Fixture = .{};
    try f.start(8);
    defer f.server.deinit();
    var a = try f.join(1);
    for (0..8) |_| f.server.tick(&f.inbox);
    a.press(&f.server, &f.inbox, .{ .right = true }, 0, 8);
    for (0..3) |_| f.server.tick(&f.inbox);
    try testing.expectEqual(8, f.server.players[a.slot].ack);
}

test "clients can rebuild the room, including what is dug out of it" {
    var f: Fixture = .{};
    try f.start(8);
    defer f.server.deinit();
    var a = try f.join(1);
    f.clear(0);
    const field = &f.server.rooms[0].?.field;
    var mine: [arena.w * arena.h][protocol.tile_size]u8 = @splat(@splat(0xff));
    var seen: usize = 0;
    for (0..400) |i| {
        if (i == 200) for (0..60) |k| field.setMat(@intCast(k + 1), 20, .glass);
        a.press(&f.server, &f.inbox, .{}, 0, 1);
        f.server.tick(&f.inbox);
        if (f.inbox.count(1, .tiles) == seen) continue;
        seen = f.inbox.count(1, .tiles);
        var r = try f.inbox.reader(1, .tiles);
        try testing.expectEqual(arena.w, try r.int(u16));
        try testing.expectEqual(arena.h, try r.int(u16));
        const from = try r.int(u16);
        for (0..try r.int(u16)) |k| mine[from + k] = @bitCast(try r.int(u16));
        for (0..try r.int(u8)) |_| mine[try r.int(u16)] = @bitCast(try r.int(u16));
    }
    for (field.cells, mine) |c, m| {
        var w: protocol.Writer = .{};
        w.tile(c);
        try testing.expectEqualSlices(u8, w.written(), &m);
    }
}

test "the server decides who dies, tells them, and brings them back" {
    var f: Fixture = .{};
    try f.start(8);
    defer f.server.deinit();
    var a = try f.join(1);
    var b = try f.join(2);
    f.clear(0);
    f.server.tick(&f.inbox);
    a.ent(&f.server).?.pos = .init(300, arena.entrance.y - 10);
    const room = &f.server.rooms[0].?;
    room.playerOf(a.ent(&f.server).?).?.move.pos = .init(300, arena.entrance.y - 10);
    const first_life = f.server.players[a.slot].life;
    for (0..900) |i| {
        const target = a.ent(&f.server) orelse break;
        const shooter = b.ent(&f.server).?;
        const turns = target.pos.sub(shooter.pos).angle() / std.math.tau;
        a.press(&f.server, &f.inbox, .{}, 0, 1);
        b.press(&f.server, &f.inbox, .{ .fire_l = i % 2 == 0 }, @truncate(@as(u32, @intFromFloat(@mod(turns, 1) * 65535))), 1);
        f.server.tick(&f.inbox);
    }
    try testing.expectEqual(null, a.ent(&f.server));
    try testing.expectEqual(1, room.playerOf(b.ent(&f.server).?).?.kills);
    for (0..respawn_ticks) |_| {
        a.press(&f.server, &f.inbox, .{}, 0, 1);
        f.server.tick(&f.inbox);
    }
    var r = try f.inbox.reader(1, .dead);
    _ = try r.int(u16);
    try testing.expectEqual(1, try r.int(u8));
    try testing.expectEqual(@backingInt(sim.entity.Kind.player), try r.int(u8));
    try testing.expectEqual(b.slot % room_seats, try r.int(u8));
    try testing.expect(a.ent(&f.server) != null);
    try testing.expect(f.server.players[a.slot].life != first_life);
}

test "commands are carried out once, however often they arrive" {
    var f: Fixture = .{};
    try f.start(8);
    defer f.server.deinit();
    var a = try f.join(1);
    const e = a.ent(&f.server).?;
    const bag = &f.server.rooms[0].?.playerOf(e).?.bag;
    // Putting the sidearm away, then the same packet again, which would take it back out.
    const id = bag.items()[0].id;
    for (0..3) |_| a.command(&f.server, &f.inbox, .{ 1, id, 0, 0, 0, 0 });
    try testing.expectEqual(null, bag.hand(0));
    a.commands += 1;
    a.command(&f.server, &f.inbox, .{ 1, id, 0, 0, 0, 0 });
    try testing.expect(bag.hand(0) != null);
}

test "no packet outgrows a datagram in a full, fighting room" {
    var f: Fixture = .{};
    try f.start(8);
    defer f.server.deinit();
    var clients: [room_seats]Client = undefined;
    for (&clients, 1..) |*c, port| c.* = try f.join(@intCast(port));
    var random = f.prng.random();
    for (0..1500) |i| {
        const room = &f.server.rooms[0].?;
        for (&clients) |*c| {
            if (i % 50 == 0) if (c.ent(&f.server)) |e| room.conjure(e, .weapon, random.intRangeLessThan(u8, 1, sim.defs.count(sim.defs.WeaponType)));
            c.press(&f.server, &f.inbox, @bitCast(random.int(u16)), random.int(u16), 1);
        }
        // Writing past the end of a packet would panic here.
        f.server.tick(&f.inbox);
    }
    for (1..room_seats + 1) |port| try testing.expect(f.inbox.count(port, .state) > 100);
}

test "bad packets and wrong keys are ignored, silence times out, full servers refuse" {
    var f: Fixture = .{};
    try f.start(1);
    defer f.server.deinit();
    var a = try f.join(1);

    var thief = a;
    thief.key +%= 1;
    thief.press(&f.server, &f.inbox, .{ .right = true }, 0, 1);
    var random = f.prng.random();
    for (0..4000) |_| {
        var junk: [40]u8 = undefined;
        random.bytes(&junk);
        // Half of them know the key, and may do anything but leave.
        junk[0] = random.uintLessThan(u8, 6);
        if (random.boolean()) {
            std.mem.writeInt(u32, junk[1..5], a.slot, .little);
            std.mem.writeInt(u64, junk[5..13], a.key, .little);
            if (junk[0] == @backingInt(protocol.Ask.leave) or junk[0] == @backingInt(protocol.Ask.input)) junk[0] = @backingInt(protocol.Ask.command);
        }
        if (junk[0] != @backingInt(protocol.Ask.hello)) f.server.receive(a.address, junk[0..random.uintAtMost(usize, junk.len)], &f.inbox);
    }
    f.server.tick(&f.inbox);
    try testing.expectEqual(0, f.server.players[a.slot].ack);

    try testing.expectError(error.Refused, f.join(2));
    for (0..timeout_ticks + 1) |_| f.server.tick(&f.inbox);
    try testing.expectEqual(0, f.server.online());
    // The empty room is gone, and the next one starts fresh.
    try testing.expectEqual(null, f.server.rooms[0]);
    a = try f.join(1);
    try testing.expect(a.ent(&f.server) != null);
}

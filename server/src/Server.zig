//! Authoritative state for every connected player, in tables allocated once at startup. Knows nothing about sockets:
//! packets go in through `receive` and come out through any `out` with `send(address, bytes)`.
const std = @import("std");
const sim = @import("sim");
const protocol = @import("protocol.zig");
const Address = std.Io.net.IpAddress;

const Server = @This();

/// Until worlds are ported, neighbouring slots share a room and every room is the same arena.
pub const room_seats = 8;
const rate = sim.player.ticks_per_second;
/// How often players sharing a room get updates, and how often someone alone does.
const shared_hz = 24;
const solo_hz = 1;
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
    ack: u32 = 0,
    starved: u8 = 0,
    /// Earned one per tick and spent one per step, so sending input faster does not move anyone faster.
    credit: u8 = 0,
    move: sim.MoveState,
    /// Indexed by sequence number. Entries at or below `ack` are spent.
    inputs: [protocol.max_inputs]sim.Input = @splat(.{}),

    fn nextInput(p: *const Player) ?sim.Input {
        var best: ?sim.Input = null;
        for (p.inputs) |i| {
            if (i.seq > p.ack and (best == null or i.seq < best.?.seq)) best = i;
        }
        return best;
    }

    fn advance(p: *Player, g: sim.Grid) void {
        p.credit = @min(max_credit, p.credit + 1);
        for (0..@min(max_burst, p.credit)) |_| {
            const input = p.nextInput() orelse {
                p.starved +|= 1;
                if (p.starved >= starve_ticks) p.step(.{ .seq = p.ack }, g);
                return;
            };
            p.starved = 0;
            p.ack = input.seq;
            p.step(input, g);
        }
    }

    fn step(p: *Player, input: sim.Input, g: sim.Grid) void {
        p.credit -= 1;
        sim.player.step(&p.move, input, g, &.{}, 0);
    }
};

players: []Player,
/// Slots not in use, as a stack.
free: []u32,
free_len: usize,
now: u64 = 0,
keys: std.Random,
arena: [arena_w * arena_h]sim.Cell,

const arena_w = 64;
const arena_h = 36;
const arena_floor = 27;

pub fn init(gpa: std.mem.Allocator, capacity: u32, keys: std.Random) !Server {
    const players = try gpa.alloc(Player, capacity);
    errdefer gpa.free(players);
    for (players) |*p| p.live = false;
    const free = try gpa.alloc(u32, capacity);
    for (free, 0..) |*f, i| f.* = @intCast(capacity - 1 - i);
    return .{ .players = players, .free = free, .free_len = capacity, .keys = keys, .arena = buildArena() };
}

pub fn deinit(s: *Server, gpa: std.mem.Allocator) void {
    gpa.free(s.players);
    gpa.free(s.free);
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
            const p = &s.players[try s.authenticate(&r)];
            p.address = from;
            p.heard = s.now;
            for (0..@min(try r.int(u8), protocol.max_inputs)) |_| {
                const input: sim.Input = .{ .seq = try r.int(u32), .buttons = @bitCast(try r.int(u16)), .aim = try r.int(u16) };
                if (input.seq <= p.ack or input.seq - p.ack > max_lead) continue;
                const slot = &p.inputs[input.seq % protocol.max_inputs];
                if (input.seq > slot.seq) slot.* = input;
            }
        },
        .leave => s.drop(try s.authenticate(&r)),
        _ => {},
    }
}

fn authenticate(s: *const Server, r: *protocol.Reader) error{ Truncated, BadKey }!u32 {
    const slot = try r.int(u32);
    const key = try r.int(u64);
    if (slot >= s.players.len or !s.players[slot].live or s.players[slot].key != key) return error.BadKey;
    return slot;
}

fn join(s: *Server, from: Address, out: anytype) void {
    var w: protocol.Writer = .{};
    if (s.free_len == 0) {
        w.int(u8, @backingInt(protocol.Tell.full));
        return out.send(from, w.written());
    }
    s.free_len -= 1;
    const slot = s.free[s.free_len];
    const start: sim.Vec2 = .init((arena_w / 2) * sim.grid.tile, arena_floor * sim.grid.tile - sim.player.half.y);
    s.players[slot] = .{
        .live = true,
        .address = from,
        .key = s.keys.int(u64),
        .heard = s.now,
        .move = .{ .pos = start, .face = 1 },
    };
    w.int(u8, @backingInt(protocol.Tell.welcome));
    w.int(u32, slot);
    w.int(u64, s.players[slot].key);
    out.send(from, w.written());
}

fn drop(s: *Server, slot: u32) void {
    s.players[slot].live = false;
    s.free[s.free_len] = slot;
    s.free_len += 1;
}

pub fn tick(s: *Server, out: anytype) void {
    s.now += 1;
    const g: sim.Grid = .{ .cells = &s.arena, .w = arena_w, .h = arena_h };
    var first: usize = 0;
    while (first < s.players.len) : (first += room_seats) {
        const room = s.players[first..@min(first + room_seats, s.players.len)];
        var here: usize = 0;
        for (room, first..) |*p, slot| {
            if (!p.live) continue;
            if (s.now - p.heard > timeout_ticks) {
                s.drop(@intCast(slot));
                continue;
            }
            p.advance(g);
            here += 1;
        }
        if (here > 0 and due(s.now, if (here > 1) shared_hz else solo_hz)) s.broadcast(room, out);
    }
}

/// Spreads `hz` updates evenly over each second of ticks.
fn due(now: u64, hz: u64) bool {
    return now * hz / rate != (now - 1) * hz / rate;
}

fn broadcast(s: *const Server, room: []const Player, out: anytype) void {
    var spots: [room_seats]protocol.Spot = undefined;
    var count: usize = 0;
    for (room, 0..) |*p, seat| {
        if (!p.live) continue;
        spots[count] = .init(@intCast(seat), p.move.pos);
        count += 1;
    }
    for (room, 0..) |*p, seat| {
        if (!p.live) continue;
        var w: protocol.Writer = .{};
        w.int(u8, @backingInt(protocol.Tell.state));
        w.int(u32, @truncate(s.now));
        w.int(u32, p.ack);
        w.moveState(&p.move);
        w.int(u8, @intCast(count - 1));
        for (spots[0..count]) |spot| {
            if (spot.seat != seat) w.int(u32, @bitCast(spot));
        }
        out.send(p.address, w.written());
    }
}

fn buildArena() [arena_w * arena_h]sim.Cell {
    var cells: [arena_w * arena_h]sim.Cell = @splat(.{});
    for (&cells, 0..) |*c, i| {
        const x = i % arena_w;
        const y = i / arena_w;
        if (x == 0 or x == arena_w - 1 or y == 0 or y >= arena_floor) c.mat = .bedrock;
        if (y == arena_floor - 5 and x >= 10 and x < 24) c.mat = .platform;
        if (y >= arena_floor - 2 and y < arena_floor and x >= 44 and x < 50) c.mat = .rock;
    }
    return cells;
}

const testing = std.testing;

/// Keeps the last packet sent to each port.
const Inbox = struct {
    last: [64][protocol.max_packet]u8 = undefined,
    len: [64]usize = @splat(0),
    sent: [64]usize = @splat(0),

    fn send(b: *Inbox, to: Address, data: []const u8) void {
        const i = to.getPort();
        @memcpy(b.last[i][0..data.len], data);
        b.len[i] = data.len;
        b.sent[i] += 1;
    }

    fn reader(b: *const Inbox, i: usize) protocol.Reader {
        return .{ .data = b.last[i][0..b.len[i]] };
    }
};

const Client = struct {
    address: Address,
    slot: u32,
    key: u64,
    seq: u32 = 0,

    fn join(s: *Server, b: *Inbox, port: u16) !Client {
        const address: Address = .{ .ip4 = .loopback(port) };
        var hello: [protocol.hello_size]u8 = @splat(0);
        hello[1] = protocol.version;
        s.receive(address, &hello, b);
        var r = b.reader(port);
        if (try r.int(u8) != @backingInt(protocol.Tell.welcome)) return error.Refused;
        return .{ .address = address, .slot = try r.int(u32), .key = try r.int(u64) };
    }

    fn press(c: *Client, s: *Server, b: *Inbox, buttons: sim.Buttons, times: u8) void {
        var w: protocol.Writer = .{};
        w.int(u8, @backingInt(protocol.Ask.input));
        w.int(u32, c.slot);
        w.int(u64, c.key);
        w.int(u8, times);
        for (0..times) |_| {
            c.seq += 1;
            w.int(u32, c.seq);
            w.int(u16, @bitCast(buttons));
            w.int(u16, 0);
        }
        s.receive(c.address, w.written(), b);
    }
};

const Fixture = struct {
    prng: std.Random.DefaultPrng = .init(1),
    server: Server = undefined,
    inbox: Inbox = .{},

    fn start(f: *Fixture, capacity: u32) !void {
        f.server = try .init(testing.allocator, capacity, f.prng.random());
    }
};

test "players in a room see each other, at the shared rate" {
    var f: Fixture = .{};
    try f.start(16);
    defer f.server.deinit(testing.allocator);
    var a: Client = try .join(&f.server, &f.inbox, 1);
    var b: Client = try .join(&f.server, &f.inbox, 2);
    const before = f.inbox.sent[1];
    for (0..60) |_| {
        a.press(&f.server, &f.inbox, .{ .right = true }, 1);
        b.press(&f.server, &f.inbox, .{}, 1);
        f.server.tick(&f.inbox);
    }
    try testing.expectEqual(shared_hz, f.inbox.sent[1] - before);

    const walker = f.server.players[a.slot].move.pos;
    try testing.expect(walker.x > 256 + 90);
    var r = f.inbox.reader(2);
    const spot: protocol.Spot = @bitCast(std.mem.readInt(u32, r.data[r.data.len - 4 ..][0..4], .little));
    try testing.expectEqual(protocol.Spot.init(@intCast(a.slot % room_seats), walker), spot);
}

test "someone alone hears once a second" {
    var f: Fixture = .{};
    try f.start(8);
    defer f.server.deinit(testing.allocator);
    var a: Client = try .join(&f.server, &f.inbox, 1);
    for (0..180) |_| {
        a.press(&f.server, &f.inbox, .{}, 1);
        f.server.tick(&f.inbox);
    }
    try testing.expectEqual(1 + 3, f.inbox.sent[1]);
}

test "sending input faster does not move a player faster" {
    var f: Fixture = .{};
    try f.start(8);
    defer f.server.deinit(testing.allocator);
    var honest: Client = try .join(&f.server, &f.inbox, 1);
    var cheat: Client = try .join(&f.server, &f.inbox, 2);
    for (0..60) |_| {
        honest.press(&f.server, &f.inbox, .{ .right = true }, 1);
        cheat.press(&f.server, &f.inbox, .{ .right = true }, 3);
        f.server.tick(&f.inbox);
    }
    try testing.expectEqual(f.server.players[honest.slot].move.pos, f.server.players[cheat.slot].move.pos);
}

test "input batched into one packet is caught up" {
    var f: Fixture = .{};
    try f.start(8);
    defer f.server.deinit(testing.allocator);
    var a: Client = try .join(&f.server, &f.inbox, 1);
    for (0..8) |_| f.server.tick(&f.inbox);
    a.press(&f.server, &f.inbox, .{ .right = true }, 8);
    for (0..3) |_| f.server.tick(&f.inbox);
    try testing.expectEqual(8, f.server.players[a.slot].ack);
}

test "bad packets and wrong keys are ignored, silence times out, full servers refuse" {
    var f: Fixture = .{};
    try f.start(1);
    defer f.server.deinit(testing.allocator);
    var a: Client = try .join(&f.server, &f.inbox, 1);

    var thief = a;
    thief.key +%= 1;
    thief.press(&f.server, &f.inbox, .{ .right = true }, 1);
    var random = f.prng.random();
    for (0..2000) |_| {
        var junk: [40]u8 = undefined;
        random.bytes(&junk);
        junk[0] = random.uintLessThan(u8, 4);
        if (junk[0] != 0) f.server.receive(a.address, junk[0..random.uintAtMost(usize, junk.len)], &f.inbox);
    }
    f.server.tick(&f.inbox);
    try testing.expectEqual(0, f.server.players[a.slot].ack);

    try testing.expectError(error.Refused, Client.join(&f.server, &f.inbox, 2));
    for (0..timeout_ticks + 1) |_| f.server.tick(&f.inbox);
    try testing.expectEqual(0, f.server.online());
    a = try .join(&f.server, &f.inbox, 1);
}

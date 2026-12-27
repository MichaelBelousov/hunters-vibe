//! Everyone connected, in groups that play a match together. Knows nothing about sockets: packets go in through `receive`
//! and come out through any `out` with `send(address, bytes)`.
const std = @import("std");
const sim = @import("sim");
const protocol = @import("protocol.zig");
pub const Match = @import("Match.zig");
const Stream = @import("Stream.zig");
const Records = @import("Records.zig");
const Address = std.Io.net.IpAddress;
const SipHash = std.crypto.auth.siphash.SipHash64(2, 4);

const Server = @This();

const rate = sim.player.ticks_per_second;
const timeout_ticks = 10 * rate;

pub const Config = struct {
    capacity: u32,
    match: Match.Config = .{},
};

const Player = struct {
    live: bool = false,
    address: Address = undefined,
    key: u64 = 0,
    /// Chosen by the client, so a repeated hello is known to be from the same one.
    nonce: u64 = 0,
    heard: u64 = 0,
};

gpa: std.mem.Allocator,
cfg: Config,
tools: *Match.Tools,
players: []Player,
/// Slots not in use, as a stack.
free: []u32,
free_len: usize,
/// One for every `Match.seats` slots, there only while someone is in it.
matches: []?*Match,
now: u64 = 0,
keys: std.Random,
/// Turns an address into the cookie only its owner gets to see.
secret: [SipHash.key_length]u8,

pub fn init(gpa: std.mem.Allocator, cfg: Config, keys: std.Random) !Server {
    const tools = try gpa.create(Match.Tools);
    errdefer gpa.destroy(tools);
    tools.* = try .init(gpa);
    errdefer tools.deinit();
    const players = try gpa.alloc(Player, cfg.capacity);
    errdefer gpa.free(players);
    @memset(players, .{});
    const free = try gpa.alloc(u32, cfg.capacity);
    errdefer gpa.free(free);
    for (free, 0..) |*f, i| f.* = @intCast(cfg.capacity - 1 - i);
    const matches = try gpa.alloc(?*Match, try std.math.divCeil(u32, cfg.capacity, Match.seats));
    @memset(matches, null);
    var s: Server = .{ .gpa = gpa, .cfg = cfg, .tools = tools, .players = players, .free = free, .free_len = cfg.capacity, .matches = matches, .keys = keys, .secret = undefined };
    keys.bytes(&s.secret);
    s.cfg.match.spray_seed = keys.int(u32);
    s.cfg.match.secret = keys.int(u64);
    return s;
}

pub fn deinit(s: *Server) void {
    for (s.matches) |m| if (m) |match| {
        match.deinit();
        s.gpa.destroy(match);
    };
    s.gpa.free(s.matches);
    s.gpa.free(s.free);
    s.gpa.free(s.players);
    s.tools.deinit();
    s.gpa.destroy(s.tools);
}

pub fn online(s: *const Server) usize {
    return s.players.len - s.free_len;
}

pub fn matchOf(s: *Server, slot: u32) *Match {
    return s.matches[slot / Match.seats].?;
}

pub fn seatOf(s: *Server, slot: u32) *Match.Seat {
    return &s.matchOf(slot).seat[slot % Match.seats];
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
        .hello => if (data.len >= protocol.hello_size) try s.greet(from, &r, out),
        .input => {
            const seat = s.seatOf(try s.authenticate(from, &r));
            seat.stream.acknowledge(try r.int(u32));
            for (0..@min(try r.int(u8), protocol.max_inputs)) |_| {
                seat.addInput(.{ .seq = try r.int(u32), .buttons = @bitCast(try r.int(u16)), .aim = try r.int(u16) });
            }
        },
        .command => {
            const slot = try s.authenticate(from, &r);
            const first = try r.int(u16);
            for (0..@min(try r.int(u8), protocol.max_commands)) |i| {
                s.matchOf(slot).run(s.seatOf(slot), first +% @as(u16, @intCast(i)), (try r.bytes(sim.Command.size))[0..sim.Command.size].*);
            }
        },
        .leave => s.drop(try s.authenticate(from, &r)),
        _ => {},
    }
}

fn authenticate(s: *Server, from: Address, r: *protocol.Reader) error{ Truncated, BadKey }!u32 {
    const slot = try r.int(u32);
    const key = try r.int(u64);
    if (slot >= s.players.len or !s.players[slot].live or s.players[slot].key != key) return error.BadKey;
    s.players[slot].address = from;
    s.players[slot].heard = s.now;
    return slot;
}

fn cookieFor(s: *const Server, from: Address, nonce: u64) u64 {
    var h: SipHash = .init(&s.secret);
    switch (from) {
        .ip4 => |a| {
            h.update(&a.bytes);
            h.update(std.mem.asBytes(&a.port));
        },
        .ip6 => |a| {
            h.update(&a.bytes);
            h.update(std.mem.asBytes(&a.port));
        },
    }
    h.update(std.mem.asBytes(&nonce));
    return h.finalInt();
}

/// Nothing is kept about an address, and nothing expensive done for it, until it proves that it gets our replies.
fn greet(s: *Server, from: Address, r: *protocol.Reader, out: anytype) error{Truncated}!void {
    const version = try r.int(u16);
    const nonce = try r.int(u64);
    const cookie = try r.int(u64);
    const token = (try r.bytes(protocol.token_size))[0..protocol.token_size];
    const name = try r.text();
    if (version != protocol.version) return refuse(from, nonce, .version, out);
    if (cookie != s.cookieFor(from, nonce)) {
        var buf: [32]u8 = undefined;
        var w: protocol.Writer = .{ .buf = &buf };
        w.tag(protocol.Tell.challenge);
        w.int(u64, nonce);
        w.int(u64, s.cookieFor(from, nonce));
        w.int(u64, if (s.tools.records) |*kept| kept.salt else 0);
        return out.send(from, w.written());
    }
    const back = s.known(from, nonce);
    // They will ask again.
    if (back == null and s.free_len > 0 and !s.tools.may_make_world) return;
    const slot = back orelse s.admit(from, nonce, token, name) orelse return refuse(from, nonce, .full, out);
    var buf: [32]u8 = undefined;
    var w: protocol.Writer = .{ .buf = &buf };
    w.tag(protocol.Tell.welcome);
    w.int(u64, nonce);
    w.int(u32, slot);
    w.int(u64, s.players[slot].key);
    w.int(u8, @intCast(slot % Match.seats + 1));
    w.int(u32, s.cfg.match.spray_seed);
    out.send(from, w.written());
}

fn refuse(to: Address, nonce: u64, why: protocol.Refusal, out: anytype) void {
    var buf: [16]u8 = undefined;
    var w: protocol.Writer = .{ .buf = &buf };
    w.tag(protocol.Tell.refused);
    w.int(u64, nonce);
    w.tag(why);
    out.send(to, w.written());
}

/// The slot of a client whose welcome got lost.
fn known(s: *const Server, from: Address, nonce: u64) ?u32 {
    for (s.players, 0..) |*p, i| {
        if (p.live and p.nonce == nonce and p.address.eql(&from)) return @intCast(i);
    }
    return null;
}

/// Null if every slot is taken or there is no memory for another world.
fn admit(s: *Server, from: Address, nonce: u64, token: *const [protocol.token_size]u8, name: []const u8) ?u32 {
    if (s.free_len == 0) return null;
    const slot = s.free[s.free_len - 1];
    const group = slot / Match.seats;
    if (s.matches[group] == null) {
        const m = s.gpa.create(Match) catch return null;
        var cfg = s.cfg.match;
        if (group > 0) cfg.seed = sim.Rng.hash(cfg.seed, group, 0, 0);
        cfg.secret = sim.Rng.hash(cfg.secret, group, 0, 0);
        m.* = .init(s.tools, cfg);
        s.matches[group] = m;
    }
    s.matches[group].?.join(slot % Match.seats, name) catch {
        s.closeIfEmpty(group);
        return null;
    };
    s.free_len -= 1;
    s.recognize(s.seatOf(slot), token);
    s.players[slot] = .{ .live = true, .address = from, .key = s.keys.int(u64), .nonce = nonce, .heard = s.now };
    return slot;
}

/// Only a hash of the token is kept, so the file with the scores does not let anyone pass for someone else.
fn recognize(s: *Server, seat: *Match.Seat, token: *const [protocol.token_size]u8) void {
    const records = if (s.tools.records) |*r| r else return;
    if (std.mem.allEqual(u8, token, 0)) return;
    var id: Records.Id = undefined;
    std.crypto.hash.Blake3.hash(token, &id, .{});
    seat.record = id;
    seat.score = records.find(&id);
    s.tools.log.add("{s}: {d} KILLS, {d} DEATHS IN ALL", .{ seat.name(), seat.score.kills, seat.score.deaths });
}

fn drop(s: *Server, slot: u32) void {
    s.matchOf(slot).drop(slot % Match.seats);
    s.players[slot].live = false;
    s.free[s.free_len] = slot;
    s.free_len += 1;
    s.closeIfEmpty(slot / Match.seats);
}

fn closeIfEmpty(s: *Server, group: usize) void {
    const m = s.matches[group].?;
    if (m.online() > 0) return;
    m.deinit();
    s.gpa.destroy(m);
    s.matches[group] = null;
}

pub fn tick(s: *Server, out: anytype) void {
    s.now += 1;
    s.tools.may_make_world = true;
    for (0..s.players.len) |slot| {
        const p = &s.players[slot];
        if (p.live and (s.now - p.heard > timeout_ticks or s.seatOf(@intCast(slot)).stream.overrun)) s.drop(@intCast(slot));
    }
    for (s.matches, 0..) |match, group| {
        const m = match orelse continue;
        m.tick();
        var addresses: [Match.seats]Address = undefined;
        for (&addresses, group * Match.seats..) |*a, slot| {
            if (slot < s.players.len) a.* = s.players[slot].address;
        }
        m.broadcast(&addresses, out);
        for (&m.seat, addresses) |*seat, a| {
            if (seat.live) seat.stream.flush(a, out);
        }
    }
    if (s.now % rate == 0) if (s.tools.records) |*r| {
        if (!r.flush()) s.tools.log.add("CANNOT SAVE SCORES: {s}", .{r.failure()});
    };
}

test {
    _ = protocol;
    _ = Stream;
    _ = Records;
    _ = @import("server_test.zig");
}

//! One simulated player with a socket of its own. Speaks the protocol like the game does, but keeps nothing of the world.
const std = @import("std");
const sim = @import("sim");
const protocol = @import("protocol");
const Stats = @import("Stats.zig");
const linux = std.os.linux;

const Client = @This();

const rate = sim.player.ticks_per_second;
/// Inputs sent again with each new one, like the game's client does.
const redundancy = 4;
const hello_ticks = 15;
const timeout_ns = 8 * std.time.ns_per_s;
/// Inputs whose sending time is remembered.
const history = 128;

pub const Phase = enum { idle, greeting, joined, refused, lost };

fd: linux.fd_t,
random: std.Random.SplitMix64,
phase: Phase = .idle,
nonce: u64,
cookie: u64 = 0,
slot: u32 = 0,
key: u64 = 0,
ticks: u32 = 0,
heard: i64 = 0,
inbox: Inbox = .{},
/// In a room and alive. The game sends no input otherwise.
playing: bool = false,
seq: u32 = 0,
acked: u32 = 0,
buttons: u16 = 0,
aim: u16 = 0,
sent: [history]Sent = @splat(.{}),
update: Update = .{},
/// The first and last update since recording began.
first: ?Mark = null,
last: Mark = .{},

const Sent = struct { at: i64 = 0, buttons: u16 = 0, aim: u16 = 0 };
const Mark = struct { tick: u32 = 0, at: i64 = 0 };
const Update = struct { tick: u32 = 0, parts: u8 = 0, got: u8 = 0 };

pub fn init(fd: linux.fd_t, seed: u64) Client {
    var random: std.Random.SplitMix64 = .init(seed);
    // People do not all press join in the same instant, so their retries do not line up either.
    const ticks: u32 = @intCast(random.next() % hello_ticks);
    return .{ .fd = fd, .nonce = random.next(), .random = random, .ticks = ticks };
}

/// Sends what the game would send in one tick.
pub fn tick(c: *Client, now: i64, stats: *Stats) void {
    c.ticks +%= 1;
    switch (c.phase) {
        .idle, .refused, .lost => {},
        .greeting => if (c.ticks % hello_ticks == 0) c.greet(stats),
        .joined => {
            if (now - c.heard > timeout_ns) {
                c.phase = .lost;
                return;
            }
            c.act(now);
            c.sendInput(stats);
        },
    }
}

pub fn greet(c: *Client, stats: *Stats) void {
    c.phase = .greeting;
    var buf: [protocol.hello_size]u8 = @splat(0);
    var w: protocol.Writer = .{ .buf = &buf };
    w.tag(protocol.Ask.hello);
    w.int(u16, protocol.version);
    w.int(u64, c.nonce);
    w.int(u64, c.cookie);
    for (0..protocol.token_size) |_| w.int(u8, 0);
    w.text("LOAD");
    c.send(&buf, stats);
}

/// Runs, jumps and shoots at random, changing its mind about five times a second.
fn act(c: *Client, now: i64) void {
    if (!c.playing) return;
    const roll = c.random.next();
    if (roll % (rate / 5) == 0) {
        const r = roll >> 16;
        const b: sim.Buttons = .{
            .left = r & 3 == 0,
            .right = r & 3 == 1,
            .up = r >> 2 & 7 == 0,
            .jump = r >> 5 & 1 == 0,
            .dash = r >> 6 & 7 == 0,
            .fire_l = r >> 9 & 1 == 0,
            .fire_r = r >> 10 & 3 == 0,
        };
        c.buttons = @bitCast(b);
        c.aim = @truncate(roll >> 48);
    }
    c.seq += 1;
    c.sent[c.seq % history] = .{ .at = now, .buttons = c.buttons, .aim = c.aim };
}

fn sendInput(c: *Client, stats: *Stats) void {
    var buf: [64]u8 = undefined;
    var w: protocol.Writer = .{ .buf = &buf };
    w.tag(protocol.Ask.input);
    w.int(u32, c.slot);
    w.int(u64, c.key);
    w.int(u32, c.inbox.have);
    const n = if (c.playing) @min(redundancy, c.seq) else 0;
    w.int(u8, @intCast(n));
    for (0..n) |i| {
        const seq: u32 = @intCast(c.seq - n + 1 + i);
        const input = c.sent[seq % history];
        w.int(u32, seq);
        w.int(u16, input.buttons);
        w.int(u16, input.aim);
    }
    c.send(w.written(), stats);
}

/// More than once, because nobody will be here to repeat it.
pub fn leave(c: *Client, stats: *Stats) void {
    if (c.phase != .joined) return;
    var buf: [16]u8 = undefined;
    var w: protocol.Writer = .{ .buf = &buf };
    w.tag(protocol.Ask.leave);
    w.int(u32, c.slot);
    w.int(u64, c.key);
    for (0..3) |_| c.send(w.written(), stats);
}

fn send(c: *Client, data: []const u8, stats: *Stats) void {
    if (linux.errno(linux.sendto(c.fd, data.ptr, data.len, linux.MSG.NOSIGNAL, null, 0)) != .SUCCESS) {
        stats.unsent += 1;
        return;
    }
    stats.up.add(data.len);
}

pub fn receive(c: *Client, data: []const u8, now: i64, stats: *Stats) void {
    stats.down.add(data.len);
    c.dispatch(data, now, stats) catch {
        stats.garbled += 1;
    };
}

fn dispatch(c: *Client, data: []const u8, now: i64, stats: *Stats) error{ Truncated, Unknown }!void {
    var r: protocol.Reader = .{ .data = data };
    const tell = std.enums.fromInt(protocol.Tell, try r.int(u8)) orelse return error.Unknown;
    switch (tell) {
        .state => if (c.phase == .joined) {
            c.heard = now;
            try c.readState(&r, now, stats);
        },
        .stream => if (c.phase == .joined) {
            c.heard = now;
            const at = try r.int(u32);
            c.inbox.add(at, r.data, c);
        },
        .challenge, .refused, .welcome => {
            if (c.phase != .greeting or try r.int(u64) != c.nonce) return;
            switch (tell) {
                .challenge => {
                    c.cookie = try r.int(u64);
                    c.greet(stats);
                },
                .refused => c.phase = .refused,
                .welcome => {
                    c.slot = try r.int(u32);
                    c.key = try r.int(u64);
                    c.heard = now;
                    c.phase = .joined;
                },
                else => unreachable,
            }
        },
    }
}

fn readState(c: *Client, r: *protocol.Reader, now: i64, stats: *Stats) error{Truncated}!void {
    _ = try r.int(u16);
    const at = try r.int(u32);
    const part = try r.int(u8);
    const parts = try r.int(u8);
    if (at < c.update.tick) return;
    if (at > c.update.tick) {
        stats.missing += c.update.parts - c.update.got;
        stats.updates += 1;
        c.update = .{ .tick = at, .parts = parts };
        c.last = .{ .tick = at, .at = now };
        if (c.first == null) c.first = c.last;
    }
    c.update.got = @min(c.update.got + 1, parts);
    if (part != 0) return;
    const acked = try r.int(u32);
    if (acked <= c.acked or acked > c.seq) return;
    c.acked = acked;
    stats.reaction.add(if (c.seq - acked < history) now - c.sent[acked % history].at else std.math.maxInt(i64));
}

pub fn startRecording(c: *Client) void {
    c.first = null;
    c.update = .{ .tick = c.update.tick };
}

/// Server ticks per second since recording began, if there were enough updates to tell.
pub fn tickRate(c: *const Client) ?f64 {
    const first = c.first orelse return null;
    if (c.last.at - first.at < std.time.ns_per_s) return null;
    return @as(f64, @floatFromInt(c.last.tick - first.tick)) * std.time.ns_per_s / @as(f64, @floatFromInt(c.last.at - first.at));
}

fn message(c: *Client, kind: u8) void {
    switch (std.enums.fromInt(protocol.Message, kind) orelse return) {
        .room => c.playing = true,
        .died => c.playing = false,
        else => {},
    }
}

/// Follows the reliable stream without storing it. Whatever arrives out of order is left for the server to repeat.
const Inbox = struct {
    have: u32 = 0,
    /// Bytes of the length read so far, and of the message still to come.
    len_bytes: u2 = 0,
    left: u16 = 0,
    starting: bool = false,

    /// Calls `sink.message` with the kind of each message that begins in here.
    fn add(b: *Inbox, at: u32, data: []const u8, sink: anytype) void {
        const old = b.have -% at;
        if (old >= data.len) return;
        var rest = data[old..];
        b.have +%= @intCast(rest.len);
        while (rest.len > 0) {
            if (b.len_bytes < 2) {
                b.left |= @as(u16, rest[0]) << (@as(u4, b.len_bytes) * 8);
                b.len_bytes += 1;
                rest = rest[1..];
                b.starting = true;
            } else {
                if (b.starting and b.left > 0) sink.message(rest[0]);
                b.starting = false;
                const n = @min(b.left, rest.len);
                b.left -= @intCast(n);
                rest = rest[n..];
            }
            if (b.len_bytes == 2 and b.left == 0) b.len_bytes = 0;
        }
    }
};

test "messages are found however the stream is cut, repeated or reordered" {
    const Sink = struct {
        kinds: [8]u8 = undefined,
        len: usize = 0,
        fn message(s: *@This(), kind: u8) void {
            s.kinds[s.len] = kind;
            s.len += 1;
        }
    };
    const stream = [_]u8{ 1, 0, 7, 3, 0, 8, 1, 1, 0, 0, 2, 0, 9, 1 } ++ .{ 44, 1, 5 } ++ @as([299]u8, @splat(1)) ++ .{ 1, 0, 6 };
    for (1..stream.len + 1) |cut| {
        var sink: Sink = .{};
        var inbox: Inbox = .{ .have = 0 };
        var at: usize = 0;
        while (at < stream.len) : (at += cut) {
            const end = @min(stream.len, at + cut);
            if (end < stream.len) inbox.add(@intCast(end), stream[end..], &sink);
            inbox.add(@intCast(at), stream[at..end], &sink);
            inbox.add(0, stream[0..end], &sink);
        }
        try std.testing.expectEqual(stream.len, inbox.have);
        try std.testing.expectEqualSlices(u8, &.{ 7, 8, 9, 5, 6 }, sink.kinds[0..sink.len]);
    }
}

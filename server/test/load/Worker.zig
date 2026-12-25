//! A thread playing for many simulated players. Each sends at its own moment within the tick, as separate machines would.
const std = @import("std");
const sim = @import("sim");
const Client = @import("Client.zig");
const Stats = @import("Stats.zig");
const linux = std.os.linux;

const Worker = @This();

const tick_ns = std.time.ns_per_s / sim.player.ticks_per_second;
const slices = 16;
/// Every so many ticks each player's moment moves by a slice. Otherwise the same few would always meet a busy server.
const drift_ticks = 16;
const max_slices = 1 << 40;
const max_events = 256;

io: std.Io,
epoll: linux.fd_t,
clients: []Client,
/// Set by the main thread. The worker follows and copies the number of the order once it has.
order: std.atomic.Value(u32) = .init(0),
followed: std.atomic.Value(u32) = .init(0),
/// Valid to read or write for the main thread while no order is pending.
action: Action = .{ .play = 0 },
/// Valid for the main thread after `report` was followed.
stats: Stats = .{},
rates: struct { sum: f64 = 0, count: u32 = 0 } = .{},
joined: std.atomic.Value(u32) = .init(0),
refused: std.atomic.Value(u32) = .init(0),
lost: std.atomic.Value(u32) = .init(0),

pub const Action = union(enum) {
    /// Have this many players take part.
    play: usize,
    record,
    report,
    leave,
};

pub fn init(io: std.Io, clients: []Client) !Worker {
    const epoll = try check(linux.epoll_create1(linux.EPOLL.CLOEXEC));
    for (clients, 0..) |*c, i| {
        var event: linux.epoll_event = .{ .events = linux.EPOLL.IN, .data = .{ .u64 = i } };
        _ = try check(linux.epoll_ctl(@intCast(epoll), linux.EPOLL.CTL_ADD, c.fd, &event));
    }
    return .{ .io = io, .epoll = @intCast(epoll), .clients = clients };
}

pub fn check(result: usize) !usize {
    return switch (linux.errno(result)) {
        .SUCCESS => result,
        else => |e| {
            std.log.err("system call failed: {t}", .{e});
            return error.SystemCallFailed;
        },
    };
}

pub fn give(w: *Worker, action: Action) void {
    w.action = action;
    w.order.store(w.order.raw + 1, .release);
}

pub fn done(w: *const Worker) bool {
    return w.followed.load(.acquire) == w.order.raw;
}

fn clock(w: *const Worker) i64 {
    return @intCast(std.Io.Timestamp.now(w.io, .awake).nanoseconds);
}

pub fn run(w: *Worker) void {
    const start = w.clock();
    for (0..max_slices) |i| {
        const due = start + @as(i64, @intCast(i * tick_ns / slices));
        w.receiveUntil(due);
        w.stats.lateness.add(w.clock() - due);
        const order = w.order.load(.acquire);
        if (order != w.followed.raw) {
            const leaving = w.action == .leave;
            w.follow();
            w.followed.store(order, .release);
            if (leaving) return;
        }
        var n = (i + i / slices / drift_ticks) % slices;
        while (n < w.clients.len) : (n += slices) w.clients[n].tick(w.clock(), &w.stats);
        if (i % slices == 0) w.census();
    }
}

fn follow(w: *Worker) void {
    switch (w.action) {
        .play => |count| for (w.clients[0..count]) |*c| {
            if (c.phase == .idle) c.greet(&w.stats);
        },
        .record => {
            w.stats = .{};
            for (w.clients) |*c| c.startRecording();
        },
        .report => {
            w.rates = .{};
            for (w.clients) |*c| {
                const r = c.tickRate() orelse continue;
                w.rates.sum += r;
                w.rates.count += 1;
            }
        },
        .leave => for (w.clients) |*c| c.leave(&w.stats),
    }
}

fn census(w: *Worker) void {
    var counts: std.EnumArray(Client.Phase, u32) = .initFill(0);
    for (w.clients) |*c| counts.getPtr(c.phase).* += 1;
    w.joined.store(counts.get(.joined), .monotonic);
    w.refused.store(counts.get(.refused), .monotonic);
    w.lost.store(counts.get(.lost), .monotonic);
}

/// Handles packets as they come, and always at least once, so a late thread still empties its sockets.
fn receiveUntil(w: *Worker, due: i64) void {
    for (0..1 << 20) |_| {
        const left = @max(0, due - w.clock());
        var fds = [_]linux.pollfd{.{ .fd = w.epoll, .events = linux.POLL.IN, .revents = 0 }};
        var timeout: linux.timespec = .{ .sec = 0, .nsec = @intCast(left) };
        _ = linux.ppoll(&fds, 1, &timeout, null);
        var events: [max_events]linux.epoll_event = undefined;
        const n = linux.epoll_wait(w.epoll, &events, max_events, 0);
        if (linux.errno(n) == .SUCCESS) for (events[0..n]) |e| w.drain(&w.clients[e.data.u64]);
        if (left == 0) return;
    }
}

fn drain(w: *Worker, c: *Client) void {
    var buf: [2048]u8 = undefined;
    for (0..32) |_| {
        const n = linux.recvfrom(c.fd, &buf, buf.len, linux.MSG.DONTWAIT, null, null);
        if (linux.errno(n) != .SUCCESS) return;
        c.receive(buf[0..n], w.clock(), &w.stats);
    }
}

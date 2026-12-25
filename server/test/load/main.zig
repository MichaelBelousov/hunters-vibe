//! Plays against a real server over real sockets, with more and more players, and reports how well it keeps up. Every
//! player is in a world of their own, as they are when they join; `zig build bench` covers crowded rooms.
const std = @import("std");
const builtin = @import("builtin");
const sim = @import("sim");
const Client = @import("Client.zig");
const Stats = @import("Stats.zig");
const Worker = @import("Worker.zig");
const ServerProcess = @import("ServerProcess.zig");
const linux = std.os.linux;
const Io = std.Io;
const net = Io.net;

comptime {
    if (builtin.os.tag != .linux) @compileError("the load test uses epoll and /proc, so it only runs on Linux");
}

const usage =
    \\usage: load [options]
    \\  --players 250,500,1000,2000  how many play at each step, each adding to the last
    \\  --seconds 8                  how long to measure each step
    \\  --threads N                  threads to play from, by default one for every 250 players
    \\  --connect ADDRESS:PORT       test a server that is already running instead of starting one
    \\  --verbose                    show what the started server logs
    \\
;

/// What a step has to manage to pass.
const tick_rate = sim.player.ticks_per_second;
const max_tick_drift = 0.01;
const max_reaction_ms = 50;
const max_loss = 0.001;
/// Beyond this, the numbers say more about this program than about the server.
const max_lateness_ms = 4;

const max_steps = 32;
const max_threads = 64;

const Options = struct {
    steps_buf: [max_steps]usize = .{ 250, 500, 1000, 2000 } ++ @as([max_steps - 4]usize, @splat(0)),
    steps_len: usize = 4,
    seconds: u32 = 8,
    threads: ?usize = null,
    connect: ?net.IpAddress = null,
    verbose: bool = false,
    server: []const u8,

    fn parse(args: []const [:0]const u8) !Options {
        if (args.len < 2) return error.BadArgument;
        var o: Options = .{ .server = args[1] };
        var i: usize = 2;
        while (i < args.len) : (i += 1) {
            if (std.mem.eql(u8, args[i], "--verbose")) {
                o.verbose = true;
                continue;
            }
            if (i + 1 == args.len) return error.BadArgument;
            const name = args[i];
            i += 1;
            if (std.mem.eql(u8, name, "--players")) {
                o.steps_len = 0;
                var parts = std.mem.splitScalar(u8, args[i], ',');
                while (parts.next()) |p| {
                    if (o.steps_len == max_steps) return error.BadArgument;
                    const n = try std.fmt.parseInt(usize, p, 10);
                    if (n <= if (o.steps_len == 0) 0 else o.steps_buf[o.steps_len - 1]) return error.StepsMustGrow;
                    o.steps_buf[o.steps_len] = n;
                    o.steps_len += 1;
                }
            } else if (std.mem.eql(u8, name, "--seconds")) {
                o.seconds = try std.fmt.parseInt(u32, args[i], 10);
                if (o.seconds < 2) return error.AtLeastTwoSeconds;
            } else if (std.mem.eql(u8, name, "--threads")) {
                o.threads = try std.fmt.parseInt(usize, args[i], 10);
                if (o.threads.? == 0 or o.threads.? > max_threads) return error.BadArgument;
            } else if (std.mem.eql(u8, name, "--connect")) {
                o.connect = try net.IpAddress.parseLiteral(args[i]);
            } else return error.BadArgument;
        }
        return o;
    }

    fn steps(o: *const Options) []const usize {
        return o.steps_buf[0..o.steps_len];
    }
};

pub fn main(init: std.process.Init) !u8 {
    const io = init.io;
    const arena = init.arena.allocator();
    const options = Options.parse(try init.minimal.args.toSlice(arena)) catch |err| {
        std.debug.print("{t}\n{s}", .{ err, usage });
        return 2;
    };
    const total = options.steps()[options.steps_len - 1];

    var server: ?ServerProcess = null;
    defer if (server) |*s| s.child.kill(io);
    const address = options.connect orelse address: {
        const port = try freePort(io);
        var buf: [32]u8 = undefined;
        const listen = try std.fmt.bufPrint(&buf, "127.0.0.1:{d}", .{port});
        server = .{ .port = port, .child = try std.process.spawn(io, .{
            .argv = &.{ options.server, listen, "--seed", "1" },
            .stdin = .ignore,
            .stderr = if (options.verbose) .inherit else .ignore,
        }) };
        break :address net.IpAddress{ .ip4 = .loopback(port) };
    };

    try allowSockets(total);
    const clients = try arena.alloc(Client, total);
    for (clients, 0..) |*c, i| c.* = .init(try connect(address), i);

    const cpus = try std.Thread.getCpuCount();
    const count = @min(total, options.threads orelse std.math.clamp(total / 250, 1, @min(max_threads, @max(1, cpus / 2))));
    const workers = try arena.alloc(Worker, count);
    const threads = try arena.alloc(std.Thread, count);
    for (workers, 0..) |*w, i| w.* = try .init(io, clients[share(total, i, count)..share(total, i + 1, count)]);
    for (threads, workers) |*t, *w| t.* = try .spawn(.{}, Worker.run, .{w});
    defer {
        for (workers) |*w| w.give(.leave);
        for (threads) |t| t.join();
    }

    std.debug.print("playing from {d} threads, measuring {d} s a step\n\n{s}", .{ count, options.seconds, header });
    var passed = true;
    for (options.steps()) |players| {
        const result = measure(io, workers, if (server) |*s| s else null, players, options.seconds) catch |err| {
            std.debug.print("{d:>7}  {t}\n", .{ players, err });
            return 1;
        };
        result.print();
        if (result.problem()) |p| {
            std.debug.print("         ^ {s}\n", .{p});
            if (result.joined < players) std.debug.print("           {d} playing, {d} refused, {d} lost\n", .{ result.joined, result.refused, result.lost });
            passed = false;
        }
        if (result.joined == 0) break;
    }
    return @intFromBool(!passed);
}

/// Where the part of `i` out of `n` begins.
fn share(total: usize, i: usize, n: usize) usize {
    return total * i / n;
}

fn freePort(io: Io) !u16 {
    const any: net.IpAddress = .{ .ip4 = .loopback(0) };
    const socket = try any.bind(io, .{ .mode = .dgram, .protocol = .udp });
    defer socket.close(io);
    return socket.address.getPort();
}

fn allowSockets(count: usize) !void {
    var limit = try std.posix.getrlimit(.NOFILE);
    const wanted = count + 256;
    if (limit.cur >= wanted) return;
    if (limit.max < wanted) return error.OpenFileLimitTooLow;
    limit.cur = wanted;
    try std.posix.setrlimit(.NOFILE, limit);
}

fn connect(address: net.IpAddress) !linux.fd_t {
    const kind = linux.SOCK.DGRAM | linux.SOCK.NONBLOCK | linux.SOCK.CLOEXEC;
    switch (address) {
        .ip4 => |a| {
            const fd: linux.fd_t = @intCast(try Worker.check(linux.socket(linux.AF.INET, kind, 0)));
            const to: linux.sockaddr.in = .{ .port = std.mem.nativeToBig(u16, a.port), .addr = @bitCast(a.bytes) };
            _ = try Worker.check(linux.connect(fd, &to, @sizeOf(@TypeOf(to))));
            return fd;
        },
        .ip6 => |a| {
            const fd: linux.fd_t = @intCast(try Worker.check(linux.socket(linux.AF.INET6, kind, 0)));
            const to: linux.sockaddr.in6 = .{ .port = std.mem.nativeToBig(u16, a.port), .flowinfo = 0, .addr = a.bytes, .scope_id = 0 };
            _ = try Worker.check(linux.connect(fd, &to, @sizeOf(@TypeOf(to))));
            return fd;
        },
    }
}

const Result = struct {
    players: usize,
    joined: usize,
    refused: usize,
    lost: usize,
    join_seconds: f64,
    seconds: f64,
    tick_rate: f64,
    stats: *const Stats,
    server: ?struct { before: ServerProcess.Usage, after: ServerProcess.Usage },

    fn loss(r: *const Result) f64 {
        return ratio(r.stats.missing, r.stats.down.packets + r.stats.missing);
    }

    fn dropped(r: *const Result) f64 {
        const s = r.server orelse return 0;
        return ratio(s.after.dropped - s.before.dropped, r.stats.up.packets);
    }

    /// The first thing that is not good enough.
    fn problem(r: *const Result) ?[]const u8 {
        if (r.refused > 0) return "FAILED: the server refused players: it is full or speaks another version";
        if (r.lost > 0) return "FAILED: players lost their connection";
        if (r.joined < r.players) return "FAILED: not everyone could join";
        if (r.stats.garbled > 0) return "FAILED: packets that make no sense";
        if (r.stats.lateness.percentile(99) > max_lateness_ms) return "UNRELIABLE: this program could not keep up, try more --threads or another machine";
        if (r.stats.unsent > 0) return "UNRELIABLE: this machine could not send everything";
        if (r.tick_rate < tick_rate * (1 - max_tick_drift)) return "FAILED: the server ticks too slowly";
        if (r.tick_rate > tick_rate * (1 + max_tick_drift)) return "FAILED: the server ticks too fast, so the game runs fast";
        if (r.dropped() > max_loss) return "FAILED: the server reads its socket too slowly";
        if (r.loss() > max_loss) return "FAILED: updates got lost";
        if (r.stats.reaction.percentile(99) > max_reaction_ms) return "FAILED: the server reacts too slowly";
        return null;
    }

    fn print(r: *const Result) void {
        const s = r.stats;
        const each = @as(f64, @floatFromInt(@max(1, r.joined))) * r.seconds;
        const longest = @as(f64, @floatFromInt(@min(s.reaction.max, std.time.ns_per_s))) / std.time.ns_per_ms;
        std.debug.print("{d:>7} {d:>6.1} s {d:>7.1} {d:>7.1} {d:>6.1} {d:>6.1} {d:>9.1} {d:>6.1} {d:>6.1} {d:>7.2}%", .{
            r.players,                         r.join_seconds,                    r.tick_rate,
            s.reaction.percentile(50),         s.reaction.percentile(99),         longest,
            float(s.updates) / each,           float(s.down.bytes) / each / 1000, float(s.up.bytes) / each / 1000,
            100 * @max(r.loss(), r.dropped()),
        });
        if (r.server) |u| {
            const user = (u.after.user - u.before.user) / r.seconds;
            const kernel = (u.after.kernel - u.before.kernel) / r.seconds;
            std.debug.print(" {d:>6.0}% {d:>6.0}% {d:>6}", .{ 100 * user, 100 * kernel, u.after.resident_bytes >> 20 });
        }
        std.debug.print("\n", .{});
    }
};

const header =
    \\                   server  reaction in ms        updates  KB/s a player          server CPU      server
    \\players  joining  ticks/s     p50    p99    max /s player   down     up    loss    game  kernel    MiB
    \\
;

fn float(n: u64) f64 {
    return @floatFromInt(n);
}

fn ratio(a: u64, b: u64) f64 {
    return if (b == 0) 0 else float(a) / float(b);
}

fn sleep(io: Io, ms: i64) !void {
    try io.sleep(.fromMilliseconds(ms), .awake);
}

fn sum(workers: []Worker, comptime field: []const u8) usize {
    var n: usize = 0;
    for (workers) |*w| n += @field(w, field).load(.monotonic);
    return n;
}

fn order(io: Io, workers: []Worker, action: Worker.Action) !void {
    for (workers) |*w| w.give(action);
    for (0..30_000) |_| {
        for (workers) |*w| {
            if (!w.done()) break;
        } else return;
        try sleep(io, 1);
    }
    return error.WorkerStuck;
}

var merged: Stats = .{};

fn measure(io: Io, workers: []Worker, server: ?*const ServerProcess, players: usize, seconds: u32) !Result {
    const asked: Io.Timestamp = .now(io, .awake);
    for (workers, 0..) |*w, i| w.give(.{ .play = share(players, i + 1, workers.len) - share(players, i, workers.len) });
    // The server lets one in per tick, so twice that long and then some.
    const patience_ms = 5000 + players * 2 * 1000 / tick_rate;
    for (0..patience_ms / 5) |_| {
        if (sum(workers, "joined") + sum(workers, "refused") + sum(workers, "lost") >= players) break;
        try sleep(io, 5);
    }
    const joining = asked.durationTo(.now(io, .awake));
    // Lets the last ones receive their world.
    try sleep(io, 1000);

    const before = if (server) |s| try s.usage(io) else null;
    const from: Io.Timestamp = .now(io, .awake);
    try order(io, workers, .record);
    try sleep(io, @as(i64, seconds) * 1000);
    try order(io, workers, .report);
    const measured = from.durationTo(.now(io, .awake));
    const after = if (server) |s| try s.usage(io) else null;

    merged = .{};
    var rates: f64 = 0;
    var rated: u32 = 0;
    for (workers) |*w| {
        merged.merge(&w.stats);
        rates += w.rates.sum;
        rated += w.rates.count;
    }
    return .{
        .players = players,
        .joined = sum(workers, "joined"),
        .refused = sum(workers, "refused"),
        .lost = sum(workers, "lost"),
        .join_seconds = float(@intCast(joining.nanoseconds)) / std.time.ns_per_s,
        .seconds = float(@intCast(measured.nanoseconds)) / std.time.ns_per_s,
        .tick_rate = if (rated == 0) 0 else rates / @as(f64, @floatFromInt(rated)),
        .stats = &merged,
        .server = if (server != null) .{ .before = before.?, .after = after.? } else null,
    };
}

test {
    _ = Client;
    _ = Stats;
}

test "options" {
    const o = try Options.parse(&.{ "load", "server", "--players", "10,20", "--seconds", "3", "--connect", "127.0.0.1:5" });
    try std.testing.expectEqualSlices(usize, &.{ 10, 20 }, o.steps());
    try std.testing.expectEqual(3, o.seconds);
    try std.testing.expectEqual(5, o.connect.?.getPort());
    try std.testing.expectError(error.StepsMustGrow, Options.parse(&.{ "load", "server", "--players", "20,10" }));
    try std.testing.expectError(error.BadArgument, Options.parse(&.{ "load", "server", "--players" }));
}

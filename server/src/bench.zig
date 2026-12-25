//! Cost of a server tick on one core with everyone shooting at everything, without the kernel's share of sending and
//! receiving. Once with each player alone in a world of their own, and once with each match crowded into one room.
const std = @import("std");
const sim = @import("sim");
const Server = @import("Server.zig");
const protocol = @import("protocol.zig");
const Match = Server.Match;

const players = 1024;
const ticks = 900;
/// Fresh weapons this often, so fights never settle into sidearms.
const rearm_ticks = 300;

const Counter = struct {
    cookie: [players]u64 = @splat(0),
    key: [players]u64 = @splat(0),
    have: [players]u32 = @splat(0),
    packets: u64 = 0,
    bytes: u64 = 0,
    largest_burst: u64 = 0,

    pub fn send(c: *Counter, to: std.Io.net.IpAddress, data: []const u8) void {
        const i = to.ip4.port;
        switch (@as(protocol.Tell, @fromBackingInt(@intCast(data[0])))) {
            .challenge => c.cookie[i] = std.mem.readInt(u64, data[9..17], .little),
            .welcome => c.key[i] = std.mem.readInt(u64, data[13..21], .little),
            .stream => c.have[i] = std.mem.readInt(u32, data[1..5], .little) +% @as(u32, @intCast(data.len - 5)),
            else => {},
        }
        c.packets += 1;
        c.bytes += data.len;
    }
};

pub fn main(init: std.process.Init) !void {
    for ([_]bool{ false, true }) |crowded| try measure(init, crowded);
}

fn residentKb(io: std.Io) !usize {
    var buf: [256]u8 = undefined;
    const text = try std.Io.Dir.cwd().readFile(io, "/proc/self/statm", &buf);
    var parts = std.mem.tokenizeScalar(u8, text, ' ');
    _ = parts.next();
    return try std.fmt.parseInt(usize, parts.next().?, 10) * 4;
}

fn measure(init: std.process.Init, crowded: bool) !void {
    const gpa = std.heap.smp_allocator;
    var prng: std.Random.DefaultPrng = .init(1);
    const random = prng.random();
    const before = try residentKb(init.io);
    var server: Server = try .init(gpa, .{ .capacity = players }, random);
    defer server.deinit();
    const out = try gpa.create(Counter);
    defer gpa.destroy(out);
    out.* = .{};

    const j0: std.Io.Timestamp = .now(init.io, .awake);
    for (0..players) |i| for (0..2) |_| {
        var hello: [protocol.hello_size]u8 = @splat(0);
        var w: protocol.Writer = .{ .buf = &hello };
        w.tag(protocol.Ask.hello);
        w.int(u16, protocol.version);
        w.int(u64, i);
        w.int(u64, out.cookie[i]);
        server.receive(addressOf(i), &hello, out);
        server.tools.may_make_world = true;
    };
    const joining = j0.durationTo(.now(init.io, .awake)).nanoseconds;
    if (server.online() != players) return error.NotEveryoneJoined;
    out.packets = 0;
    out.bytes = 0;

    const Hands = struct { buttons: u16 = 0, aim: u16 = 0 };
    const held = try gpa.alloc(Hands, players);
    defer gpa.free(held);
    @memset(held, .{});
    var worst: i96 = 0;
    var receiving: i96 = 0;
    var ticking: i96 = 0;
    var lives: usize = 0;
    for (1..ticks + 1) |seq| {
        for (0..players) |slot| {
            const m = server.matchOf(@intCast(slot));
            const s = server.seatOf(@intCast(slot));
            if (s.room == null) continue;
            const land = m.lands.items[0];
            if (crowded and s.land != land) _ = m.place(s, land, 0, null);
            if (seq % rearm_ticks != 1) continue;
            const e = m.entOf(s).?;
            for (0..3) |_| m.roomOf(s).?.conjure(e, .weapon, random.intRangeLessThan(u8, 1, sim.defs.count(sim.defs.WeaponType)));
        }
        const t0: std.Io.Timestamp = .now(init.io, .awake);
        for (held, 0..) |*b, slot| {
            if (random.uintLessThan(u8, 12) == 0) {
                const fire: sim.Buttons = .{ .fire_l = random.boolean(), .fire_r = random.uintLessThan(u8, 3) == 0 };
                b.* = .{ .buttons = random.int(u5) | @as(u16, @bitCast(fire)), .aim = random.int(u16) };
            }
            var buf: [64]u8 = undefined;
            var w: protocol.Writer = .{ .buf = &buf };
            w.tag(protocol.Ask.input);
            w.int(u32, @intCast(slot));
            w.int(u64, out.key[slot]);
            w.int(u32, out.have[slot]);
            w.int(u8, 1);
            w.int(u32, @intCast(seq));
            w.int(u16, b.buttons);
            w.int(u16, b.aim);
            server.receive(addressOf(slot), w.written(), out);
        }
        const t1: std.Io.Timestamp = .now(init.io, .awake);
        server.tick(out);
        const t2: std.Io.Timestamp = .now(init.io, .awake);
        receiving += t0.durationTo(t1).nanoseconds;
        ticking += t1.durationTo(t2).nanoseconds;
        worst = @max(worst, t1.durationTo(t2).nanoseconds);
    }
    if (server.online() != players) return error.SomeoneGotLost;
    for (server.matches) |m| lives += m.?.lives;
    const n: f64 = players * ticks;
    const seconds = ticks / 60;
    std.debug.print("{d} players, {s}, {d} ticks, {d} deaths\n", .{ players, if (crowded) "16 to a room" else "each in their own world", ticks, lives - players });
    std.debug.print("  tick:    {d:.0} ns per player, receiving {d:.0} ns, worst tick {d:.1} ms\n", .{ @as(f64, @floatFromInt(ticking)) / n, @as(f64, @floatFromInt(receiving)) / n, @as(f64, @floatFromInt(worst)) / 1e6 });
    std.debug.print("  one core at 60 Hz: {d:.0} players\n", .{1e9 / 60.0 / (@as(f64, @floatFromInt(ticking + receiving)) / n)});
    std.debug.print("  sent:    {d:.1} packets and {d} bytes per player and second\n", .{ @as(f64, @floatFromInt(out.packets)) / players / seconds, out.bytes / players / seconds });
    std.debug.print("  joining: {d} us per player\n", .{@divTrunc(joining, players * 1000)});
    std.debug.print("  memory:  {d} KiB per player\n", .{(try residentKb(init.io) -| before) / players});
}

fn addressOf(i: usize) std.Io.net.IpAddress {
    return .{ .ip4 = .loopback(@intCast(i)) };
}

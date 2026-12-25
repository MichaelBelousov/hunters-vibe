//! Cost of a server tick on one core in rooms full of people shooting at everything, without the kernel's share of sending and receiving.
const std = @import("std");
const sim = @import("sim");
const Server = @import("Server.zig");
const protocol = @import("protocol.zig");

const players = 8192;
const ticks = 900;
/// Fresh weapons this often, so fights never settle into sidearms.
const rearm_ticks = 300;

const Counter = struct {
    key: [players]u64 = undefined,
    packets: u64 = 0,
    bytes: u64 = 0,

    pub fn send(c: *Counter, _: std.Io.net.IpAddress, data: []const u8) void {
        if (data[0] == @backingInt(protocol.Tell.welcome))
            c.key[std.mem.readInt(u32, data[1..5], .little)] = std.mem.readInt(u64, data[5..13], .little);
        c.packets += 1;
        c.bytes += data.len;
    }
};

pub fn main(init: std.process.Init) !void {
    var prng: std.Random.DefaultPrng = .init(1);
    const random = prng.random();
    var server: Server = try .init(init.gpa, players, random);
    defer server.deinit();
    const out = try init.gpa.create(Counter);
    defer init.gpa.destroy(out);
    out.* = .{};

    const from: std.Io.net.IpAddress = .{ .ip4 = .loopback(1) };
    var hello: [protocol.hello_size]u8 = @splat(0);
    hello[1] = protocol.version;
    for (0..players) |_| server.receive(from, &hello, out);
    out.packets = 0;
    out.bytes = 0;

    const Hands = struct { buttons: u16 = 0, aim: u16 = 0 };
    const held = try init.gpa.alloc(Hands, players);
    defer init.gpa.free(held);
    @memset(held, .{});
    var worst: i96 = 0;
    var ents: usize = 0;
    var deaths: usize = 0;
    var receiving: i96 = 0;
    var ticking: i96 = 0;
    for (1..ticks + 1) |seq| {
        if (seq % rearm_ticks == 1) for (server.players, 0..) |*p, slot| {
            const room = &server.rooms[slot / Server.room_seats].?;
            const e = room.playerById(p.life) orelse continue;
            for (0..3) |_| room.conjure(e, .weapon, random.intRangeLessThan(u8, 1, sim.defs.count(sim.defs.WeaponType)));
        };
        const t0: std.Io.Timestamp = .now(init.io, .awake);
        for (held, out.key, 0..) |*b, key, slot| {
            if (random.uintLessThan(u8, 12) == 0) {
                const fire: sim.Buttons = .{ .fire_l = random.boolean(), .fire_r = random.uintLessThan(u8, 3) == 0 };
                b.* = .{ .buttons = random.int(u5) | @as(u16, @bitCast(fire)), .aim = random.int(u16) };
            }
            var w: protocol.Writer = .{};
            w.int(u8, @backingInt(protocol.Ask.input));
            w.int(u32, @intCast(slot));
            w.int(u64, key);
            w.int(u8, 1);
            w.int(u32, @intCast(seq));
            w.int(u16, b.buttons);
            w.int(u16, b.aim);
            server.receive(from, w.written(), out);
        }
        const t1: std.Io.Timestamp = .now(init.io, .awake);
        server.tick(out);
        const t2: std.Io.Timestamp = .now(init.io, .awake);
        receiving += t0.durationTo(t1).nanoseconds;
        ticking += t1.durationTo(t2).nanoseconds;
        worst = @max(worst, t1.durationTo(t2).nanoseconds);
        for (server.rooms) |*room| ents += room.*.?.ents().len;
        for (server.players) |*p| deaths += @intFromBool(p.life == 0 and p.respawn_in + 1 == Server.respawn_ticks);
    }
    for (server.players) |p| {
        if (p.ack != ticks) return error.InputNotSimulated;
    }
    const n: f64 = players * ticks;
    std.debug.print("{d} players in rooms of {d}, {d} ticks\n", .{ players, Server.room_seats, ticks });
    std.debug.print("tick:    {d:.0} ns per player\n", .{@as(f64, @floatFromInt(ticking)) / n});
    std.debug.print("rooms:   {d:.0} entities each on average, {d} KiB each, {d} deaths\n", .{ @as(f64, @floatFromInt(ents)) / n * Server.room_seats, @sizeOf(sim.Room) / 1024, deaths });
    std.debug.print("worst:   {d:.0} ns per player in one tick\n", .{@as(f64, @floatFromInt(worst)) / players});
    std.debug.print("one core at 60 Hz: {d:.0} players\n", .{1e9 / 60.0 / (@as(f64, @floatFromInt(ticking + receiving)) / n)});
    std.debug.print("receive: {d:.0} ns per packet, including making it\n", .{@as(f64, @floatFromInt(receiving)) / n});
    std.debug.print("sent:    {d} packets, {d} bytes each\n", .{ out.packets, out.bytes / @max(1, out.packets) });
}

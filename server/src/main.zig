const std = @import("std");
const builtin = @import("builtin");
const sim = @import("sim");
const Server = @import("Server.zig");
const Udp = @import("Udp.zig");
const Records = @import("Records.zig");
const Io = std.Io;
const net = Io.net;

comptime {
    if (builtin.os.tag != .linux) @compileError("the dedicated server needs io_uring; elsewhere, host from the game");
}

const capacity = 4096;
const tick_ns = std.time.ns_per_s / sim.player.ticks_per_second;
/// After a stall longer than this, the game carries on from there instead of rushing through what it missed.
const max_behind_ns = std.time.ns_per_s / 4;
const max_ticks = 1 << 40;

pub fn main(init: std.process.Init) !void {
    const io = init.io;
    const args = try init.minimal.args.toSlice(init.arena.allocator());
    var address: net.IpAddress = .{ .ip4 = .unspecified(27015) };
    var source: std.Random.IoSource = .{ .io = io };
    var cfg: Server.Config = .{ .capacity = capacity, .match = .{ .seed = source.interface().int(u64) } };
    var scores: [:0]const u8 = "players.db";
    var i: usize = 1;
    while (i < args.len) : (i += 1) {
        if (std.mem.eql(u8, args[i], "--cheats")) {
            cfg.match.cheats = true;
        } else if (std.mem.eql(u8, args[i], "--seed") and i + 1 < args.len) {
            i += 1;
            cfg.match.seed = try std.fmt.parseInt(u64, args[i], 10);
        } else if (std.mem.eql(u8, args[i], "--players") and i + 1 < args.len) {
            i += 1;
            scores = args[i];
        } else address = net.IpAddress.parseLiteral(args[i]) catch {
            std.log.err("usage: bounty-server [address:port] [--seed number] [--cheats] [--players file.db]", .{});
            return error.BadArgument;
        };
    }

    const socket = try address.bind(io, .{ .mode = .dgram, .protocol = .udp });
    defer socket.close(io);
    const udp = Udp.create(std.heap.smp_allocator, socket.handle) catch |err| {
        std.log.err("cannot use io_uring, which needs a recent Linux and may be forbidden in containers: {t}", .{err});
        return err;
    };
    defer udp.destroy();
    var server: Server = try .init(std.heap.smp_allocator, cfg, source.interface());
    defer server.deinit();
    var why: [256]u8 = undefined;
    server.tools.records = Records.open(scores, source.interface(), &why) catch |err| {
        std.log.err("cannot keep scores in {s}: {s}", .{ scores, std.mem.sliceTo(&why, 0) });
        return err;
    };
    std.log.info("listening on {f}", .{socket.address});

    var next = Io.Timestamp.now(io, .awake).nanoseconds;
    var players: usize = 0;
    for (0..max_ticks) |_| {
        next = @max(next + tick_ns, Io.Timestamp.now(io, .awake).nanoseconds - max_behind_ns);
        try udp.receiveUntil(next, &server);
        server.tick(udp);
        udp.flush();
        var lines = std.mem.tokenizeScalar(u8, server.tools.log.take(), '\n');
        while (lines.next()) |line| std.log.info("{s}", .{line});
        if (server.online() != players) {
            players = server.online();
            std.log.info("{d} online", .{players});
        }
    }
}

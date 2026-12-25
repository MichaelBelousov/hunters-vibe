const std = @import("std");
const sim = @import("sim");
const Server = @import("Server.zig");
const protocol = @import("protocol.zig");
const Io = std.Io;
const net = Io.net;

const capacity = 4096;
const tick_ns = std.time.ns_per_s / sim.player.ticks_per_second;
/// Bounds the work between two ticks, so a flood cannot stall the game.
const max_batches = 256;
const batch = 64;
const max_ticks = 1 << 40;

const Udp = struct {
    socket: net.Socket,
    io: Io,

    /// Updates are latest-wins, so one that cannot be sent is lost like any other datagram.
    pub fn send(u: *const Udp, to: net.IpAddress, data: []const u8) void {
        u.socket.send(u.io, &to, data) catch {};
    }
};

pub fn main(init: std.process.Init) !void {
    const io = init.io;
    const args = try init.minimal.args.toSlice(init.arena.allocator());
    var address: net.IpAddress = .{ .ip4 = .unspecified(27015) };
    var source: std.Random.IoSource = .{ .io = io };
    var cfg: Server.Config = .{ .capacity = capacity, .match = .{ .seed = source.interface().int(u64) } };
    var i: usize = 1;
    while (i < args.len) : (i += 1) {
        if (std.mem.eql(u8, args[i], "--cheats")) {
            cfg.match.cheats = true;
        } else if (std.mem.eql(u8, args[i], "--seed") and i + 1 < args.len) {
            i += 1;
            cfg.match.seed = try std.fmt.parseInt(u64, args[i], 10);
        } else address = net.IpAddress.parseLiteral(args[i]) catch {
            std.log.err("usage: bounty-server [address:port] [--seed number] [--cheats]", .{});
            return error.BadArgument;
        };
    }

    const udp: Udp = .{ .socket = try address.bind(io, .{ .mode = .dgram, .protocol = .udp }), .io = io };
    defer udp.socket.close(io);
    var server: Server = try .init(std.heap.smp_allocator, cfg, source.interface());
    defer server.deinit();
    std.log.info("listening on {f}", .{udp.socket.address});

    var data: [batch * protocol.max_packet]u8 = undefined;
    var messages: [batch]net.IncomingMessage = undefined;
    var next: Io.Clock.Timestamp = .now(io, .awake);
    var players: usize = 0;
    for (0..max_ticks) |_| {
        next = next.addDuration(.{ .raw = .fromNanoseconds(tick_ns), .clock = .awake });
        for (0..max_batches) |_| {
            @memset(&messages, .init);
            const err, const count = udp.socket.receiveManyTimeout(io, &messages, &data, .{}, .{ .deadline = next });
            for (messages[0..count]) |m| server.receive(m.from, m.data, &udp);
            if (err) |e| switch (e) {
                error.Timeout => break,
                else => return e,
            };
        }
        server.tick(&udp);
        var lines = std.mem.tokenizeScalar(u8, server.tools.log.take(), '\n');
        while (lines.next()) |line| std.log.info("{s}", .{line});
        if (server.online() != players) {
            players = server.online();
            std.log.info("{d} online", .{players});
        }
    }
}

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
    const address: net.IpAddress = if (args.len > 1) try .parseLiteral(args[1]) else .{ .ip4 = .loopback(27016) };

    const udp: Udp = .{ .socket = try address.bind(io, .{ .mode = .dgram, .protocol = .udp }), .io = io };
    defer udp.socket.close(io);
    var source: std.Random.IoSource = .{ .io = io };
    var server: Server = try .init(init.gpa, capacity, source.interface());
    defer server.deinit(init.gpa);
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
        if (server.online() != players) {
            players = server.online();
            std.log.info("{d} online", .{players});
        }
    }
}

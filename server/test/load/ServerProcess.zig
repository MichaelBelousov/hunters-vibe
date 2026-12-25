//! The server under test, as the kernel sees it.
const std = @import("std");
const Io = std.Io;

const ServerProcess = @This();

child: std.process.Child,
port: u16,

pub const Usage = struct {
    /// Processor time in the server's own code and in the kernel on its behalf, in seconds.
    user: f64,
    kernel: f64,
    resident_bytes: u64,
    /// Datagrams thrown away because the server did not read them in time.
    dropped: u64,
};

/// Fails if the server is no longer running.
pub fn usage(s: *const ServerProcess, io: Io) !Usage {
    var path_buf: [64]u8 = undefined;
    var buf: [2048]u8 = undefined;
    const stat = try Io.Dir.cwd().readFile(io, try std.fmt.bufPrint(&path_buf, "/proc/{d}/stat", .{s.child.id.?}), &buf);
    // The name in parentheses may contain spaces.
    var fields = std.mem.tokenizeScalar(u8, stat[std.mem.lastIndexOfScalar(u8, stat, ')').? + 1 ..], ' ');
    if (std.mem.eql(u8, fields.next().?, "Z")) return error.ServerDied;
    for (0..10) |_| _ = fields.next();
    const per_second = 100;
    const user = try std.fmt.parseFloat(f64, fields.next().?) / per_second;
    const kernel = try std.fmt.parseFloat(f64, fields.next().?) / per_second;
    for (0..8) |_| _ = fields.next();
    const pages = try std.fmt.parseInt(u64, fields.next().?, 10);
    return .{ .user = user, .kernel = kernel, .resident_bytes = pages * std.heap.pageSize(), .dropped = try s.drops(io) };
}

fn drops(s: *const ServerProcess, io: Io) !u64 {
    const file = try Io.Dir.cwd().openFile(io, "/proc/net/udp", .{});
    defer file.close(io);
    var buf: [4096]u8 = undefined;
    var reader = file.reader(io, &buf);
    var local_buf: [16]u8 = undefined;
    const local = try std.fmt.bufPrint(&local_buf, "0100007F:{X:0>4}", .{s.port});
    for (0..1 << 20) |_| {
        const line = try reader.interface.takeDelimiter('\n') orelse break;
        var fields = std.mem.tokenizeScalar(u8, line, ' ');
        _ = fields.next();
        if (!std.mem.eql(u8, fields.next() orelse continue, local)) continue;
        var last: []const u8 = "0";
        while (fields.next()) |f| last = f;
        return std.fmt.parseInt(u64, last, 10);
    }
    return error.SocketNotFound;
}

//! The far end of a crowded room: a socket for every player, which sends input each tick and counts what comes back.
const std = @import("std");
const linux = std.os.linux;
const Address = std.Io.net.IpAddress;

const Audience = @This();

/// An input packet as the game sends it, with the last four inputs.
pub const input_size = 1 + 4 + 8 + 4 + 1 + 4 * 8;
const max_events = 256;
const max_rounds = 1 << 40;

epoll: linux.fd_t,
fds: []linux.fd_t,
/// Counts up as the room ticks. The top bit means the show is over.
tick: *const std.atomic.Value(u32),
packets: std.atomic.Value(u64) = .init(0),
failure: ?linux.E = null,

pub const over = 1 << 31;

/// Opens one socket for each of `addresses` and fills in where it is.
pub fn init(server: Address, fds: []linux.fd_t, addresses: []Address, tick: *const std.atomic.Value(u32)) !Audience {
    const epoll: linux.fd_t = @intCast(try check(linux.epoll_create1(linux.EPOLL.CLOEXEC)));
    var opened: usize = 0;
    errdefer {
        for (fds[0..opened]) |fd| _ = linux.close(fd);
        _ = linux.close(epoll);
    }
    const to: linux.sockaddr.in = .{ .port = std.mem.nativeToBig(u16, server.ip4.port), .addr = @bitCast(server.ip4.bytes) };
    for (fds, addresses) |*fd, *a| {
        fd.* = @intCast(try check(linux.socket(linux.AF.INET, linux.SOCK.DGRAM | linux.SOCK.NONBLOCK | linux.SOCK.CLOEXEC, 0)));
        opened += 1;
        _ = try check(linux.connect(fd.*, &to, @sizeOf(@TypeOf(to))));
        var mine: linux.sockaddr.in = undefined;
        var len: linux.socklen_t = @sizeOf(@TypeOf(mine));
        _ = try check(linux.getsockname(fd.*, @ptrCast(&mine), &len));
        a.* = .{ .ip4 = .{ .bytes = @bitCast(mine.addr), .port = std.mem.bigToNative(u16, mine.port) } };
        var event: linux.epoll_event = .{ .events = linux.EPOLL.IN, .data = .{ .fd = fd.* } };
        _ = try check(linux.epoll_ctl(epoll, linux.EPOLL.CTL_ADD, fd.*, &event));
    }
    return .{ .epoll = epoll, .fds = fds, .tick = tick };
}

pub fn deinit(a: *Audience) void {
    for (a.fds) |fd| _ = linux.close(fd);
    _ = linux.close(a.epoll);
}

pub fn run(a: *Audience) void {
    const input: [input_size]u8 = @splat(0);
    var seen = a.tick.load(.acquire);
    for (0..max_rounds) |_| {
        var events: [max_events]linux.epoll_event = undefined;
        const n = linux.epoll_wait(a.epoll, &events, max_events, 1);
        if (linux.errno(n) == .SUCCESS) for (events[0..n]) |e| a.drain(e.data.fd);
        const now = a.tick.load(.acquire);
        if (now & over != 0) return;
        if (now == seen) continue;
        for (seen..now) |_| for (a.fds) |fd| {
            const sent = linux.errno(linux.sendto(fd, &input, input.len, linux.MSG.NOSIGNAL, null, 0));
            if (sent != .SUCCESS) a.failure = sent;
        };
        seen = now;
    }
}

fn drain(a: *Audience, fd: linux.fd_t) void {
    var buf: [2048]u8 = undefined;
    for (0..128) |_| {
        if (linux.errno(linux.recvfrom(fd, &buf, buf.len, linux.MSG.DONTWAIT, null, null)) != .SUCCESS) return;
        _ = a.packets.fetchAdd(1, .monotonic);
    }
}

fn check(result: usize) !usize {
    return switch (linux.errno(result)) {
        .SUCCESS => result,
        else => |e| {
            std.log.err("system call failed: {t}", .{e});
            return error.SystemCallFailed;
        },
    };
}

//! Plain system calls, for programs with thousands of sockets.
const std = @import("std");
const linux = std.os.linux;
const Address = std.Io.net.IpAddress;

pub fn check(result: usize) !usize {
    return switch (linux.errno(result)) {
        .SUCCESS => result,
        else => |e| {
            std.log.err("system call failed: {t}", .{e});
            return error.SystemCallFailed;
        },
    };
}

/// Opens a UDP socket that only talks to `address`.
pub fn connect(address: Address) !linux.fd_t {
    const family: u32 = if (address == .ip4) linux.AF.INET else linux.AF.INET6;
    const fd: linux.fd_t = @intCast(try check(linux.socket(family, linux.SOCK.DGRAM | linux.SOCK.NONBLOCK | linux.SOCK.CLOEXEC, 0)));
    errdefer _ = linux.close(fd);
    _ = try check(switch (address) {
        .ip4 => |a| linux.connect(fd, &linux.sockaddr.in{ .port = std.mem.nativeToBig(u16, a.port), .addr = @bitCast(a.bytes) }, @sizeOf(linux.sockaddr.in)),
        .ip6 => |a| linux.connect(fd, &linux.sockaddr.in6{ .port = std.mem.nativeToBig(u16, a.port), .flowinfo = 0, .addr = a.bytes, .scope_id = 0 }, @sizeOf(linux.sockaddr.in6)),
    });
    return fd;
}

/// An epoll that names each socket by its place in the list.
pub fn watch(fds: anytype) !linux.fd_t {
    const epoll: linux.fd_t = @intCast(try check(linux.epoll_create1(linux.EPOLL.CLOEXEC)));
    errdefer _ = linux.close(epoll);
    for (fds, 0..) |s, i| {
        var event: linux.epoll_event = .{ .events = linux.EPOLL.IN, .data = .{ .u64 = i } };
        _ = try check(linux.epoll_ctl(epoll, linux.EPOLL.CTL_ADD, if (@TypeOf(s) == linux.fd_t) s else s.fd, &event));
    }
    return epoll;
}

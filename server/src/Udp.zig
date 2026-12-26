//! A UDP socket on io_uring, for one thread. The kernel moves datagrams out of the socket into buffers of ours whenever
//! they come, also during a long tick, and sends go out in batches.
const std = @import("std");
pub const protocol = @import("protocol.zig");
const linux = std.os.linux;
const IoUring = linux.IoUring;
const Address = std.Io.net.IpAddress;

const Udp = @This();

/// Datagrams that can wait to be read. At 4096 players that is more than a tenth of a second of input.
const buffer_count = 1 << 15;
/// Anything longer than the longest valid request is dropped.
const buffer_size = std.mem.alignForward(usize, @sizeOf(linux.io_uring_recvmsg_out) + @sizeOf(linux.sockaddr.in6) + protocol.max_ask, 64);
const buffer_mask = IoUring.buf_ring_mask(buffer_count);
/// Datagrams that can wait for the network card. Any more are lost, like any other datagram may be.
const slot_count = 1 << 12;
const send_batch = 64;
/// Asked of the socket. The system caps it.
const socket_buffer: c_int = 8 << 20;
const max_rounds = 1 << 16;

const Slot = struct {
    to: union { ip4: linux.sockaddr.in, ip6: linux.sockaddr.in6 },
    data: [protocol.max_packet]u8,
};

gpa: std.mem.Allocator,
fd: linux.fd_t,
/// Apart from sending, whose completions are wanted in the middle of a tick.
incoming: IoUring,
outgoing: IoUring,
ring: *align(std.heap.page_size_min) linux.io_uring_buf_ring,
buffers: []u8,
/// Only its lengths matter: how much of each buffer is for the address.
shape: linux.msghdr,
armed: bool = false,
slots: []Slot,
free: []u16,
free_len: usize = slot_count,
queued: usize = 0,
/// Whether the first failure to send was reported.
complained: bool = false,

/// Takes over the socket's traffic, but leaves closing it to the caller. Must be used from the calling thread only.
pub fn create(gpa: std.mem.Allocator, fd: linux.fd_t) !*Udp {
    for ([_]u32{ std.posix.SO.RCVBUF, std.posix.SO.SNDBUF }) |option| {
        try std.posix.setsockopt(fd, std.posix.SOL.SOCKET, option, std.mem.asBytes(&socket_buffer));
    }
    const u = try gpa.create(Udp);
    errdefer gpa.destroy(u);

    var in = std.mem.zeroInit(linux.io_uring_params, .{
        .flags = linux.IORING_SETUP_CQSIZE | linux.IORING_SETUP_SINGLE_ISSUER | linux.IORING_SETUP_COOP_TASKRUN,
        .cq_entries = 2 * buffer_count,
    });
    var incoming: IoUring = try .init_params(8, &in);
    errdefer incoming.deinit();
    var out = std.mem.zeroInit(linux.io_uring_params, .{
        .flags = linux.IORING_SETUP_CQSIZE | linux.IORING_SETUP_SINGLE_ISSUER | linux.IORING_SETUP_DEFER_TASKRUN | linux.IORING_SETUP_SUBMIT_ALL,
        .cq_entries = 2 * slot_count,
    });
    var outgoing: IoUring = try .init_params(send_batch, &out);
    errdefer outgoing.deinit();

    const buffers = try gpa.alloc(u8, buffer_count * buffer_size);
    errdefer gpa.free(buffers);
    const slots = try gpa.alloc(Slot, slot_count);
    errdefer gpa.free(slots);
    const free = try gpa.alloc(u16, slot_count);
    errdefer gpa.free(free);
    for (free, 0..) |*f, i| f.* = @intCast(i);

    const ring = try IoUring.setup_buf_ring(incoming.fd, buffer_count, 0, .{ .inc = false });
    IoUring.buf_ring_init(ring);
    u.* = .{
        .gpa = gpa,
        .fd = fd,
        .incoming = incoming,
        .outgoing = outgoing,
        .ring = ring,
        .buffers = buffers,
        .shape = std.mem.zeroInit(linux.msghdr, .{ .iov = undefined, .namelen = @sizeOf(linux.sockaddr.in6) }),
        .slots = slots,
        .free = free,
    };
    for (0..buffer_count) |i| u.lend(@intCast(i), @intCast(i));
    IoUring.buf_ring_advance(ring, buffer_count);
    return u;
}

pub fn destroy(u: *Udp) void {
    u.incoming.deinit();
    u.outgoing.deinit();
    IoUring.free_buf_ring(-1, u.ring, buffer_count, 0);
    u.gpa.free(u.buffers);
    u.gpa.free(u.slots);
    u.gpa.free(u.free);
    u.gpa.destroy(u);
}

fn bufferAt(u: *Udp, id: u16) []u8 {
    return u.buffers[@as(usize, id) * buffer_size ..][0..buffer_size];
}

/// Gives a buffer to the kernel, once the ring is advanced past it.
fn lend(u: *Udp, id: u16, offset: u16) void {
    IoUring.buf_ring_add(u.ring, u.bufferAt(id), id, buffer_mask, offset);
}

/// Hands every datagram to `sink.receive(from, data, u)`, sleeping until `deadline` on the monotonic clock. If that has
/// passed, still hands over what is there.
pub fn receiveUntil(u: *Udp, deadline: i96, sink: anytype) !void {
    for (0..max_rounds) |_| {
        if (!u.armed) {
            const sqe = try u.incoming.get_sqe();
            sqe.prep_recvmsg_multishot(u.fd, &u.shape, 0);
            sqe.flags |= linux.IOSQE_BUFFER_SELECT;
            u.armed = true;
        }
        const left = deadline - now();
        try u.wait(@intCast(std.math.clamp(left, 0, std.time.ns_per_s)));
        u.handOver(sink);
        u.flush();
        if (left <= 0) return;
    }
}

fn now() i96 {
    var ts: linux.timespec = undefined;
    _ = linux.clock_gettime(.MONOTONIC, &ts);
    return @as(i96, ts.sec) * std.time.ns_per_s + ts.nsec;
}

/// Lets the kernel deliver for this long, or until many buffers are full.
fn wait(u: *Udp, ns: u32) !void {
    const time: linux.kernel_timespec = .{ .sec = ns / std.time.ns_per_s, .nsec = ns % std.time.ns_per_s };
    const arg: linux.io_uring_getevents_arg = .{ .sigmask = 0, .sigmask_sz = 0, .pad = 0, .ts = @intFromPtr(&time) };
    const result = linux.syscall6(
        .io_uring_enter,
        @intCast(u.incoming.fd),
        u.incoming.flush_sq(),
        if (ns == 0) 0 else buffer_count / 2,
        linux.IORING_ENTER_GETEVENTS | linux.IORING_ENTER_EXT_ARG,
        @intFromPtr(&arg),
        @sizeOf(linux.io_uring_getevents_arg),
    );
    switch (linux.errno(result)) {
        .SUCCESS, .TIME, .INTR, .AGAIN, .BUSY => {},
        else => |err| return std.posix.unexpectedErrno(err),
    }
}

fn handOver(u: *Udp, sink: anytype) void {
    const ready = u.incoming.cq_ready();
    const head = u.incoming.cq.head.*;
    var returned: u16 = 0;
    for (0..ready) |i| {
        const cqe = u.incoming.cq.cqes[(head +% i) & u.incoming.cq.mask];
        // Without buffers the kernel stops, and has to be asked again now that there are some.
        if (cqe.flags & linux.IORING_CQE_F_MORE == 0) u.armed = false;
        const id = cqe.buffer_id() catch continue;
        if (cqe.err() == .SUCCESS) {
            if (parse(u.bufferAt(id)[0..@intCast(cqe.res)])) |d| sink.receive(d.from, d.data, u);
        }
        u.lend(id, returned);
        returned += 1;
    }
    IoUring.buf_ring_advance(u.ring, returned);
    u.incoming.cq_advance(ready);
}

const Datagram = struct { from: Address, data: []const u8 };

fn parse(buf: []const u8) ?Datagram {
    const Out = linux.io_uring_recvmsg_out;
    const name_size = @sizeOf(linux.sockaddr.in6);
    if (buf.len < @sizeOf(Out) + name_size) return null;
    const out = std.mem.bytesToValue(Out, buf[0..@sizeOf(Out)]);
    if (out.flags & linux.MSG.TRUNC != 0) return null;
    const name = buf[@sizeOf(Out)..][0..name_size];
    const from: Address = switch (std.mem.bytesToValue(linux.sa_family_t, name[0..@sizeOf(linux.sa_family_t)])) {
        linux.AF.INET => from: {
            const a = std.mem.bytesToValue(linux.sockaddr.in, name[0..@sizeOf(linux.sockaddr.in)]);
            break :from .{ .ip4 = .{ .bytes = @bitCast(a.addr), .port = std.mem.bigToNative(u16, a.port) } };
        },
        linux.AF.INET6 => from: {
            const a = std.mem.bytesToValue(linux.sockaddr.in6, name);
            break :from .{ .ip6 = .{ .bytes = a.addr, .port = std.mem.bigToNative(u16, a.port), .flow = a.flowinfo, .interface = .{ .index = a.scope_id } } };
        },
        else => return null,
    };
    return .{ .from = from, .data = buf[@sizeOf(Out) + name_size ..] };
}

/// Queues a datagram. It leaves with the next full batch or `flush`.
pub fn send(u: *Udp, to: Address, data: []const u8) void {
    if (u.queued == send_batch) u.flush();
    if (u.free_len == 0) return;
    const sqe = u.outgoing.get_sqe() catch return;
    u.free_len -= 1;
    const id = u.free[u.free_len];
    const slot = &u.slots[id];
    @memcpy(slot.data[0..data.len], data);
    sqe.prep_send(u.fd, slot.data[0..data.len], 0);
    const length: u16 = switch (to) {
        .ip4 => |a| length: {
            slot.to = .{ .ip4 = .{ .port = std.mem.nativeToBig(u16, a.port), .addr = @bitCast(a.bytes) } };
            break :length @sizeOf(linux.sockaddr.in);
        },
        .ip6 => |a| length: {
            slot.to = .{ .ip6 = .{ .port = std.mem.nativeToBig(u16, a.port), .flowinfo = a.flow, .addr = a.bytes, .scope_id = a.interface.index } };
            break :length @sizeOf(linux.sockaddr.in6);
        },
    };
    // For sending, these two fields are the address and its length.
    sqe.off = @intFromPtr(&slot.to);
    sqe.splice_fd_in = @bitCast([2]u16{ length, 0 });
    sqe.user_data = id;
    u.queued += 1;
}

/// Sends what is queued, without waiting for a busy network card.
pub fn flush(u: *Udp) void {
    if (u.queued == 0 and u.free_len == slot_count) return;
    // Whatever was not taken stays queued.
    _ = u.outgoing.enter(u.outgoing.flush_sq(), 0, linux.IORING_ENTER_GETEVENTS) catch {};
    u.queued = u.outgoing.sq_ready();
    const ready = u.outgoing.cq_ready();
    const head = u.outgoing.cq.head.*;
    for (0..ready) |i| {
        const cqe = u.outgoing.cq.cqes[(head +% i) & u.outgoing.cq.mask];
        u.free[u.free_len] = @intCast(cqe.user_data);
        u.free_len += 1;
        if (cqe.err() != .SUCCESS and !u.complained) {
            u.complained = true;
            std.log.warn("could not send a packet: {t}. Not reporting this again", .{cqe.err()});
        }
    }
    u.outgoing.cq_advance(ready);
}

const testing = std.testing;

const Collector = struct {
    count: usize = 0,
    sum: usize = 0,
    from: Address = undefined,
    echo: bool = false,

    pub fn receive(c: *Collector, from: Address, data: []const u8, u: *Udp) void {
        c.from = from;
        c.count += 1;
        c.sum += std.mem.readInt(u32, data[0..4], .little);
        if (c.echo) u.send(from, data);
    }
};

fn openForTest(address: Address) !struct { std.Io.net.Socket, *Udp } {
    const socket = try address.bind(testing.io, .{ .mode = .dgram, .protocol = .udp });
    errdefer socket.close(testing.io);
    // Containers often forbid it.
    const u = Udp.create(testing.allocator, socket.handle) catch |err| switch (err) {
        error.PermissionDenied, error.SystemOutdated => return error.SkipZigTest,
        else => return err,
    };
    return .{ socket, u };
}

fn inMs(ms: i96) i96 {
    return now() + ms * std.time.ns_per_ms;
}

test "datagrams go both ways, over IPv4 and IPv6" {
    for ([_]Address{ .{ .ip4 = .loopback(0) }, .{ .ip6 = .loopback(0) } }) |any| {
        const socket, const u = openForTest(any) catch |err| switch (err) {
            error.AddressFamilyUnsupported, error.AddressUnavailable => continue,
            else => return err,
        };
        defer socket.close(testing.io);
        defer u.destroy();
        const peer = try any.bind(testing.io, .{ .mode = .dgram, .protocol = .udp });
        defer peer.close(testing.io);

        var c: Collector = .{ .echo = true };
        var expected: usize = 0;
        // More in total than there are buffers and slots, so all of them are used again.
        for (0..350) |round| {
            for (0..100) |i| {
                var data: [8]u8 = @splat(0);
                std.mem.writeInt(u32, data[0..4], @intCast(round * 100 + i), .little);
                try peer.send(testing.io, &socket.address, &data);
                expected += round * 100 + i;
            }
            try u.receiveUntil(inMs(1), &c);
            for (0..100) |_| {
                var back: [64]u8 = undefined;
                const m = try peer.receiveTimeout(testing.io, &back, .{ .duration = .{ .raw = .fromSeconds(5), .clock = .awake } });
                try testing.expectEqual(8, m.data.len);
            }
        }
        try testing.expectEqual(35_000, c.count);
        try testing.expectEqual(expected, c.sum);
        try testing.expect(c.from.eql(&peer.address));
        try testing.expectEqual(slot_count, u.free_len);
    }
}

test "datagrams longer than any request are dropped, and running out of buffers is not the end" {
    const socket, const u = try openForTest(.{ .ip4 = .loopback(0) });
    defer socket.close(testing.io);
    defer u.destroy();
    const any: Address = .{ .ip4 = .loopback(0) };
    const peer = try any.bind(testing.io, .{ .mode = .dgram, .protocol = .udp });
    defer peer.close(testing.io);
    var c: Collector = .{};
    try u.receiveUntil(inMs(0), &c);

    const long: [protocol.max_packet]u8 = @splat(1);
    try peer.send(testing.io, &socket.address, &long);
    const right: [protocol.max_ask]u8 = @splat(0);
    try peer.send(testing.io, &socket.address, &right);
    try u.receiveUntil(inMs(20), &c);
    try testing.expectEqual(1, c.count);

    for (0..buffer_count + 1000) |_| try peer.send(testing.io, &socket.address, &right);
    try u.receiveUntil(inMs(20), &c);
    const before = c.count;
    try testing.expect(before > buffer_count);
    try peer.send(testing.io, &socket.address, &right);
    try u.receiveUntil(inMs(20), &c);
    try testing.expectEqual(before + 1, c.count);
}

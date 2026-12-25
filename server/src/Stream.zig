//! Reliable, ordered bytes to one client. Each datagram says where in the stream it belongs. The client reports how much
//! it has without gaps, and if that stalls, everything after it is sent again.
const std = @import("std");
const protocol = @import("protocol.zig");

const Stream = @This();

/// Several times the largest message. Whoever falls this far behind is beyond saving.
pub const capacity = 1 << 17;
const header = 5;
const chunk = protocol.max_packet - header;
/// Datagrams per tick, and bytes under way.
const max_burst = 8;
const window = 48 * 1024;
/// Ticks without progress before sending again. Grows while that keeps happening.
const min_wait = 12;
const max_wait = 60;

buf: *[capacity]u8,
/// Positions count every byte since the start and wrap around.
acked: u32 = 0,
sent: u32 = 0,
end: u32 = 0,
idle: u16 = 0,
wait: u16 = min_wait,
overrun: bool = false,

/// Queues one message.
pub fn send(s: *Stream, data: []const u8) void {
    if (s.overrun or s.end -% s.acked + data.len + 2 > capacity) {
        s.overrun = true;
        return;
    }
    var len: [2]u8 = undefined;
    std.mem.writeInt(u16, &len, @intCast(data.len), .little);
    s.put(&len);
    s.put(data);
}

fn put(s: *Stream, data: []const u8) void {
    const at = s.end % capacity;
    const first = @min(data.len, capacity - at);
    @memcpy(s.buf[at..][0..first], data[0..first]);
    @memcpy(s.buf[0 .. data.len - first], data[first..]);
    s.end +%= @intCast(data.len);
}

/// Takes the client's word for what arrived, unless it never was sent.
pub fn acknowledge(s: *Stream, upto: u32) void {
    if (upto == s.acked or upto -% s.acked > s.end -% s.acked) return;
    if (upto -% s.acked > s.sent -% s.acked) s.sent = upto;
    s.acked = upto;
    s.idle = 0;
    s.wait = @max(min_wait, s.wait - 1);
}

pub fn flush(s: *Stream, to: std.Io.net.IpAddress, out: anytype) void {
    if (s.sent != s.acked) {
        s.idle += 1;
        if (s.idle >= s.wait) {
            s.sent = s.acked;
            s.idle = 0;
            s.wait = @min(max_wait, s.wait * 2);
        }
    }
    for (0..max_burst) |_| {
        const n = @min(chunk, s.end -% s.sent);
        if (n == 0 or s.sent -% s.acked + n > window) return;
        var buf: [protocol.max_packet]u8 = undefined;
        var w: protocol.Writer = .{ .buf = &buf };
        w.tag(protocol.Tell.stream);
        w.int(u32, s.sent);
        const at = s.sent % capacity;
        const first = @min(n, capacity - at);
        @memcpy(buf[header..][0..first], s.buf[at..][0..first]);
        @memcpy(buf[header + first ..][0 .. n - first], s.buf[0 .. n - first]);
        s.sent +%= @intCast(n);
        out.send(to, buf[0 .. header + n]);
    }
}

/// A receiver that keeps whatever arrives, in any order.
const Lossy = struct {
    random: std.Random,
    loss: f32,
    base: u32,
    data: []u8,
    present: []bool,
    have: u32 = 0,

    pub fn send(l: *Lossy, _: std.Io.net.IpAddress, packet: []const u8) void {
        if (l.random.float(f32) < l.loss) return;
        const at = std.mem.readInt(u32, packet[1..5], .little) -% l.base;
        const n = packet.len - header;
        @memcpy(l.data[at..][0..n], packet[header..]);
        @memset(l.present[at..][0..n], true);
        while (l.have < l.present.len and l.present[l.have]) l.have += 1;
    }
};

test "everything arrives in order over a bad connection, also when positions wrap" {
    const gpa = std.testing.allocator;
    var prng: std.Random.DefaultPrng = .init(5);
    const random = prng.random();
    const buf = try gpa.create([capacity]u8);
    defer gpa.destroy(buf);
    const near_the_end = std.math.maxInt(u32) - 60_000;
    var s: Stream = .{ .buf = buf, .acked = near_the_end, .sent = near_the_end, .end = near_the_end };
    var link: Lossy = .{ .random = random, .loss = 0.3, .base = near_the_end, .data = try gpa.alloc(u8, 600_000), .present = undefined };
    defer gpa.free(link.data);
    link.present = try gpa.alloc(bool, link.data.len);
    defer gpa.free(link.present);
    @memset(link.present, false);

    var written: u32 = 0;
    var message: [900]u8 = undefined;
    for (0..4000) |tick| {
        if (tick < 600) {
            // Bytes count upwards, so any gap or repeat shows.
            const some = message[0..random.uintAtMost(usize, message.len)];
            for (some) |*b| {
                b.* = @truncate(written);
                written += 1;
            }
            s.send(some);
        } else if (s.acked == s.end) break;
        s.flush(.{ .ip4 = .loopback(1) }, &link);
        if (random.float(f32) > link.loss) s.acknowledge(near_the_end +% link.have);
    }
    try std.testing.expect(!s.overrun);
    try std.testing.expectEqual(s.end, near_the_end +% link.have);
    var at: usize = 0;
    var count: u32 = 0;
    while (at < link.have) {
        const len = std.mem.readInt(u16, link.data[at..][0..2], .little);
        for (link.data[at + 2 ..][0..len]) |b| {
            try std.testing.expectEqual(@as(u8, @truncate(count)), b);
            count += 1;
        }
        at += @as(usize, len) + 2;
    }
    try std.testing.expectEqual(written, count);
}

test "claims to have received what was never sent are ignored" {
    const buf = try std.testing.allocator.create([capacity]u8);
    defer std.testing.allocator.destroy(buf);
    var s: Stream = .{ .buf = buf };
    s.send("hello");
    s.acknowledge(500);
    s.acknowledge(std.math.maxInt(u32));
    try std.testing.expectEqual(0, s.acked);
    s.acknowledge(7);
    try std.testing.expectEqual(7, s.acked);
}

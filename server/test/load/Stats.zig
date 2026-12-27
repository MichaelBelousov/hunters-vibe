//! What a group of simulated players saw while recording.
const std = @import("std");

const Stats = @This();

up: Traffic = .{},
down: Traffic = .{},
updates: u64 = 0,
/// Parts of updates that never came.
missing: u64 = 0,
garbled: u64 = 0,
unsent: u64 = 0,
/// From sending an input to hearing that the server has carried it out.
reaction: Histogram = .{},
/// How late this program was to send each batch of input.
lateness: Histogram = .{},

pub const Traffic = struct {
    packets: u64 = 0,
    bytes: u64 = 0,

    /// IPv4 and UDP.
    pub const headers = 28;

    pub fn add(t: *Traffic, payload: usize) void {
        t.packets += 1;
        t.bytes += payload + headers;
    }
};

pub const Histogram = struct {
    counts: [buckets]u64 = @splat(0),
    total: u64 = 0,
    max: i64 = 0,

    const width = 100 * std.time.ns_per_us;
    const buckets = 10_000;

    pub fn add(h: *Histogram, ns: i64) void {
        h.counts[@intCast(std.math.clamp(@divTrunc(ns, width), 0, buckets - 1))] += 1;
        h.total += 1;
        h.max = @max(h.max, ns);
    }

    /// In milliseconds, to a tenth and never too low. Anything from a second up counts as one second.
    pub fn percentile(h: *const Histogram, p: f64) f64 {
        const wanted: u64 = @intFromFloat(@ceil(@as(f64, @floatFromInt(h.total)) * p / 100));
        var seen: u64 = 0;
        for (h.counts, 1..) |n, i| {
            seen += n;
            if (seen >= wanted and seen > 0) return @as(f64, @floatFromInt(i * width)) / std.time.ns_per_ms;
        }
        return 0;
    }
};

pub fn merge(s: *Stats, o: *const Stats) void {
    inline for (.{ "up", "down" }) |side| {
        @field(s, side).packets += @field(o, side).packets;
        @field(s, side).bytes += @field(o, side).bytes;
    }
    inline for (.{ "updates", "missing", "garbled", "unsent" }) |n| @field(s, n) += @field(o, n);
    inline for (.{ "reaction", "lateness" }) |n| {
        const a = &@field(s, n);
        const b = &@field(o, n);
        for (&a.counts, b.counts) |*x, y| x.* += y;
        a.total += b.total;
        a.max = @max(a.max, b.max);
    }
}

test "percentiles" {
    var h: Histogram = .{};
    try std.testing.expectEqual(0, h.percentile(99));
    for (0..100) |i| h.add(@intCast(i * std.time.ns_per_ms));
    try std.testing.expectApproxEqAbs(49.1, h.percentile(50), 0.001);
    try std.testing.expectApproxEqAbs(98.1, h.percentile(99), 0.001);
    h.add(std.math.maxInt(i64));
    try std.testing.expectApproxEqAbs(1000, h.percentile(100), 0.001);
}

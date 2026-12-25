//! SplitMix64, matching core/Rng.cs draw for draw.
const std = @import("std");
const Vec2 = @import("Vec2.zig").Vec2;

const Rng = @This();

state: u64,

const step = 0x9E3779B97F4A7C15;

pub fn init(seed: u64) Rng {
    return .{ .state = mix(seed +% step) };
}

/// A seed made of a seed and up to three numbers.
pub fn hash(a: u64, b: i64, c: i64, d: i64) u64 {
    return mix(mix(mix(a ^ bits(b) *% step) ^ bits(c) *% 0xC2B2AE3D27D4EB4F) ^ bits(d) *% 0x165667B19E3779F9);
}

fn bits(v: i64) u64 {
    return @bitCast(v);
}

fn mix(v: u64) u64 {
    var z = (v ^ (v >> 30)) *% 0xBF58476D1CE4E5B9;
    z = (z ^ (z >> 27)) *% 0x94D049BB133111EB;
    return z ^ (z >> 31);
}

pub fn next(r: *Rng) u64 {
    r.state +%= step;
    return mix(r.state);
}

/// In [0, 1).
pub fn float(r: *Rng) f32 {
    return @as(f32, @floatFromInt(r.next() >> 40)) / (1 << 24);
}

pub fn range(r: *Rng, lo: f32, hi: f32) f32 {
    return lo + (hi - lo) * r.float();
}

/// In [0, n). Draws nothing when there is no choice to make.
pub fn below(r: *Rng, n: u32) u32 {
    return if (n == 0) 0 else @intCast(r.next() % n);
}

/// In [lo, hi). Draws nothing when there is no choice to make.
pub fn between(r: *Rng, lo: i32, hi: i32) i32 {
    return if (hi <= lo) lo else lo + @as(i32, @intCast(r.below(@intCast(hi - lo))));
}

pub fn sign(r: *Rng) i32 {
    return if (r.chance(0.5)) 1 else -1;
}

pub fn shuffle(r: *Rng, comptime T: type, items: []T) void {
    var i = items.len;
    while (i > 1) {
        i -= 1;
        std.mem.swap(T, &items[i], &items[r.below(@intCast(i + 1))]);
    }
}

pub fn chance(r: *Rng, p: f32) bool {
    return r.float() < p;
}

pub fn pick(r: *Rng, comptime T: type, items: []const T) T {
    return items[r.below(@intCast(items.len))];
}

pub fn dir(r: *Rng) Vec2 {
    return .polar(r.range(0, std.math.tau));
}

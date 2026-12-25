//! Trigonometry built only from basic arithmetic, so every platform and language gets the same bits. Compilers and
//! system libraries differ in the last place, which is enough to pull two copies of a room apart.
const std = @import("std");

/// Polynomials from musl's sinf and cosf, for |x| <= pi/4.
fn sinKernel(x: f64) f32 {
    const z = x * x;
    const w = z * z;
    const r = -0x1a00f9e2cae774.0p-65 + z * 0x16cd878c3b46a7.0p-71;
    const s = z * x;
    return @floatCast((x + s * (-0x15555554cbac77.0p-55 + z * 0x111110896efbb2.0p-59)) + s * w * r);
}

fn cosKernel(x: f64) f32 {
    const z = x * x;
    const w = z * z;
    const r = -0x16c087e80f1e27.0p-62 + z * 0x199342e0ee5069.0p-68;
    return @floatCast(((1.0 + z * -0x1ffffffd0c5e81.0p-54) + w * 0x155553e1053a42.0p-57) + (w * z) * r);
}

/// sin(x + quarter * pi/2).
fn wave(x: f32, quarter: i32) f32 {
    // Reduction is exact enough up to here. Nothing in the game comes close, and garbage must not trap.
    if (!(@abs(x) < 1 << 27)) return wave(0, quarter);
    const v: f64 = x;
    const n = @round(v * 6.36619772367581382433e-01);
    const y = v - n * 1.57079631090164184570e+00 - n * 1.58932547735281966916e-08;
    return switch (@as(u2, @truncate(@as(u32, @bitCast(@as(i32, @intFromFloat(n)) +% quarter))))) {
        0 => sinKernel(y),
        1 => cosKernel(y),
        2 => -sinKernel(y),
        3 => -cosKernel(y),
    };
}

pub fn sin(x: f32) f32 {
    return wave(x, 0);
}

pub fn cos(x: f32) f32 {
    return wave(x, 1);
}

pub fn atan2(y: f32, x: f32) f32 {
    return @floatCast(std.math.atan2(@as(f64, y), @as(f64, x)));
}

/// `base` to a small whole power.
pub fn powi(base: f32, n: u32) f32 {
    var v: f32 = 1;
    for (0..n) |_| v *= base;
    return v;
}

pub fn float(v: anytype) f32 {
    return @floatFromInt(v);
}

/// The nearest whole number, and the even one when two are equally near.
pub fn round(v: f32) i32 {
    const up = @round(v);
    return int(if (@abs(v - @trunc(v)) == 0.5) 2 * @round(v / 2) else up);
}

/// Truncates toward zero, saturating.
pub fn int(v: f32) i32 {
    return std.math.lossyCast(i32, v);
}

test "matches the standard library to float precision" {
    var prng: std.Random.DefaultPrng = .init(1);
    const random = prng.random();
    for (0..200_000) |_| {
        const x = (random.float(f32) - 0.5) * @as(f32, if (random.boolean()) 20 else 300_000);
        const y = (random.float(f32) - 0.5) * 20;
        try std.testing.expectApproxEqAbs(@as(f32, @floatCast(@sin(@as(f64, x)))), sin(x), 1.3e-7);
        try std.testing.expectApproxEqAbs(@as(f32, @floatCast(@cos(@as(f64, x)))), cos(x), 1.3e-7);
        try std.testing.expectApproxEqAbs(std.math.atan2(y, x), atan2(y, x), 5e-7);
    }
    for ([_]f32{ std.math.nan(f32), std.math.inf(f32), -1e30 }) |x| {
        try std.testing.expectEqual(0, sin(x));
        try std.testing.expectEqual(1, cos(x));
    }
}

test "halves round to even" {
    for ([_]f32{ 0.5, 1.5, 2.5, -0.5, -1.5, -2.5, 2.4, 2.6, -7 }, [_]i32{ 0, 2, 2, 0, -2, -2, 2, 3, -7 }) |v, want| {
        try std.testing.expectEqual(want, round(v));
    }
}

/// -1, 0 or 1.
pub fn sign(v: f32) f32 {
    return if (v > 0) 1 else if (v < 0) -1 else 0;
}

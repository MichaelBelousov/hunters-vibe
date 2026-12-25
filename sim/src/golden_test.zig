//! Plays scripted input through a generated room and hashes every state. tests/core/SimLibTest.cs plays the same script
//! through the C ABI and expects the same hash, so a change in behaviour, layout or float handling fails on both sides.
const std = @import("std");
const sim = @import("root.zig");

const expected: u64 = 2558904383092795378;

const w = 64;
const h = 36;

const Lcg = struct {
    state: u32,

    fn below(r: *Lcg, n: u32) u32 {
        r.state = r.state *% 1664525 +% 1013904223;
        return (r.state >> 16) % n;
    }
};

test "scripted movement matches the recorded hash" {
    var hash: u64 = 0xcbf29ce484222325;
    for (1..41) |seed| {
        var r: Lcg = .{ .state = @intCast(seed) };
        var cells: [w * h]sim.Cell = @splat(.{});
        for (0..240) |_| {
            const x = r.below(w);
            const y = r.below(h);
            const len = 1 + r.below(8);
            const mat: sim.Mat = @fromBackingInt(@intCast(r.below(14)));
            const wet = r.below(4) == 0;
            for (0..len) |k| {
                const cx = if (mat == .ladder) x else @min(w - 1, x + k);
                const cy = if (mat == .ladder) @min(h - 1, y + k) else y;
                cells[cy * w + cx] = if (wet) .{ .fluid = .water, .level = 8 } else .{ .mat = mat };
            }
        }
        const gates = [_]sim.Gate{
            .{ .ability = .red_key, .x0 = 160, .y0 = 0, .x1 = 176, .y1 = 200 },
            .{ .ability = .green_key, .x0 = 320, .y0 = 80, .x1 = 336, .y1 = 288 },
        };
        const abilities = r.below(1 << 13) << 3 | r.below(8) | r.below(1 << 10) << 16;
        var s: sim.MoveState = .{ .pos = .init(256, 100) };
        var buttons: u16 = 0;
        for (0..1500) |i| {
            if (r.below(6) == 0) buttons = @intCast(r.below(64));
            sim.player.step(&s, .{ .seq = @intCast(i), .buttons = @bitCast(buttons) }, .{ .cells = &cells, .w = w, .h = h }, &gates, abilities);
            for (std.mem.asBytes(&s)) |byte| hash = (hash ^ byte) *% 0x100000001b3;
        }
    }
    try std.testing.expectEqual(expected, hash);
}

test "hostile positions neither crash nor hang" {
    const cells: [4]sim.Cell = @splat(.{ .mat = .ladder });
    const g: sim.Grid = .{ .cells = &cells, .w = 2, .h = 2 };
    const nan = std.math.nan(f32);
    const inf = std.math.inf(f32);
    for ([_]f32{ nan, inf, -inf, 1e30, -1e30, 3e9 }) |v| {
        for (0..64) |buttons| {
            var s: sim.MoveState = .{ .pos = .init(v, v), .vel = .init(v, -v), .ground = true };
            for (0..4) |_| sim.player.step(&s, .{ .buttons = @bitCast(@as(u16, @intCast(buttons))) }, g, &.{}, 0xffffffff);
        }
    }
}

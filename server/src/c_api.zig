//! C ABI for core/Native. Functions borrow the caller's memory for the duration of the call.
const sim = @import("sim");
const Vec2 = sim.Vec2;

comptime {
    _ = @import("host.zig");
}

comptime {
    _ = @import("parity_api.zig");
}

/// Struct sizes, so a caller built against another layout can refuse to start.
export fn bh_layout() u64 {
    return @as(u64, @sizeOf(sim.MoveState)) | @as(u64, @sizeOf(sim.Input)) << 16 |
        @as(u64, @sizeOf(sim.Cell)) << 32 | @as(u64, @sizeOf(sim.Gate)) << 48;
}

export fn bh_mat_flags(mat: u8) u32 {
    return @bitCast(@as(sim.Mat, @fromBackingInt(@intCast(mat))).flags());
}

export fn bh_player_step(s: *sim.MoveState, input: *const sim.Input, g: sim.Grid, gates: ?[*]const sim.Gate, gate_count: u32, abilities: u32) void {
    const list: []const sim.Gate = if (gates) |p| p[0..gate_count] else &.{};
    sim.player.step(s, input.*, g, list, abilities);
}

export fn bh_body_move(g: sim.Grid, pos: *Vec2, vel: *Vec2, half: *const Vec2, dt: f32, grounded: bool, drop: bool) u32 {
    return @bitCast(sim.body.move(g, pos, vel, half.*, .{ .dt = dt, .grounded = grounded, .drop = drop }));
}

export fn bh_body_overlaps(g: sim.Grid, pos: *const Vec2, half: *const Vec2) bool {
    return sim.body.overlaps(g, pos.*, half.*);
}

export fn bh_sin(x: f32) f32 {
    return sim.math.sin(x);
}

export fn bh_cos(x: f32) f32 {
    return sim.math.cos(x);
}

export fn bh_atan2(y: f32, x: f32) f32 {
    return sim.math.atan2(y, x);
}

/// Copies one row if there is such a row, and returns how many rows there are.
export fn bh_weapon(i: u32, out: ?*sim.defs.WeaponInfo) u32 {
    const n = sim.defs.count(sim.defs.WeaponType);
    if (i < n) out.?.* = @as(sim.defs.WeaponType, @fromBackingInt(@intCast(i))).info();
    return n;
}

export fn bh_species(i: u32, out: ?*sim.defs.SpeciesInfo) u32 {
    const n = sim.defs.count(sim.defs.Species);
    if (i < n) out.?.* = @as(sim.defs.Species, @fromBackingInt(@intCast(i))).info().*;
    return n;
}

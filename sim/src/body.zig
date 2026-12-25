//! Moves axis-aligned boxes through a tile grid.
const std = @import("std");
const grid = @import("grid.zig");
const Grid = grid.Grid;
const Vec2 = @import("Vec2.zig").Vec2;

const tile: f32 = grid.tile;
const eps: f32 = 0.01;
/// The longest downward probe is just over one tile, which spans at most this many rows.
const max_scan_rows = 4;

/// What a player can do, and what a door can ask for. Doors only ever ask for keycards, power, and clearance, which
/// everyone has except in a room that is locked down.
pub const Ability = enum(u8) { none, phase_dash, rocket_jump, power_jump, jetpack, thermal_shell, red_key, green_key, white_key, core_power, clearance, _ };

/// Above the bit for each ability, two more for how far each of those that are worn has been upgraded.
const level_shift = 16;

fn levelBit(a: Ability) u5 {
    return @truncate(level_shift + 2 * (@backingInt(a) - 1));
}

/// 0 without it.
pub fn level(abilities: u32, a: Ability) u2 {
    return @truncate(abilities >> levelBit(a));
}

/// The bits of an ability worn at some level.
pub fn worn(a: Ability, at: u2) u32 {
    return @as(u32, 1) << @intCast(@backingInt(a)) | @as(u32, at) << levelBit(a);
}

pub fn has(abilities: u32, a: Ability) bool {
    return abilities >> @as(u5, @truncate(@backingInt(a))) & 1 != 0;
}

pub const Gate = extern struct {
    ability: Ability,
    x0: f32,
    y0: f32,
    x1: f32,
    y1: f32,

    pub fn overlaps(g: Gate, p: Vec2, half: Vec2) bool {
        return p.x + half.x > g.x0 and p.x - half.x < g.x1 and p.y + half.y > g.y0 and p.y - half.y < g.y1;
    }
};

/// The gates of a room and what the moving body can pass.
pub const Barriers = struct {
    gates: []const Gate = &.{},
    abilities: u32 = 0,

    fn blocking(b: Barriers, from: Vec2, to: Vec2, half: Vec2) ?Gate {
        for (b.gates) |g| {
            if (!has(b.abilities, g.ability) and g.overlaps(to, half) and !g.overlaps(from, half)) return g;
        }
        return null;
    }
};

pub const Hit = packed struct(u32) {
    floor: bool = false,
    ceiling: bool = false,
    left: bool = false,
    right: bool = false,
    _: u28 = 0,
};

pub fn overlaps(g: Grid, p: Vec2, half: Vec2) bool {
    const x0 = grid.tileOf(p.x - half.x);
    const x1 = grid.tileOf(p.x + half.x - eps);
    const y0 = grid.tileOf(p.y - half.y);
    const y1 = grid.tileOf(p.y + half.y - eps);
    var y = y0;
    while (y <= y1) : (y += 1) {
        var x = x0;
        while (x <= x1) : (x += 1) {
            if (g.matClamped(x, y).flags().solid) return true;
        }
    }
    return false;
}

pub const Options = struct {
    dt: f32,
    grounded: bool = false,
    /// Fall through platforms and ladder tops.
    drop: bool = false,
    barriers: Barriers = .{},
};

/// Moves a box by up to one tile, stepping over single-tile ledges and following single-tile drops while grounded.
pub fn move(g: Grid, pos: *Vec2, vel: *Vec2, half: Vec2, opt: Options) Hit {
    var hit: Hit = .{};
    const dx = std.math.clamp(vel.x * opt.dt, -tile + 1, tile - 1);
    const dy = std.math.clamp(vel.y * opt.dt, -tile + 1, tile - 1);
    if (dx != 0) {
        const next: Vec2 = .init(pos.x + dx, pos.y);
        const gate = opt.barriers.blocking(pos.*, next, half) != null;
        if (!gate and !overlaps(g, next, half)) {
            pos.* = next;
        } else {
            const up = (@ceil((pos.y + half.y) / tile) - 1) * tile;
            const stepped: Vec2 = .init(next.x, up - half.y);
            if (!gate and opt.grounded and !overlaps(g, stepped, half)) {
                pos.* = stepped;
            } else {
                if (!gate) {
                    const edge = if (dx > 0)
                        toPx(grid.tileOf(next.x + half.x - eps)) - half.x
                    else
                        toPx(grid.tileOf(next.x - half.x) + 1) + half.x;
                    if (@abs(edge - pos.x) <= @abs(dx) + eps) pos.x = edge;
                }
                if (dx > 0) hit.right = true else hit.left = true;
                vel.x = 0;
            }
        }
    }

    if (opt.grounded and vel.y >= 0 and !opt.drop and landing(g, pos.*, half, tile * 0.5, .any) == null) {
        if (landing(g, pos.*, half, tile + 1, .any)) |low| {
            pos.y = low - half.y;
            vel.y = 0;
            hit.floor = true;
            return hit;
        }
    }

    if (opt.barriers.blocking(pos.*, .init(pos.x, pos.y + dy), half)) |shut| {
        pos.y = if (dy > 0) shut.y0 - half.y else shut.y1 + half.y;
        vel.y = 0;
        if (dy > 0) hit.floor = true else hit.ceiling = true;
        return hit;
    }
    if (dy >= 0) {
        if (landing(g, pos.*, half, dy + eps, if (opt.drop) .solid else .any)) |top| {
            pos.y = top - half.y;
            vel.y = 0;
            hit.floor = true;
        } else pos.y += dy;
    } else {
        const next: Vec2 = .init(pos.x, pos.y + dy);
        if (overlaps(g, next, half)) {
            pos.y = toPx(grid.tileOf(next.y - half.y) + 1) + half.y;
            vel.y = 0;
            hit.ceiling = true;
        } else pos.* = next;
    }
    return hit;
}

fn toPx(t: i32) f32 {
    return @as(f32, @floatFromInt(t)) * tile;
}

/// Height of the first surface within `reach` below the box's feet.
fn landing(g: Grid, p: Vec2, half: Vec2, reach: f32, on: enum { solid, any }) ?f32 {
    const feet = p.y + half.y;
    const x0 = grid.tileOf(p.x - half.x);
    const x1 = grid.tileOf(p.x + half.x - eps);
    const first = grid.clampTile(@ceil((feet - eps * 2) / tile));
    for (0..max_scan_rows) |i| {
        const y = first + @as(i32, @intCast(i));
        const top = toPx(y);
        if (!(top <= feet + reach)) return null;
        var x = x0;
        while (x <= x1) : (x += 1) {
            if (g.matClamped(x, y).flags().solid or (on == .any and g.rests(x, y))) return top;
        }
    }
    return null;
}

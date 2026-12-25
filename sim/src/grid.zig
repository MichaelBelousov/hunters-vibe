const std = @import("std");
const Vec2 = @import("Vec2.zig").Vec2;

pub const tile = 8;

pub const Mat = enum(u8) {
    empty,
    rock,
    dirt,
    hull,
    bedrock,
    ice,
    crystal,
    obsidian,
    moss,
    glass,
    platform,
    flesh,
    ladder,
    energy,
    _,

    pub fn flags(m: Mat) MatFlags {
        return switch (m) {
            .empty => .{},
            .rock, .dirt, .bedrock, .obsidian, .glass, .flesh => .{ .solid = true },
            .hull => .{ .solid = true, .conductive = true },
            .ice => .{ .solid = true, .slippery = true, .meltable = true },
            .crystal => .{ .solid = true, .reflective = true },
            .moss => .{ .solid = true, .flammable = true },
            .platform => .{ .one_way = true, .conductive = true },
            .ladder => .{ .conductive = true },
            .energy => .{ .solid = true, .conductive = true, .reflective = true },
            // Cells arrive over the network, so an unknown material has to be survivable.
            _ => .{ .solid = true },
        };
    }

    /// Damage it takes to break, or null if nothing can.
    pub fn toughness(m: Mat) ?f32 {
        return switch (m) {
            .rock => 60,
            .dirt => 24,
            .ice => 30,
            .crystal => 45,
            .obsidian => 110,
            .moss => 14,
            .glass => 8,
            .flesh => 26,
            .energy => 90,
            else => null,
        };
    }
};

pub const MatFlags = packed struct(u32) {
    solid: bool = false,
    one_way: bool = false,
    flammable: bool = false,
    conductive: bool = false,
    slippery: bool = false,
    reflective: bool = false,
    meltable: bool = false,
    _: u25 = 0,
};

pub const Fluid = enum(u8) { none, water, lava, _ };

pub const Cell = extern struct {
    mat: Mat = .empty,
    fluid: Fluid = .none,
    level: u8 = 0,
    fire: u8 = 0,
};

/// Far outside any room, yet small enough that tile arithmetic cannot overflow whatever position a peer sends.
const max_tile = 1 << 20;

pub fn tileOf(v: f32) i32 {
    return clampTile(@floor(v / tile));
}

/// The tile a position truncates to. Differs from tileOf only left of and above the room.
pub fn truncTile(v: f32) i32 {
    return clampTile(v / tile);
}

pub fn center(x: i32, y: i32) Vec2 {
    return .init((@as(f32, @floatFromInt(x)) + 0.5) * tile, (@as(f32, @floatFromInt(y)) + 0.5) * tile);
}

pub fn clampTile(v: f32) i32 {
    return std.math.clamp(std.math.lossyCast(i32, v), -max_tile, max_tile);
}

/// A view of a room's cells, row by row. The caller owns the memory. Both sides are at least 1.
pub const Grid = extern struct {
    cells: [*]const Cell,
    w: i32,
    h: i32,

    /// Everything outside the room is bedrock.
    pub fn at(g: Grid, x: i32, y: i32) Cell {
        if (x < 0 or y < 0 or x >= g.w or y >= g.h) return .{ .mat = .bedrock };
        return g.cells[g.index(x, y)];
    }

    pub fn atPos(g: Grid, p: Vec2) Cell {
        return g.at(tileOf(p.x), tileOf(p.y));
    }

    /// Out-of-range lookups clamp to the edge so door openings extend past the room while a transition is in flight.
    /// A hatch platform only exists on its own row, so it does not repeat above or below the room.
    pub fn matClamped(g: Grid, x: i32, y: i32) Mat {
        const m = g.cells[g.index(std.math.clamp(x, 0, g.w - 1), std.math.clamp(y, 0, g.h - 1))].mat;
        return if (m == .platform and (y < 0 or y >= g.h)) .empty else m;
    }

    /// Something to stand on without being solid: a platform, or the top rung of a ladder.
    pub fn rests(g: Grid, x: i32, y: i32) bool {
        const m = g.matClamped(x, y);
        return m.flags().one_way or (m == .ladder and g.matClamped(x, y - 1) != .ladder);
    }

    fn index(g: Grid, x: i32, y: i32) usize {
        return @as(usize, @intCast(y)) * @as(usize, @intCast(g.w)) + @as(usize, @intCast(x));
    }
};

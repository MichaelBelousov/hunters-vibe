//! Cellular automaton for fluids, fire and phase changes. Every sideways transfer narrows a difference of two or more
//! levels, so pools always settle flat and then stop producing deltas.
const std = @import("std");
const Field = @import("Field.zig");
const Rng = @import("Rng.zig");
const grid = @import("grid.zig");
const Cell = grid.Cell;
const Fluid = grid.Fluid;

const CellSim = @This();

const max_level_run = 96;
/// Only as many as a frame can show.
pub const max_steam = 90;
/// Each conducting cell queues its four neighbours once.
pub const max_charged = 700;
const max_queue = max_charged * 4 + 1;

steps: u32 = 0,
/// Lava moves once in this many steps.
lava_every: u32 = 4,
pool: Pool = .{},
/// Where water boiled, lava set or ice melted since the owner last cleared it.
steam: [max_steam][2]i16 = undefined,
steam_len: usize = 0,

const neighbours = [4][2]i32{ .{ 0, 1 }, .{ 1, 0 }, .{ -1, 0 }, .{ 0, -1 } };

/// Returns how much fluid moved.
pub fn step(s: *CellSim, f: *Field, rng: *Rng) u32 {
    s.steps +%= 1;
    var moves: u32 = 0;
    const left_first = s.steps & 1 == 0;
    var y = f.h - 1;
    while (y >= 0) : (y -= 1) {
        var k: i32 = 0;
        while (k < f.w) : (k += 1) {
            if (@mod(k, stretch) == 0 and k + stretch <= f.w and isIdle(f, if (left_first) k else f.w - k - stretch, y)) {
                k += stretch - 1;
                continue;
            }
            const x = if (left_first) k else f.w - 1 - k;
            const c = f.cells[f.index(x, y)];
            if (c.fire > 0) s.burn(f, rng, x, y, c);
            if (c.fluid == .none or (c.fluid == .lava and s.steps % s.lava_every != 0)) continue;
            moves += if (s.react(f, x, y, c)) 1 else s.flow(f, x, y, left_first);
        }
    }
    return moves;
}

/// Tiles looked at together to skip those where nothing flows or burns.
const stretch = 16;

fn isIdle(f: *const Field, x: i32, y: i32) bool {
    const busy: u32 = @bitCast([4]u8{ 0, 0xff, 0, 0xff });
    const first: [*]const [4]u8 = @ptrCast(&f.cells[f.index(x, y)]);
    const some: @Vector(stretch, u32) = @bitCast(first[0..stretch].*);
    return @reduce(.Or, some) & busy == 0;
}

fn accepts(f: *const Field, x: i32, y: i32, fluid: Fluid) bool {
    const c = f.at(x, y);
    return !c.mat.flags().solid and (c.fluid == .none or c.fluid == fluid) and c.level < Field.max_level;
}

fn flow(s: *CellSim, f: *Field, x: i32, y: i32, left_first: bool) u32 {
    const c = f.at(x, y);
    var level: i32 = c.level;
    var moved: i32 = 0;
    if (accepts(f, x, y + 1, c.fluid)) {
        const below: i32 = f.at(x, y + 1).level;
        const n = @min(level, Field.max_level - below);
        f.setFluid(x, y + 1, c.fluid, below + n);
        level -= n;
        f.setFluid(x, y, c.fluid, level);
        moved += n;
    }
    for ([2]bool{ left_first, !left_first }) |left| {
        if (level <= 1) break;
        const nx = if (left) x - 1 else x + 1;
        if (!accepts(f, nx, y, c.fluid)) continue;
        const there: i32 = f.at(nx, y).level;
        if (level - there < 2) continue;
        const n = @max(1, @divTrunc(level - there, 3));
        f.setFluid(nx, y, c.fluid, there + n);
        level -= n;
        f.setFluid(x, y, c.fluid, level);
        moved += n;
    }
    if (moved == 0 and level > 1 and !accepts(f, x, y + 1, c.fluid) and s.pool.lowest(f, x, y, c.fluid) <= level - 2) {
        const first: i32 = if (left_first) -1 else 1;
        if (even(f, x, y, first, level) or even(f, x, y, -first, level)) return 1;
    }
    return @intCast(moved);
}

/// The stretch of a row that a fluid can spread over. Most of a settled pool asks about the same one.
const Pool = struct {
    revision: u32 = 0,
    fluid: Fluid = .none,
    y: i32 = 0,
    x0: i32 = 0,
    x1: i32 = -1,
    low: i32 = 0,

    /// The lowest level anywhere in the pool that holds this cell.
    fn lowest(p: *Pool, f: *const Field, x: i32, y: i32, fluid: Fluid) i32 {
        if (p.revision == f.revision and p.fluid == fluid and p.y == y and x >= p.x0 and x <= p.x1) return p.low;
        p.* = .{ .revision = f.revision, .fluid = fluid, .y = y, .x0 = x, .x1 = x, .low = f.at(x, y).level };
        while (p.holds(f, p.x0 - 1)) p.x0 -= 1;
        while (p.holds(f, p.x1 + 1)) p.x1 += 1;
        return p.low;
    }

    fn holds(p: *Pool, f: *const Field, x: i32) bool {
        const c = f.at(x, p.y);
        if (c.mat.flags().solid or (c.fluid != p.fluid and c.fluid != .none)) return false;
        p.low = @min(p.low, c.level);
        return true;
    }
};

/// Evens out long shallow slopes by sending one unit along the row to the first cell at least two levels lower.
fn even(f: *Field, x: i32, y: i32, dir: i32, level: i32) bool {
    const fluid = f.at(x, y).fluid;
    for (1..max_level_run + 1) |i| {
        const nx = x + dir * @as(i32, @intCast(i));
        const n = f.at(nx, y);
        if (n.mat.flags().solid or (n.fluid != fluid and n.fluid != .none)) return false;
        if (n.level > level - 2) continue;
        f.setFluid(nx, y, fluid, n.level + 1);
        f.setFluid(x, y, fluid, level - 1);
        return true;
    }
    return false;
}

fn react(s: *CellSim, f: *Field, x: i32, y: i32, c: Cell) bool {
    for (neighbours) |d| {
        const nx = x + d[0];
        const ny = y + d[1];
        const n = f.at(nx, ny);
        if (c.fluid == .water and n.fluid == .lava) {
            f.setFluid(x, y, .water, @as(i32, c.level) - 2);
            f.setMat(nx, ny, .obsidian);
            s.puff(nx, ny);
            return true;
        }
        if (c.fluid != .lava) continue;
        if (n.mat == .ice) {
            s.melt(f, nx, ny);
            return true;
        }
        if (n.mat == .moss and n.fire == 0) ignite(f, nx, ny, 90);
    }
    return false;
}

pub fn melt(s: *CellSim, f: *Field, x: i32, y: i32) void {
    if (f.at(x, y).mat != .ice) return;
    f.setMat(x, y, .empty);
    f.setFluid(x, y, .water, Field.max_level);
    s.puff(x, y);
}

pub fn ignite(f: *Field, x: i32, y: i32, ticks: i32) void {
    const c = f.at(x, y);
    const flags = c.mat.flags();
    if (c.fluid != .none or (flags.solid and !flags.flammable)) return;
    f.setFire(x, y, @max(c.fire, ticks));
}

fn burn(s: *CellSim, f: *Field, rng: *Rng, x: i32, y: i32, c: Cell) void {
    var doused = c.fluid == .water;
    for (neighbours) |d| {
        const nx = x + d[0];
        const ny = y + d[1];
        const n = f.at(nx, ny);
        if (n.fluid == .water and d[1] <= 0) {
            doused = true;
        } else if (n.mat == .ice and rng.chance(0.08)) {
            s.melt(f, nx, ny);
        } else if (n.mat == .moss and n.fire == 0 and rng.chance(0.06)) {
            ignite(f, nx, ny, 90);
        }
    }
    if (doused) {
        f.setFire(x, y, 0);
        s.puff(x, y);
        return;
    }
    f.setFire(x, y, @as(i32, c.fire) - 1);
    if (c.fire <= 1 and c.mat.flags().flammable) f.setMat(x, y, .empty);
}

fn puff(s: *CellSim, x: i32, y: i32) void {
    if (s.steam_len == max_steam) return;
    s.steam[s.steam_len] = .{ @intCast(x), @intCast(y) };
    s.steam_len += 1;
}

/// Cells reached by an electric charge, in the order it reached them.
pub const Charge = struct {
    cells: [max_charged]u16 = undefined,
    len: usize = 0,
    has: std.StaticBitSet(std.math.maxInt(u16)) = .empty,

    pub fn list(c: *const Charge) []const u16 {
        return c.cells[0..c.len];
    }
};

/// Flood fill over connected water and conductive surfaces within metal_range tiles.
pub fn conduct(f: *const Field, sx: i32, sy: i32, metal_range: u32, out: *Charge) void {
    const Spot = struct { x: i32, y: i32, d: u32 };
    var queue: [max_queue]Spot = undefined;
    queue[0] = .{ .x = sx, .y = sy, .d = 0 };
    var tail: usize = 1;
    var head: usize = 0;
    while (head < tail and out.len < max_charged) : (head += 1) {
        const p = queue[head];
        if (!f.contains(p.x, p.y)) continue;
        const i = f.index(p.x, p.y);
        if (out.has.isSet(i)) continue;
        const c = f.cells[i];
        const water = c.fluid == .water and c.level > 0;
        if (!water and !(c.mat.flags().conductive and p.d < metal_range and exposed(f, p.x, p.y))) continue;
        out.has.set(i);
        out.cells[out.len] = i;
        out.len += 1;
        for (neighbours) |d| {
            queue[tail] = .{ .x = p.x + d[0], .y = p.y + d[1], .d = if (water) 0 else p.d + 1 };
            tail += 1;
        }
    }
}

fn exposed(f: *const Field, x: i32, y: i32) bool {
    for (neighbours) |d| {
        if (f.open(x + d[0], y + d[1])) return true;
    }
    return false;
}

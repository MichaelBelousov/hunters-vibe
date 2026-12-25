//! Conservative platforming solver: a 2x3 tile body, 4 tile jumps with 5 tiles of drift, no wall jumps, dashes or digging.
//! If it can get somewhere, a player with no upgrades can too.
const std = @import("std");
const grid = @import("grid.zig");
const Grid = grid.Grid;

const rise = 4;
const drift = 5;
/// How much of a jump is left, both ways.
const states = (rise + 1) * (drift + 1);

/// For each state, those with at least as much jump left both ways, itself included. Whatever it can reach, so can they.
const better = blk: {
    var masks: [states]u32 = @splat(0);
    for (&masks, 0..) |*m, s| for (0..states) |o| {
        if (o / (drift + 1) >= s / (drift + 1) and o % (drift + 1) >= s % (drift + 1)) m.* |= 1 << o;
    };
    break :blk masks;
};

fn passable(g: Grid, x: i32, y: i32) bool {
    const c = g.at(x, y);
    return !c.mat.flags().solid and c.fluid != .lava;
}

pub fn fits(g: Grid, x: i32, y: i32) bool {
    for ([_]i32{ 0, 1, 2 }) |up| {
        if (!passable(g, x, y - up) or !passable(g, x + 1, y - up)) return false;
    }
    return true;
}

fn holds(g: Grid, x: i32, y: i32) bool {
    return x >= 0 and y >= 0 and x < g.w and y < g.h and (g.at(x, y).mat.flags().solid or g.rests(x, y));
}

pub fn standable(g: Grid, x: i32, y: i32) bool {
    return fits(g, x, y) and (holds(g, x, y + 1) or holds(g, x + 1, y + 1));
}

/// Memory for rooms of up to `max` tiles.
pub fn Flood(comptime max: usize) type {
    return struct {
        const Self = @This();
        const Spot = struct { i: u16, up: u8, side: u8 };

        fits: std.StaticBitSet(max),
        stands: std.StaticBitSet(max),
        /// Tiles that can be visited, named by the body's bottom left tile.
        visited: std.StaticBitSet(max),
        seen: [max]u32,
        stack: [max * states]Spot,
        len: usize,
        w: i32,
        h: i32,

        pub fn run(f: *Self, g: Grid, from_x: i32, from_y: i32) void {
            f.survey(g);
            f.walk(from_x, from_y);
        }

        /// Looks at the tiles once, for any number of walks.
        pub fn survey(f: *Self, g: Grid) void {
            f.w = g.w;
            f.h = g.h;
            f.fits = .empty;
            f.stands = .empty;
            var y: i32 = 0;
            while (y < g.h) : (y += 1) {
                var x: i32 = 0;
                while (x < g.w) : (x += 1) {
                    if (!fits(g, x, y)) continue;
                    const i: usize = @intCast(y * g.w + x);
                    f.fits.set(i);
                    if (holds(g, x, y + 1) or holds(g, x + 1, y + 1) or g.at(x, y).fluid == .water or
                        g.at(x, y).mat == .ladder or g.at(x + 1, y).mat == .ladder) f.stands.set(i);
                }
            }
        }

        pub fn walk(f: *Self, from_x: i32, from_y: i32) void {
            _ = f.search(from_x, from_y, &.{});
        }

        /// Whether a walk from here gets to all of these tiles. Looks no further once it has.
        pub fn connects(f: *Self, from_x: i32, from_y: i32, goals: []const u16) bool {
            return f.search(from_x, from_y, goals);
        }

        fn search(f: *Self, from_x: i32, from_y: i32, goals: []const u16) bool {
            var met: usize = 0;
            const n: usize = @intCast(f.w * f.h);
            f.visited = .empty;
            @memset(f.seen[0..n], 0);
            f.len = 0;
            f.push(from_x, from_y, 0, 0);
            for (0..n * states) |_| {
                while (met < goals.len and f.visited.isSet(goals[met])) met += 1;
                if (f.len == 0 or (goals.len > 0 and met == goals.len)) break;
                f.len -= 1;
                const s = f.stack[f.len];
                const x = @mod(@as(i32, s.i), f.w);
                const y = @divTrunc(@as(i32, s.i), f.w);
                // Something better may have come by since this was put on the stack.
                if (f.seen[s.i] & better[state(s)] & ~(@as(u32, 1) << @intCast(state(s))) != 0) continue;
                // The strongest go last, to be taken first.
                f.push(x, y + 1, 0, s.side);
                if (s.side > 0) {
                    f.push(x - 1, y, s.up, s.side - 1);
                    f.push(x + 1, y, s.up, s.side - 1);
                }
                if (s.up > 0) f.push(x, y - 1, s.up - 1, s.side);
                if (f.stands.isSet(s.i)) {
                    f.push(x - 1, y - 1, rise, drift);
                    f.push(x + 1, y - 1, rise, drift);
                }
            }
            return met == goals.len;
        }

        fn push(f: *Self, x: i32, y: i32, up: u8, side: u8) void {
            if (x < 0 or y < 0 or x >= f.w or y >= f.h) return;
            const i: u16 = @intCast(y * f.w + x);
            if (!f.fits.isSet(i)) return;
            const s: Spot = if (f.stands.isSet(i)) .{ .i = i, .up = rise, .side = drift } else .{ .i = i, .up = up, .side = side };
            if (f.seen[i] & better[state(s)] != 0) return;
            f.seen[i] |= @as(u32, 1) << @intCast(state(s));
            f.visited.set(i);
            f.stack[f.len] = s;
            f.len += 1;
        }

        fn state(s: Spot) u8 {
            return s.up * (drift + 1) + s.side;
        }

        pub fn reaches(f: *const Self, x: i32, y: i32) bool {
            return f.visited.isSet(@intCast(y * f.w + x));
        }
    };
}

//! How far every tile of a room is from one player, for creatures that hunt without seeing them.
const std = @import("std");
const grid = @import("grid.zig");
const math = @import("math.zig");
const Field = @import("Field.zig");
const Vec2 = @import("Vec2.zig").Vec2;

const Trail = @This();

/// Whatever oozes needs a corridor four tiles high, flows diagonally and climbs anything within reach. Its tile is the
/// third of those four.
/// Crawling takes the same room, but holds on to the wall behind it, so it goes anywhere.
pub const Gait = enum(u2) { ground, air, ooze, crawl };
/// Trails a room keeps. Only the unoxcyte oozes and crawls, never both at once, so those share the last.
pub const gaits = 3;
pub const Step = struct { x: i32, y: i32 };

const far = std.math.maxInt(u16);
/// How many tiles something on the ground can jump.
const leap = 4;
/// Wider than the rim of any search in a room. What does not fit is left unexplored.
const queue_len = 4096;
/// How far from a player in a space too small for it something oozing will wait.
const ooze_reach = 7;

/// Whom this leads to.
goal: u32 = 0,
/// The tick after which it is out of date.
until: u32 = 0,
dist: []u16 = &.{},

const around = [8]Step{
    .{ .x = 0, .y = -1 },  .{ .x = -1, .y = 0 }, .{ .x = 1, .y = 0 },  .{ .x = 0, .y = 1 },
    .{ .x = -1, .y = -1 }, .{ .x = 1, .y = -1 }, .{ .x = -1, .y = 1 }, .{ .x = 1, .y = 1 },
};

fn oozing(gait: Gait) bool {
    return gait == .ooze or gait == .crawl;
}

fn ways(gait: Gait) []const Step {
    return if (oozing(gait)) &around else around[0..4];
}

/// Room for the middle of a creature, whose feet are a tile lower.
fn open(f: *const Field, x: i32, y: i32) bool {
    if (!f.contains(x, y)) return false;
    const c = f.at(x, y);
    return !c.mat.flags().solid and c.fluid != .lava and !f.solid(x, y - 1);
}

/// Whether something without wings can be this high up.
fn reachable(f: *const Field, x: i32, y: i32) bool {
    const c = f.at(x, y);
    if (c.fluid == .water or c.mat == .ladder) return true;
    for (1..leap + 2) |k| {
        const m = f.at(x, y + @as(i32, @intCast(k))).mat;
        if (m.flags().solid or m.flags().one_way or m == .ladder) return true;
    }
    return false;
}

/// Whether an oozing body has room at a tile.
pub fn roomy(f: *const Field, x: i32, y: i32) bool {
    if (!f.contains(x, y - 2) or !f.contains(x, y + 1)) return false;
    for (0..4) |k| {
        const c = f.at(x, y + 1 - @as(i32, @intCast(k)));
        if (c.mat.flags().solid or c.fluid == .lava) return false;
    }
    return true;
}

/// Whether something oozing lies on something, or floats.
pub fn rests(f: *const Field, x: i32, y: i32) bool {
    const m = f.at(x, y + 2).mat;
    return m.flags().solid or m.flags().one_way or m == .ladder or f.at(x, y).fluid == .water;
}

/// Whether something oozing lies on something or has a wall or ladder beside it to climb.
pub fn clings(f: *const Field, x: i32, y: i32) bool {
    if (rests(f, x, y)) return true;
    var ny = y - 2;
    while (ny <= y + 1) : (ny += 1) {
        var nx = x - 2;
        while (nx <= x + 2) : (nx += 1) {
            const m = f.at(nx, ny).mat;
            if (m.flags().solid or m == .ladder) return true;
        }
    }
    return false;
}

/// The point an oozing body at a tile is centred on.
pub fn middle(s: Step) Vec2 {
    return .init((math.float(s.x) + 0.5) * grid.tile, math.float(s.y) * grid.tile);
}

/// The tile nearest to a point that an oozing body has room at.
pub fn nearestRoomy(f: *const Field, at: Vec2, within: i32) ?Step {
    const cx = grid.tileOf(at.x);
    const cy = math.round(at.y / grid.tile);
    var best: ?Step = null;
    var least: i32 = std.math.maxInt(i32);
    var y = cy - within;
    while (y <= cy + within) : (y += 1) {
        var x = cx - within;
        while (x <= cx + within) : (x += 1) {
            const d = (x - cx) * (x - cx) + (y - cy) * (y - cy);
            if (d >= least or !roomy(f, x, y)) continue;
            least = d;
            best = .{ .x = x, .y = y };
        }
    }
    return best;
}

fn fits(f: *const Field, gait: Gait, x: i32, y: i32) bool {
    return if (oozing(gait)) roomy(f, x, y) else open(f, x, y);
}

fn holds(f: *const Field, gait: Gait, x: i32, y: i32) bool {
    return switch (gait) {
        .ground => reachable(f, x, y),
        .air, .crawl => true,
        .ooze => clings(f, x, y),
    };
}

/// How many steps it is from here, or null where there is no way.
pub fn distance(t: *const Trail, f: *const Field, p: Step) ?u16 {
    if (!f.contains(p.x, p.y)) return null;
    const d = t.dist[f.index(p.x, p.y)];
    return if (d == far) null else d;
}

/// Searches outwards from the goal, so every step is one a creature takes the other way.
pub fn update(t: *Trail, f: *const Field, gait: Gait, goal: u32, at: Vec2, until: u32) void {
    t.goal = goal;
    t.until = until;
    @memset(t.dist, far);
    var queue: [queue_len]u16 = undefined;
    var head: usize = 0;
    var tail: usize = 1;
    var x0 = std.math.clamp(grid.truncTile(at.x), 0, f.w - 1);
    var y0 = std.math.clamp(grid.truncTile(at.y), 0, f.h - 1);
    if (oozing(gait)) {
        const near = nearestRoomy(f, at, ooze_reach) orelse return;
        x0 = near.x;
        y0 = near.y;
    }
    // Without wings, waits below someone who is in the air.
    if (gait != .air) for (0..@intCast(f.h)) |_| {
        if (holds(f, gait, x0, y0) or !fits(f, gait, x0, y0 + 1)) break;
        y0 += 1;
    };
    queue[0] = f.index(x0, y0);
    t.dist[queue[0]] = 0;
    // Every tile is queued at most once.
    for (0..t.dist.len) |_| {
        if (head == tail) break;
        const i: i32 = queue[head % queue_len];
        head += 1;
        const x = @mod(i, f.w);
        const y = @divTrunc(i, f.w);
        const here = holds(f, gait, x, y);
        for (ways(gait)) |a| {
            const nx = x + a.x;
            const ny = y + a.y;
            if (!f.contains(nx, ny)) continue;
            const n = f.index(nx, ny);
            if (t.dist[n] != far or !fits(f, gait, nx, ny)) continue;
            // Down is always possible, up and across only near something to stand on.
            if (a.y >= 0 and !(if (a.y > 0) here else holds(f, gait, nx, ny))) continue;
            if (tail - head == queue_len) continue;
            t.dist[n] = t.dist[@intCast(i)] + 1;
            queue[tail % queue_len] = n;
            tail += 1;
        }
    }
}

/// The tile some steps closer to the goal, or null where there is no way.
pub fn ahead(t: *const Trail, f: *const Field, gait: Gait, from: Step, steps: usize) ?Step {
    if (t.distance(f, from) == null) return null;
    var p = from;
    for (0..steps) |_| {
        var best = t.dist[f.index(p.x, p.y)];
        var next = p;
        for (ways(gait)) |a| {
            const n: Step = .{ .x = p.x + a.x, .y = p.y + a.y };
            if (!f.contains(n.x, n.y) or t.dist[f.index(n.x, n.y)] >= best) continue;
            best = t.dist[f.index(n.x, n.y)];
            next = n;
        }
        p = next;
    }
    return p;
}

/// Of the tiles next to this one that are closer to the goal, the one most in line with it, or null where there is no way.
pub fn towards(t: *const Trail, f: *const Field, gait: Gait, from: Step, goal: Vec2) ?Step {
    const here = t.distance(f, from) orelse return null;
    var next = from;
    var least = std.math.inf(f32);
    for (ways(gait)) |a| {
        const n: Step = .{ .x = from.x + a.x, .y = from.y + a.y };
        if ((t.distance(f, n) orelse continue) >= here) continue;
        const left = middle(n).dist(goal);
        if (left >= least) continue;
        least = left;
        next = n;
    }
    return next;
}

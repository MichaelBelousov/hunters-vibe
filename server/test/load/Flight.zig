//! Bullets flying straight through a room, and whom they hit. Run once with what really happens and once with what a
//! client can tell from the pictures it gets, to see how often the client is wrong.
const std = @import("std");
const sim = @import("sim");
const Vec2 = sim.Vec2;

const Flight = @This();

const dt = sim.player.dt;
pub const nobody = std.math.maxInt(u16);
/// Has not hit anything yet.
pub const flying = nobody - 1;
/// The client never heard of it.
pub const unseen = nobody - 2;

pub const Bullet = struct {
    /// The same in both flights.
    id: u32,
    owner: u16,
    pos: Vec2,
    vel: Vec2,
    half: f32,
    life: f32,
    gravity: f32,
    damage: f32,
};

size: Vec2,
bullets: std.ArrayList(Bullet) = .empty,
/// Lost by each player since last asked.
damage: []f32,

/// Moves every bullet by one tick among players standing at `positions`. Writes whom each one that ended hit, if anyone.
/// Those who are `safe` stop bullets without being hurt.
pub fn step(f: *Flight, positions: []const Vec2, safe: []const bool, hits: []u16) void {
    var i: usize = 0;
    while (i < f.bullets.items.len) {
        const b = &f.bullets.items[i];
        b.life -= dt;
        if (b.life > 0) {
            b.vel.y += b.gravity * dt;
            const way = b.vel.scale(dt);
            const victim = first(b, way, positions);
            b.pos = b.pos.add(way);
            const inside = b.pos.x > sim.grid.tile and b.pos.y > sim.grid.tile and b.pos.x < f.size.x - sim.grid.tile and b.pos.y < f.size.y - sim.grid.tile;
            if (victim == nobody and inside) {
                i += 1;
                continue;
            }
            hits[b.id] = victim;
            if (victim != nobody and !safe[victim]) f.damage[victim] += b.damage;
        } else hits[b.id] = nobody;
        _ = f.bullets.swapRemove(i);
    }
}

fn first(b: *const Bullet, way: Vec2, positions: []const Vec2) u16 {
    const half = sim.player.half.add(.splat(b.half));
    var best: f32 = 1;
    var victim: u16 = nobody;
    for (positions, 0..) |p, i| {
        if (i == b.owner) continue;
        const d = p.sub(b.pos);
        if (@abs(d.x) > half.x + @abs(way.x) or @abs(d.y) > half.y + @abs(way.y)) continue;
        var from: f32 = 0;
        var to: f32 = best;
        for ([_][3]f32{ .{ d.x, way.x, half.x }, .{ d.y, way.y, half.y } }) |axis| {
            const at, const v, const h = axis;
            if (@abs(v) < 1e-6) {
                if (@abs(at) > h) to = -1;
                continue;
            }
            from = @max(from, @min((at - h) / v, (at + h) / v));
            to = @min(to, @max((at - h) / v, (at + h) / v));
        }
        if (from > to) continue;
        best = from;
        victim = @intCast(i);
    }
    return victim;
}

test "a bullet hits the first player in its way, unless it runs out before" {
    const gpa = std.testing.allocator;
    var damage: [3]f32 = @splat(0);
    var f: Flight = .{ .size = .init(500, 100), .damage = &damage };
    defer f.bullets.deinit(gpa);
    const positions = [_]Vec2{ .init(20, 50), .init(200, 50), .init(150, 50) };
    var hits: [2]u16 = @splat(flying);
    for ([_]f32{ 1, 0.1 }, 0..) |life, id| try f.bullets.append(gpa, .{ .id = @intCast(id), .owner = 0, .pos = .init(20, 50), .vel = .init(470, 0), .half = 1, .life = life, .gravity = 0, .damage = 6 });
    const bullet = f.bullets.items[0];
    for (0..60) |_| f.step(&positions, &.{ false, false, false }, &hits);
    try std.testing.expectEqual([2]u16{ 2, nobody }, hits);
    try std.testing.expectEqual([3]f32{ 0, 0, 6 }, damage);
    try std.testing.expectEqual(0, f.bullets.items.len);

    hits[0] = flying;
    try f.bullets.append(gpa, bullet);
    for (0..60) |_| f.step(&positions, &.{ false, false, true }, &hits);
    try std.testing.expectEqual(2, hits[0]);
    try std.testing.expectEqual(6, damage[2]);
}

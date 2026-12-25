//! The Ledger, at the core of every world. It only fights the owner of the world it is in.
const std = @import("std");
const grid = @import("grid.zig");
const math = @import("math.zig");
const combat = @import("combat.zig");
const entity = @import("entity.zig");
const Room = @import("Room.zig");
const Vec2 = @import("Vec2.zig").Vec2;
const Ent = entity.Ent;
const Move = entity.BossMove;

const dt = Room.dt;
const tile: f32 = grid.tile;
const floor_row = 27;
const beam_time: f32 = 3.2;
const floor_time: f32 = 2.2;

const scripts = [3][]const Move{
    &.{ .fan, .floor, .fan, .drones },
    &.{ .beam, .fan, .floor, .seekers, .drones },
    &.{ .beam, .seekers, .floor, .fan },
};

pub fn spawn(r: *Room, feet: Vec2) void {
    _ = r.add(.{ .kind = .boss, .pos = .init(feet.x, 15 * tile), .half = .splat(15), .hp = 1100, .max_hp = 1100, .data = .{ .boss = .{} } });
    const cx = feet.x - 4;
    for ([3]Vec2{ .init(cx - 74, 13 * tile), .init(cx, 7 * tile), .init(cx + 74, 13 * tile) }, 0..) |at, i| {
        _ = r.add(.{ .kind = .bank, .sub = @intCast(i), .pos = at, .half = .init(10, 12), .hp = 200, .max_hp = 200 });
    }
}

fn announce(r: *Room, kind: entity.Notice.Kind_) void {
    for (r.ents()) |*e| {
        if (e.kind == .player) r.notify(e, kind, .weapon, 0, 0);
    }
}

pub fn tick(r: *Room, e: *Ent) void {
    const b = &e.data.boss;
    var owner = false;
    var living: usize = 0;
    var banks: usize = 0;
    var animals: usize = 0;
    for (r.ents()) |*o| {
        if (o.kind == .creature) animals += 1;
        if (o.kind == .bank and !o.dead) banks += 1;
        if (o.dead) continue;
        const p = r.playerOf(o) orelse continue;
        living += 1;
        if (p.at_home) owner = true;
    }
    if (b.move == .dormant) {
        if (!owner) return;
        b.move = .idle;
        b.t = 2;
        return announce(r, .boss_awake);
    }
    if (!owner) {
        b.move = .dormant;
        e.hp = @min(e.max_hp, e.hp + e.max_hp * 0.25);
        return;
    }
    const phase: u8 = if (banks > 0) 1 else if (e.hp > e.max_hp * 0.4) 2 else 3;
    if (phase != b.phase) {
        b.phase = phase;
        r.emit(.pulse, e.pos, .init(120, 0), 0);
        announce(r, if (phase == 2) .boss_open else .boss_enraged);
    }
    b.open = phase > 1;
    b.t -= dt;
    const t = nthLiving(r, (b.step + r.tick_count / 60) % living);

    switch (b.move) {
        .dormant => unreachable,
        .idle => {
            if (b.t > 0) return;
            const script = scripts[phase - 1];
            b.move = script[b.step % script.len];
            b.step += 1;
            b.t = switch (b.move) {
                .beam => beam_time,
                .floor => floor_time,
                .fan => 1.4,
                else => 0.8,
            };
            return;
        },
        .fan => if (r.tick_count % @as(u32, if (phase == 3) 16 else 24) == 0) {
            const a = t.pos.sub(e.pos).angle();
            const n: i32 = if (phase == 1) 1 else 2;
            var k = -n;
            while (k <= n) : (k += 1) {
                _ = combat.shoot(r, e.ref(), .orb, e.pos, Vec2.polar(a + math.float(k) * 0.24).scale(125), 11, .energy, .{ .life = 4 });
            }
        },
        .floor => tickFloor(r, e),
        .beam => tickSweep(r, e),
        .seekers => if (r.tick_count % 12 == 0) {
            _ = combat.shoot(r, e.ref(), .seeker, e.pos.sub(.init(0, 14)), .init(r.rng.range(-90, 90), -80), 15, .blast, .{ .life = 5 });
        },
        .drones => if (b.t < 0.4 and b.t + dt >= 0.4 and animals < 2 + @as(usize, phase)) {
            for ([2]f32{ -40, 40 }) |x| {
                const d = r.spawnCreature(.sentry, e.pos.add(.init(x, 10)), false);
                d.hp = 40;
                d.max_hp = 40;
                r.emit(.teleport, d.pos, .zero, 0);
            }
        },
    }
    if (b.t <= 0) {
        b.move = .idle;
        b.t = if (phase == 3) 0.5 else 1.1;
    }
}

fn nthLiving(r: *Room, n: usize) *Ent {
    var left = n;
    for (r.ents()) |*e| {
        if (e.kind != .player or e.dead) continue;
        if (left == 0) return e;
        left -= 1;
    }
    unreachable;
}

/// Alternating floor plates charge up and then discharge. Water on the floor carries the charge everywhere.
fn tickFloor(r: *Room, e: *Ent) void {
    const b = &e.data.boss;
    const live = b.t < 0.9;
    const floor = floor_row * tile;
    if (r.tick_count % 4 == 0) for (0..6) |i| {
        if ((i + b.step) % 2 != 0) continue;
        const x = 8 * tile + math.float(i) * 8 * tile;
        r.emit(if (live) .arc else .warn, .init(x, floor - 2), .init(x + 8 * tile, floor - 2), 1);
        if (live and r.rng.chance(0.2)) combat.electrify(r, .init(x + 32, floor - 4), 4, e.ref(), 0.5);
    };
    if (!live) return;
    for (r.ents()) |*p| {
        if (p.kind != .player or p.pos.y + p.half.y <= floor - 6 or p.pos.x <= 8 * tile) continue;
        const plate: u32 = @intCast(math.int((p.pos.x - 8 * tile) / (8 * tile)));
        if ((plate + b.step) % 2 == 0) _ = r.hurt(p, 30 * dt, .shock, e.ref(), .zero);
    }
}

fn beamAngle(step: u32, t: f32) f32 {
    const pi: f32 = std.math.pi;
    return if (step & 1 == 0) pi * (0.06 + 0.88 * t) else pi * (0.94 - 0.88 * t);
}

const Hunters = struct {
    r: *Room,

    pub fn hits(f: Hunters, e: *const Ent) bool {
        const p = f.r.playerOf(e) orelse return false;
        return !e.dead and !(p.move.dash_time > 0);
    }
};

fn tickSweep(r: *Room, e: *Ent) void {
    const b = &e.data.boss;
    const t = 1 - b.t / beam_time;
    const live = t > 0.22;
    const sweep = if (live) (t - 0.22) / 0.78 else 0;
    for (0..if (b.phase == 3) 2 else 1) |k| {
        const dir: Vec2 = .polar(beamAngle(b.step + @as(u32, @intCast(k)), sweep));
        const hit = combat.trace(r, e.pos, dir, 600, if (live) 1 else 0, Hunters{ .r = r });
        r.emit(if (live) .beam else .warn, e.pos, hit.pos, 255);
        if (live) if (hit.ent) |p| {
            _ = r.hurt(p, 55 * dt, .energy, e.ref(), .zero);
        };
    }
}

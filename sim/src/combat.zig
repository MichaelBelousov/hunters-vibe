//! Shots, explosions, beams, lightning and blades.
const std = @import("std");
const grid = @import("grid.zig");
const math = @import("math.zig");
const defs = @import("defs.zig");
const creatures = @import("creatures.zig");
const body = @import("body.zig");
const entity = @import("entity.zig");
const gadgets = @import("gadgets.zig");
const CellSim = @import("CellSim.zig");
const Room = @import("Room.zig");
const Bag = @import("Bag.zig");
const Rng = @import("Rng.zig");
const Buttons = @import("player.zig").Buttons;
const Vec2 = @import("Vec2.zig").Vec2;
const Ent = entity.Ent;
const Player = entity.Player;
const Ref = entity.Ref;
const Weapon = Bag.Weapon;

const dt = Room.dt;
const tile: f32 = grid.tile;
const max_trace_steps = 512;
const huge = std.math.floatMax(f32);

pub const TraceHit = struct {
    pos: Vec2,
    normal: Vec2 = .zero,
    ent: ?*Ent = null,
    x: i32 = 0,
    y: i32 = 0,
    is_tile: bool = false,
    dist: f32,
};

/// Distance along a ray to a box, or null if it misses.
pub fn rayBox(from: Vec2, dir: Vec2, center: Vec2, half: Vec2) ?f32 {
    var t0: f32 = 0;
    var t1: f32 = huge;
    for ([2][4]f32{ .{ from.x, dir.x, center.x, half.x }, .{ from.y, dir.y, center.y, half.y } }) |axis| {
        const o, const d, const c, const h = axis;
        if (@abs(d) < 1e-6) {
            if (@abs(o - c) > h) return null;
            continue;
        }
        const a = (c - h - o) / d;
        const b = (c + h - o) / d;
        t0 = @max(t0, @min(a, b));
        t1 = @min(t1, @max(a, b));
        if (t0 > t1) return null;
    }
    return t0;
}

pub fn shootable(e: *const Ent, owner: Ref) bool {
    if (e.dead or (e.uid == owner.uid)) return false;
    if (e.is(.burrower) and e.data.creature.hidden) return false;
    if (!owner.isNone()) {
        if (owner.kind == .creature and e.kind == .creature and owner.sub == e.sub) return false;
        if (owner.kind == .boss) return e.kind == .player;
    }
    return switch (e.kind) {
        .player, .creature, .flora, .crate, .boss, .bank, .lock => true,
        else => false,
    };
}

pub fn traceTiles(r: *const Room, from: Vec2, dir: Vec2, range: f32) TraceHit {
    var x = grid.tileOf(from.x);
    var y = grid.tileOf(from.y);
    const sx: i32 = if (dir.x > 0) 1 else -1;
    const sy: i32 = if (dir.y > 0) 1 else -1;
    const dx = if (@abs(dir.x) < 1e-6) huge else tile / @abs(dir.x);
    const dy = if (@abs(dir.y) < 1e-6) huge else tile / @abs(dir.y);
    var tx = if (dx == huge) huge else (if (sx > 0) math.float(x + 1) * tile - from.x else from.x - math.float(x) * tile) / @abs(dir.x);
    var ty = if (dy == huge) huge else (if (sy > 0) math.float(y + 1) * tile - from.y else from.y - math.float(y) * tile) / @abs(dir.y);
    var t: f32 = 0;
    var n = dir.neg();
    for (0..max_trace_steps) |_| {
        if (r.field.solid(x, y)) return .{ .pos = from.add(dir.scale(t)), .normal = n, .x = x, .y = y, .is_tile = true, .dist = t };
        if (tx < ty) {
            t = tx;
            tx += dx;
            x += sx;
            n = .init(math.float(-sx), 0);
        } else {
            t = ty;
            ty += dy;
            y += sy;
            n = .init(0, math.float(-sy));
        }
        if (t >= range) break;
    }
    return .{ .pos = from.add(dir.scale(range)), .dist = range };
}

/// First tile or entity along a ray. `filter` decides which entities count through `hits(entity)`.
pub fn trace(r: *Room, from: Vec2, dir: Vec2, range: f32, fat: f32, filter: anytype) TraceHit {
    var hit = traceTiles(r, from, dir, range);
    for (r.ents()) |*e| {
        if (!filter.hits(e)) continue;
        const d = rayBox(from, dir, e.pos, e.half.add(.splat(fat))) orelse continue;
        if (d > hit.dist) continue;
        hit = .{ .pos = from.add(dir.scale(d)), .dist = d, .ent = e, .normal = dir.neg() };
    }
    return hit;
}

/// Anything the owner's shots can hit.
pub const Targets = struct {
    owner: Ref,

    pub fn hits(f: Targets, e: *const Ent) bool {
        return shootable(e, f.owner);
    }
};

pub fn sees(r: *const Room, a: Vec2, b: Vec2) bool {
    const d = b.sub(a);
    const len = d.len();
    return len < 1 or traceTiles(r, a, .init(d.x / len, d.y / len), len).dist >= len - 1;
}

const ShootOptions = struct { life: f32 = 2, gravity: f32 = 0, alt: bool = false };

pub fn shoot(r: *Room, owner: Ref, kind: entity.ShotKind, at: Vec2, vel: Vec2, damage: f32, t: defs.DamageType, o: ShootOptions) *Ent {
    const half: f32 = switch (kind) {
        .bomb, .napalm, .grenade, .mine, .swap, .flame => 3,
        .missile, .seeker, .orb, .disc => 2.5,
        else => 1,
    };
    return r.add(.{
        .kind = .shot,
        .sub = @backingInt(kind),
        .pos = at,
        .vel = vel,
        .half = .splat(half),
        .angle = vel.angle(),
        .data = .{ .shot = .{ .owner = owner, .damage = damage, .type = t, .life = o.life, .gravity = o.gravity, .alt = o.alt } },
    });
}

fn hitsOrdnance(s: *const Ent, e: *const Ent) bool {
    switch (s.shotKind().?) {
        .bullet, .pellet, .bolt, .orb, .disc, .swap, .flame, .ember, .shard => {},
        else => return false,
    }
    const kind = e.shotKind() orelse return false;
    if (e.dead) return false;
    return e.isOrdnance() or ((kind == .missile or kind == .seeker) and !e.data.shot.owner.eql(s.data.shot.owner));
}

/// What a shot in flight runs into.
const InFlight = struct {
    shot: *const Ent,

    fn hits(f: InFlight, e: *const Ent) bool {
        const s = &f.shot.data.shot;
        const passes = switch (f.shot.shotKind().?) {
            .bomb, .mine => true,
            .grenade => s.alt,
            else => false,
        };
        return (shootable(e, s.owner) and !passes) or hitsOrdnance(f.shot, e) or
            (f.shot.shotKind() == .napalm and !e.dead and e.shotKind() == .grenade);
    }
};

pub fn fly(r: *Room, e: *Ent) void {
    const s = &e.data.shot;
    const kind = e.shotKind().?;
    s.life -= dt;
    if (s.fuse >= 0) {
        s.fuse -= dt;
        if (s.fuse <= 0) return detonate(r, e, .{});
    }
    if (gadgets.mineTripped(r, e)) return detonate(r, e, .{});
    if (s.stuck) {
        const on_floor = r.field.solid(grid.truncTile(e.pos.x), grid.truncTile(e.pos.y + 5));
        if (on_floor or body.overlaps(r.field.view(), e.pos, e.half.add(.splat(1.5)))) return;
        s.stuck = false;
    }
    if (s.life <= 0) {
        const owner = s.owner.orElse(e.ref());
        switch (kind) {
            .missile, .seeker => explode(r, e.pos, 24, s.damage, owner, false),
            .napalm => splashNapalm(r, e),
            .grenade => detonate(r, e, .{}),
            .wall_seed => gadgets.raiseWall(r, e, e.pos, .zero),
            .bomb, .mine => {
                s.life = 1;
                return;
            },
            else => {},
        }
        e.dead = true;
        return;
    }
    if (kind == .missile or kind == .seeker) home(r, e);

    const cell = r.field.view().atPos(e.pos);
    const wet = cell.fluid == .water;
    if (wet and (kind == .napalm or kind == .flame)) {
        r.emit(.steam, e.pos, .zero, 0);
        e.dead = true;
        return;
    }
    if (wet and kind == .ice_shard) {
        r.field.setMat(grid.truncTile(e.pos.x), grid.truncTile(e.pos.y), .ice);
        e.dead = true;
        return;
    }
    if (cell.fluid == .lava and e.isOrdnance()) return detonate(r, e, .{});
    if (kind == .grenade and (cell.fire > 0 or r.field.view().atPos(e.pos.add(.init(0, 5))).fire > 0)) return detonate(r, e, .{ .fiery = true });
    e.vel.y += s.gravity * dt;
    if (wet) e.vel = e.vel.scale(if (kind == .bullet or kind == .pellet or kind == .disc) 0.93 else 0.98);
    e.angle = e.vel.angle();

    const dist = e.vel.len() * dt;
    if (!(dist >= 0.001)) return;
    const dir = e.vel.normalized();
    const hit = trace(r, e.pos, dir, dist, e.half.x, InFlight{ .shot = e });
    if (hit.ent == null and !hit.is_tile) {
        e.pos = e.pos.add(dir.scale(dist));
        if (e.pos.x < 0 or e.pos.y < 0 or e.pos.x > r.width() or e.pos.y > r.height()) e.dead = true;
        return;
    }
    impact(r, e, hit, dir);
}

fn impact(r: *Room, e: *Ent, hit: TraceHit, dir: Vec2) void {
    const s = &e.data.shot;
    e.pos = hit.pos;
    if (e.shotKind() == .swap and s.owner.kind == .player) {
        if (hit.ent) |o| {
            e.dead = true;
            if (o.kind != .shot) _ = r.hurt(o, s.damage, s.type, s.owner, .zero);
            if (r.resolve(s.owner)) |swapper| _ = gadgets.swapPlaces(r, swapper, o, if (s.alt) 1 else 0.35);
            return;
        }
    }
    if (hit.ent) |o| if (o.kind == .shot) {
        detonate(r, o, .{ .fiery = s.type == .fire });
        e.dead = true;
        return;
    };
    // Just short of whatever was hit.
    const near_x = grid.truncTile(e.pos.x - dir.x * 3);
    const near_y = grid.truncTile(e.pos.y - dir.y * 3);
    switch (e.shotKind().?) {
        .missile, .seeker => {
            e.dead = true;
            return explode(r, e.pos.sub(dir.scale(2)), 26, s.damage, s.owner.orElse(e.ref()), false);
        },
        .napalm => {
            e.pos = e.pos.sub(dir.scale(2));
            return splashNapalm(r, e);
        },
        .grenade => return gadgets.bounceGrenade(r, e, hit, dir),
        .disc => if (hit.ent == null) return gadgets.bounceDisc(r, e, hit),
        .wall_seed => {
            e.dead = true;
            return gadgets.raiseWall(r, e, e.pos.sub(dir.scale(3)), if (hit.ent == null) hit.normal else dir.neg());
        },
        .flame => if (hit.ent == null) {
            e.dead = true;
            r.cells.melt(&r.field, hit.x, hit.y);
            CellSim.ignite(&r.field, hit.x, hit.y, 90);
            CellSim.ignite(&r.field, near_x, near_y, 50);
            return;
        },
        .bomb, .mine => {
            s.stuck = true;
            e.vel = .zero;
            e.pos = e.pos.sub(dir.scale(2));
            return;
        },
        .ember => CellSim.ignite(&r.field, near_x, near_y, 40),
        else => {},
    }
    e.dead = true;
    if (hit.ent) |o| {
        if (o.kind != .creature or o.is(.bulwark)) r.emit(.spark, e.pos, .zero, 0) else r.emit(.blood, e.pos, dir, 0);
        if (s.bounces >= 3) gadgets.announce(r, .carom, o.pos);
        _ = r.hurt(o, s.damage, s.type, s.owner, dir.scale(@min(60, s.damage * 5)));
        if (s.type == .fire) o.burn = @max(o.burn, 1.5);
        return;
    }
    r.emit(.spark, e.pos, .zero, 0);
    chipTile(r, hit.x, hit.y, s.damage, s.type);
}

pub fn chipTile(r: *Room, x: i32, y: i32, damage: f32, t: defs.DamageType) void {
    const m = r.field.at(x, y).mat;
    const k: f32 = switch (m) {
        .glass, .moss => 1,
        .dirt, .ice, .flesh => 0.5,
        else => 0.12,
    };
    if (r.field.damage(x, y, damage * k)) r.emit(.shatter, grid.center(x, y), .zero, @backingInt(m));
    if (t == .fire) CellSim.ignite(&r.field, x, y, 90);
}

/// Seekers follow heat: burning targets look several times closer than cold ones, and open fire can decoy them.
fn home(r: *Room, e: *Ent) void {
    const s = &e.data.shot;
    const seeker = e.shotKind() == .seeker;
    var target = r.resolve(s.target);
    if (target == null or target.?.dead or r.tick_count % 12 == 0) {
        var best: f32 = 230;
        target = null;
        for (r.ents()) |*o| {
            if (o.uid == s.owner.uid or o.dead or (seeker and o.kind != .player)) continue;
            switch (o.data) {
                .player => {},
                .creature => |c| if (c.hidden or (!creatures.isAngry(o) and o.burn <= 0)) continue,
                .boss => |b| if (!b.open) continue,
                else => if (o.kind != .bank and o.kind != .lock) continue,
            }
            const d = o.pos.dist(e.pos) * @as(f32, if (o.burn > 0) 0.25 else 1);
            if (d >= best or !sees(r, e.pos, o.pos)) continue;
            best = d;
            target = o;
        }
        s.target = if (target) |o| o.ref() else .none;
    }
    const speed = @min(@as(f32, if (seeker) 130 else 260), e.vel.len() + 260 * dt);
    var dir = e.vel.normalized();
    if (target) |o| if (e.age > 0.12) {
        const want = o.pos.sub(e.pos).add(.init(0.01, 0)).normalized();
        dir = dir.lerp(want, if (seeker) 0.045 else 0.13).normalized();
    };
    e.vel = dir.scale(speed);
}

fn splashNapalm(r: *Room, e: *Ent) void {
    const s = e.data.shot;
    e.dead = true;
    r.emit(.fireball, e.pos, .init(22, 0), 0);
    spreadFire(r, e.pos, if (s.alt) 40 else 30, 230);
    for (r.ents()) |*o| {
        if (o.shotKind() == .grenade and o.pos.dist(e.pos) < 30) detonate(r, o, .{ .fiery = true });
    }
    for (r.ents()) |*o| {
        if (!shootable(o, s.owner) or o.pos.dist(e.pos) >= 30) continue;
        _ = r.hurt(o, s.damage, .fire, s.owner, .zero);
        if (o.wet <= 0) o.burn = 4;
    }
}

pub fn spreadFire(r: *Room, at: Vec2, radius: f32, ticks: i32) void {
    var disc = r.tilesWithin(at, radius);
    while (disc.next()) |t| {
        const flags = r.field.at(t.x, t.y).mat.flags();
        const catches = if (flags.solid) flags.flammable else r.field.solid(t.x, t.y + 1) or r.field.at(t.x, t.y + 1).mat == .platform;
        if (catches) {
            CellSim.ignite(&r.field, t.x, t.y, ticks);
        } else r.cells.melt(&r.field, t.x, t.y);
    }
}

const DetonateOptions = struct { overcharged: bool = false, fiery: bool = false };

pub fn detonate(r: *Room, e: *Ent, o: DetonateOptions) void {
    if (e.dead) return;
    e.dead = true;
    const s = e.data.shot;
    if (o.overcharged or o.fiery) gadgets.announce(r, if (o.overcharged) .overcharge else .cook_off, e.pos);
    const radius: f32 = if (e.isOrdnance()) 48 else 24;
    explode(r, e.pos, radius * @as(f32, if (o.overcharged) 1.4 else 1), s.damage * @as(f32, if (o.overcharged) 1.3 else 1), s.owner.orElse(e.ref()), o.fiery);
    if (o.overcharged) arcs(r, e.pos, 90, 14, s.owner, 4, null);
}

/// Fire inside the blast turns it into a larger fireball that scatters flames.
pub fn explode(r: *Room, at: Vec2, base_radius: f32, damage: f32, source: Ref, fiery: bool) void {
    var fire = fiery;
    var near = r.tilesWithin(at, base_radius * 0.8);
    while (near.next()) |t| {
        if (r.field.at(t.x, t.y).fire > 0) fire = true;
    }
    const radius = if (fire) base_radius * 1.3 else base_radius;
    r.emit(if (fire) .fireball else .explosion, at, .init(radius, 0), 0);
    var disc = r.tilesWithin(at, radius * 0.85);
    while (disc.next()) |t| {
        const m = r.field.at(t.x, t.y).mat;
        if (!m.flags().solid or !(damage > 0)) continue;
        const fall = 1 - at.dist(grid.center(t.x, t.y)) / (radius * 1.2);
        if (r.field.damage(t.x, t.y, damage * 1.3 * fall) and r.rng.chance(0.4)) r.emit(.shatter, grid.center(t.x, t.y), .zero, @backingInt(m));
    }
    if (fire) spreadFire(r, at, radius, 150);
    for (r.ents()) |*e| {
        if (e.dead) continue;
        const d = @max(0, e.pos.dist(at) - e.half.x);
        if (d > radius) continue;
        const fall = 1 - 0.65 * d / radius;
        if (e.kind == .shot) {
            if (e.isOrdnance() or e.shotKind() == .missile) detonate(r, e, .{});
            continue;
        }
        const away = e.pos.sub(at).add(.init(0, -6));
        const knock: Vec2 = if (away.dot(away) < 0.01) .init(0, -1) else away.normalized();
        if (e.data == .pickup and !e.data.pickup.floating) e.vel = e.vel.add(knock.scale(120).scale(fall));
        const self: f32 = if (e.uid == source.uid) 0.35 else 1;
        _ = r.hurt(e, damage * fall * self, .blast, source, knock.scale(260).scale(fall));
        if (fire and e.wet <= 0 and e.isBody()) e.burn = @max(e.burn, 2.5);
    }
}

const max_jumps = 4;

/// Chain lightning, over at most four jumps. Whatever explosive it reaches ends the chain.
fn arcs(r: *Room, from: Vec2, range: f32, base_damage: f32, owner: Ref, jumps: usize, first: ?*Ent) void {
    var struck: [max_jumps]u32 = undefined;
    var next = first;
    var at = from;
    var damage = base_damage;
    for (0..jumps) |j| {
        if (next == null) {
            var best = range;
            for (r.ents()) |*e| {
                if (std.mem.findScalar(u32, struck[0..j], e.uid) != null) continue;
                if (!(e.isOrdnance() and !e.dead) and !shootable(e, owner)) continue;
                const d = e.pos.dist(at) * @as(f32, if (e.wet > 0) 0.6 else 1);
                if (d >= best or !sees(r, at, e.pos)) continue;
                best = d;
                next = e;
            }
        }
        const e = next orelse return;
        struck[j] = e.uid;
        r.emit(.arc, at, e.pos, 0);
        at = e.pos;
        if (e.kind == .shot) return detonate(r, e, .{ .overcharged = true });
        _ = r.hurt(e, damage, .shock, owner, .zero);
        if (e.is(.sentry)) e.stun = @max(e.stun, 0.7);
        damage *= 0.75;
        next = null;
    }
}

/// Energises whatever water or metal is around a point, and everyone touching it. The owner takes `backlash` of the damage.
pub fn electrify(r: *Room, at: Vec2, base_damage: f32, owner: Ref, backlash: f32) void {
    const field = &r.field;
    const cells = &r.charge;
    const cx = grid.truncTile(at.x);
    const cy = grid.truncTile(at.y);
    var dy: i32 = -1;
    while (dy <= 1) : (dy += 1) {
        var dx: i32 = -1;
        while (dx <= 1) : (dx += 1) {
            if (cells.len == 0) CellSim.conduct(field, cx + dx, cy + dy, 7, cells);
        }
    }
    if (cells.len == 0) return;
    defer {
        for (cells.list()) |i| cells.has.unset(i);
        cells.len = 0;
    }
    var damage = base_damage;
    for (cells.list()) |i| {
        if (field.cells[i].mat != .energy) continue;
        gadgets.announce(r, .live_wall, r.cellCenter(i).sub(.splat(tile / 2)));
        damage *= 2;
        break;
    }
    for (cells.list(), 0..) |i, k| {
        if (k % 9 != 0) continue;
        const p = r.cellCenter(i);
        r.emit(.arc, p, p.add(r.rng.dir().scale(14)), 1);
    }
    for (r.ents()) |*e| {
        if (e.dead or !e.isBody()) continue;
        if (touches(r, e)) _ = r.hurt(e, if (e.uid == owner.uid) damage * backlash else damage, .shock, owner, .zero);
    }
}

/// Whether a body stands in or against charged cells.
fn touches(r: *const Room, e: *const Ent) bool {
    const field = &r.field;
    const x = std.math.clamp(grid.truncTile(e.pos.x), 0, field.w - 1);
    var y = e.pos.y - e.half.y;
    while (y <= e.pos.y + e.half.y + 5) : (y += 4) {
        if (r.charge.has.isSet(field.index(x, std.math.clamp(grid.truncTile(y), 0, field.h - 1)))) return true;
    }
    for (r.charge.list()) |i| {
        if (field.cells[i].mat == .energy and e.overlaps(r.cellCenter(i), .splat(tile))) return true;
    }
    return false;
}

/// Handles everything a player's hands do in one step.
pub fn usePlayer(r: *Room, e: *Ent, now: Buttons, prev: Buttons, aim: Vec2) void {
    const p = r.playerOf(e).?;
    p.scoped = false;
    p.fire_anim = @max(0, p.fire_anim - dt);
    const pressed = now.since(prev);
    if (pressed.heal) if (p.bag.first(.medkit, 0)) |i| r.useItem(e, i.uid);
    if (pressed.detonate) detonateAll(r, e);

    for (p.bag.items()) |*i| {
        if (i.kind == .weapon) tickWeapon(&i.weapon);
    }
    if (e.stun > 0) return;
    const left = p.bag.hand(0);
    const left_uid = if (left) |i| i.uid else 0;
    if (left) |i| {
        if (i.weapon.big()) return use(r, e, i, now.fire_l or now.fire_r, now.fire_r and !now.fire_l, aim);
        use(r, e, i, now.fire_l, false, aim);
    }
    if (p.bag.hand(1)) |i| {
        if (i.uid != left_uid) use(r, e, i, now.fire_r, false, aim);
    }
}

fn tickWeapon(w: *Weapon) void {
    w.cooldown -= dt;
    if (w.reload > 0) {
        w.reload -= dt;
        if (w.reload <= 0) w.mag = w.info().mag;
    }
    w.heat = @max(0, w.heat - dt * 0.4);
    if (w.heat <= 0) w.overheated = false;
    w.spin = @max(0, w.spin - dt * 0.8);
}

fn detonateAll(r: *Room, owner: *const Ent) void {
    for (r.ents()) |*e| {
        if ((e.shotKind() == .bomb or e.shotKind() == .mine) and e.data.shot.owner.uid == owner.uid) detonate(r, e, .{});
    }
}

pub fn power(p: *const Player, w: *const Weapon) f32 {
    const info = w.info();
    var k = 1 + 0.25 * math.float(w.level - 1);
    if (info.type == .shock or info.type == .energy) k *= 1 + 0.2 * math.float(p.module(.capacitor));
    switch (w.type.kind()) {
        .saber, .halberd, .nunchuks => k *= 1 + 0.2 * math.float(p.module(.servo)),
        else => {},
    }
    return k * info.damage;
}

/// Shots are aimed in this many bits, so that they can be sent exactly.
pub const angle_bits = 10;

/// The nearest angle that can be sent, from 0 to a full turn.
pub fn roundTurn(angle: f32) f32 {
    const steps: f32 = 1 << angle_bits;
    return @mod(@round(angle / std.math.tau * steps), steps) / steps * std.math.tau;
}

/// What the pattern of a spray is drawn from: the server's seed, the id of whoever shoots, and which of their shots
/// since an update this is. Everyone in the room knows all of it, so it is only for shots that nobody gains from predicting.
pub fn sprayRng(seed: u32, id: u16, volley: u32, nth: u32) Rng {
    return .init(Rng.hash(seed, id, volley, nth));
}

/// A weapon being used. It works on a copy, since the shot it fires can empty or rearrange the bag it came from.
pub const Grip = struct {
    r: *Room,
    e: *Ent,
    p: *Player,
    uid: u32,
    w: Weapon,

    pub fn save(g: *const Grip) void {
        if (g.p.bag.byUid(g.uid)) |i| i.weapon = g.w;
    }

    /// Weapons wear out with use and are lost at zero. The owner hears about it well before.
    pub fn wear(g: *Grip, amount: f32) void {
        const life = g.w.info().life;
        if (life <= 0) return;
        const was = g.w.condition;
        g.w.condition -= amount / life;
        g.save();
        const t = @backingInt(g.w.type);
        if (math.int(was * 50) != math.int(g.w.condition * 50)) g.p.bag_changed = true;
        if (was > 0.25 and g.w.condition <= 0.25) g.r.notify(g.e, .nearly_broken, .weapon, t, g.w.level);
        if (g.w.condition > 0) return;
        g.p.bag.remove(g.uid);
        g.p.bag.rearm();
        Room.refresh(g.e, g.p);
        g.p.bag_changed = true;
        g.r.notify(g.e, .broke, .weapon, t, g.w.level);
        g.r.emit(.shatter, g.e.pos, .zero, 0);
    }

    /// Notes a shot in this direction. Returns what to draw its pattern from if it is a spray.
    fn pull(g: *Grip, angle: f32) Rng {
        const p = g.p;
        if (p.volley != g.r.volley) {
            p.volley = g.r.volley;
            p.pulls = 0;
        }
        defer p.pulls +%= 1;
        g.r.fired.add(.{ .player = g.e.data.player, .weapon = g.w.type, .angle = angle, .uid = g.r.next_uid });
        return sprayRng(g.r.spray_seed, g.e.id, p.volley, p.pulls);
    }

    fn spend(g: *Grip) void {
        if (g.w.info().mag == 0) return;
        g.w.mag -= 1;
        if (g.w.mag <= 0) g.w.reload = g.w.info().reload * math.powi(0.85, g.p.module(.loader));
    }
};

fn use(r: *Room, e: *Ent, item: *const Bag.Item, held: bool, alt: bool, aim: Vec2) void {
    var g: Grip = .{ .r = r, .e = e, .p = r.playerOf(e).?, .uid = item.uid, .w = item.weapon };
    defer g.save();
    const p = g.p;
    const w = &g.w;
    const kind = w.type.kind();
    const big = w.big();
    if (kind == .radar) return g.wear(dt);
    const release = !held and w.held;
    w.held = held;
    if (kind == .sniper and big and alt) {
        p.scoped = true;
        return;
    }
    if (kind == .bombs) return useBombs(&g, held, release, aim);
    if (!held) {
        w.focus = 0;
        return;
    }
    p.fire_anim = 0.1;
    var muzzle = e.pos.add(.init(0, -2)).add(aim.scale(11));
    if (body.overlaps(r.field.view(), muzzle, .splat(1))) muzzle = e.pos.add(.init(0, -2));
    if (kind == .laser) return useLaser(&g, muzzle, aim);
    if (kind == .freeze_ray) return gadgets.useFreeze(&g, muzzle, aim);
    if (kind == .scanner) return gadgets.useScanner(&g, muzzle, aim);
    if (w.cooldown > 0 or w.reload > 0) return;
    if (w.info().mag > 0 and w.mag <= 0) return;

    const damage = power(p, w);
    const rate = math.powi(0.9, p.module(.overclock));
    w.cooldown = w.info().cooldown * rate;
    const me = e.ref();
    // Players only learn where a single bullet strayed from the angle they are sent.
    const angle = roundTurn(aim.angle() + switch (kind) {
        .sidearm => r.rng.range(-0.02, 0.02),
        .machine_gun => r.rng.range(-0.09, 0.09),
        else => 0,
    });
    var spray = g.pull(angle);
    // Large launchers fire a fan of three.
    const fan: []const i32 = if (big) &.{ -1, 0, 1 } else &.{0};

    switch (kind) {
        .sidearm => {
            _ = shoot(r, me, .bullet, muzzle, Vec2.polar(angle).scale(430), damage, .kinetic, .{ .life = 1.2 });
            r.emit(.muzzle, muzzle, aim, 0);
        },
        .machine_gun => {
            _ = shoot(r, me, .bullet, muzzle, Vec2.polar(angle).scale(470), damage, .kinetic, .{ .life = 1.1 });
            r.emit(.muzzle, muzzle, aim, 0);
        },
        .shotgun => {
            for (0..if (big) 7 else 5) |_| {
                const dir = spread(&spray, angle, if (big) 0.24 else 0.34);
                _ = shoot(r, me, .pellet, muzzle, dir.scale(spray.range(330, 420)), damage, .kinetic, .{ .life = 0.42 });
            }
            p.move.vel = p.move.vel.sub(aim.scale(if (big) 150 else 90));
            r.emit(.muzzle, muzzle, aim, 1);
        },
        .sniper => fireSniper(&g, muzzle, aim, damage),
        .lightning => useLightning(r, me, big, muzzle, aim, damage),
        .saber => slash(r, e, aim, 34, 1.15, damage, .blade, 90, 0),
        .halberd => if (alt) {
            p.move.vel = p.move.vel.add(aim.scale(260));
            w.cooldown *= 1.35;
            slash(r, e, aim, 60, 0.35, damage * 1.3, .blade, 190, 1);
        } else slash(r, e, aim, 50, 1.7, damage, .blade, 170, 0),
        .nunchuks => {
            w.spin = @min(1, w.spin + 0.16);
            w.cooldown = w.info().cooldown * rate * (1.9 - w.spin);
            slash(r, e, aim, 30, 2.1, damage, .shock, 40, 2);
            electrify(r, e.pos.add(aim.scale(22)), damage * 0.6, me, 0);
        },
        .missiles => {
            _ = shoot(r, me, .missile, muzzle, aim.add(.init(0, -0.25)).scale(130), damage, .blast, .{ .life = 2.6 });
            r.emit(.muzzle, muzzle, aim, 1);
        },
        .flame_thrower => {
            const dir = spread(&spray, angle, 0.14);
            const vel = dir.scale(spray.range(190, 240)).add(p.move.vel.scale(0.4));
            const life = spray.range(0.36, 0.5) * @as(f32, if (big) 1 else 0.7);
            _ = shoot(r, me, .flame, muzzle, vel, damage, .fire, .{ .life = life, .gravity = -60 });
        },
        .grenades => {
            _ = shoot(r, me, .grenade, muzzle, aim.scale(300).add(.init(0, -40)), damage, .blast, .{ .life = 6, .gravity = 620 });
            r.emit(.muzzle, muzzle, aim, 1);
        },
        .swapper => _ = shoot(r, me, .swap, muzzle, aim.scale(if (big) 560 else 380), damage, .energy, .{ .life = 0.9, .alt = big }),
        .ricochet => for (fan) |i| {
            const turn: Vec2 = .polar(math.float(i) * 0.14);
            const dir: Vec2 = .init(aim.x * turn.x - aim.y * turn.y, aim.x * turn.y + aim.y * turn.x);
            _ = shoot(r, me, .disc, muzzle, dir.scale(330), damage, .kinetic, .{ .life = 4 });
        },
        .wall_gun => _ = shoot(r, me, .wall_seed, muzzle, aim.scale(420), 0, .energy, .{ .life = 0.4, .alt = big }),
        .mines => for (fan) |i| {
            gadgets.layMine(r, me, muzzle, aim.scale(math.float(200 + i * 70)).add(p.move.vel.scale(0.4)), damage, big);
        },
        .napalm => {
            _ = shoot(r, me, .napalm, muzzle, aim.scale(270), damage, .fire, .{ .life = if (alt) 0.4 else 3, .gravity = 420, .alt = alt });
            r.emit(.muzzle, muzzle, aim, 1);
        },
        else => {},
    }
    g.spend();
    g.wear(1);
}

fn spread(rng: *Rng, angle: f32, by: f32) Vec2 {
    return .polar(angle + rng.range(-by, by));
}

fn useLightning(r: *Room, me: Ref, big: bool, muzzle: Vec2, aim: Vec2, damage: f32) void {
    var first: ?*Ent = null;
    var best: f32 = if (big) 170 else 120;
    for (r.ents()) |*e| {
        if (!shootable(e, me) and !e.isOrdnance()) continue;
        const d = e.pos.sub(muzzle);
        const len = d.len();
        if (len >= best or len < 1 or Vec2.init(d.x / len, d.y / len).dot(aim) < 0.88 or !sees(r, muzzle, e.pos)) continue;
        best = len;
        first = e;
    }
    if (first) |e| {
        arcs(r, muzzle, 95, damage, me, if (big) 4 else 2, e);
        return electrify(r, e.pos.add(.init(0, e.half.y)), damage * 0.7, me, 0.5);
    }
    const hit = traceTiles(r, muzzle, aim, if (big) 150 else 110);
    var end = hit.pos;
    var d: f32 = 0;
    while (d < hit.dist) : (d += tile) {
        if (r.field.view().atPos(muzzle.add(aim.scale(d))).fluid != .water) continue;
        end = muzzle.add(aim.scale(d));
        break;
    }
    r.emit(.arc, muzzle, end, 0);
    electrify(r, end, damage, me, 0.5);
}

/// Tap to throw, hold to set them all off.
fn useBombs(g: *Grip, held: bool, release: bool, aim: Vec2) void {
    const w = &g.w;
    if (held) {
        w.hold += dt;
        if (w.hold >= 0.35 and w.hold - dt < 0.35) detonateAll(g.r, g.e);
        return;
    }
    const tap = release and w.hold < 0.35;
    w.hold = 0;
    if (!tap or w.cooldown > 0 or w.mag <= 0) return;
    _ = g.pull(aim.angle());
    w.cooldown = w.info().cooldown;
    const vel = aim.scale(if (w.big()) 340 else 230).add(g.p.move.vel.scale(0.4));
    _ = shoot(g.r, g.e.ref(), .bomb, g.e.pos.add(.init(0, -4)), vel, power(g.p, w), .blast, .{ .life = 60, .gravity = 620 });
    g.spend();
    g.wear(1);
}

const max_pierced = 12;

const Pierce = struct {
    owner: Ref,
    done: []const u32,

    fn hits(f: Pierce, e: *const Ent) bool {
        return std.mem.findScalar(u32, f.done, e.uid) == null and (shootable(e, f.owner) or e.isOrdnance());
    }
};

fn fireSniper(g: *Grip, from: Vec2, aim: Vec2, base_damage: f32) void {
    const r = g.r;
    var pierced: [max_pierced]u32 = undefined;
    var n: usize = 0;
    var at = from;
    var left: f32 = 900;
    var damage = base_damage;
    for (0..max_pierced) |_| {
        if (left <= 0) break;
        const hit = trace(r, at, aim, left, 0, Pierce{ .owner = g.e.ref(), .done = pierced[0..n] });
        left -= hit.dist;
        at = hit.pos;
        if (hit.ent) |e| {
            pierced[n] = e.uid;
            n += 1;
            if (e.kind == .shot) {
                detonate(r, e, .{});
            } else {
                _ = r.hurt(e, damage, .kinetic, g.e.ref(), aim.scale(160));
                r.emit(.blood, at, aim, 0);
            }
        } else {
            if (!hit.is_tile or !r.field.damage(hit.x, hit.y, 40)) break;
            r.emit(.shatter, at, .zero, 0);
        }
        damage *= 0.85;
    }
    r.emit(.tracer, from, at, 0);
    r.emit(.muzzle, from, aim, 1);
    r.emit(.spark, at, .zero, 0);
    g.p.move.vel = g.p.move.vel.sub(aim.scale(90));
}

fn useLaser(g: *Grip, from: Vec2, aim: Vec2) void {
    if (!gadgets.heatUp(g, from)) return;
    g.wear(dt);
    const w = &g.w;
    const dps = power(g.p, w) * (1 + 3 * @min(1, w.focus));
    const id = beam(g.r, from, aim, 420, dps, g.e.ref(), w.focus);
    w.focus = if (id != 0 and id == w.focus_id) w.focus + dt / 1.6 else 0;
    w.focus_id = id;
}

const BeamTargets = struct {
    skip: Ref,

    fn hits(f: BeamTargets, e: *const Ent) bool {
        return shootable(e, f.skip) or e.isOrdnance() or e.shotKind() == .missile;
    }
};

/// Follows a beam through water, off crystal and off stalkers, burning whatever it finally lands on. Returns the id of
/// that body, or 0.
fn beam(r: *Room, start: Vec2, aim: Vec2, reach: f32, power_in: f32, owner: Ref, focus: f32) u16 {
    var from = start;
    var dir = aim;
    var range = reach;
    var dps = power_in;
    for (0..5) |bounce| {
        if (!(range > 0)) break;
        const hit = trace(r, from, dir, range, 0, BeamTargets{ .skip = if (bounce == 0) owner else .none });
        var d: f32 = 0;
        while (d < hit.dist) : (d += tile) {
            const q = from.add(dir.scale(d));
            if (r.field.view().atPos(q).fluid != .water) continue;
            if (r.rng.chance(0.15)) r.emit(.steam, q, .zero, 0);
            if (r.rng.chance(0.06)) r.field.setFluid(grid.truncTile(q.x), grid.truncTile(q.y), .water, @as(i32, r.field.view().atPos(q).level) - 1);
            dps *= 0.93;
        }
        r.emit(.beam, from, hit.pos, math.int(focus * 200));
        range -= hit.dist;
        if (hit.ent) |e| {
            if (e.kind == .shot) {
                if (heatAt(r, -1 - @as(i32, e.id), dps) > 12) detonate(r, e, .{ .fiery = true });
                return 0;
            }
            if (e.is(.stalker)) {
                e.data.creature.reveal = 1;
                r.provoke(e, owner);
                const n = hit.pos.sub(e.pos).add(.init(0.01, -2)).normalized();
                dir = dir.reflect(n).normalized();
                from = e.pos.add(dir.scale(e.half.x + 6));
                continue;
            }
            _ = r.hurt(e, dps * dt, .energy, owner, .zero);
            if (focus > 0.5 and e.wet <= 0) e.burn = @max(e.burn, 1);
            return e.id;
        }
        if (!hit.is_tile) return 0;
        const m = r.field.at(hit.x, hit.y).mat;
        if (m.flags().reflective) {
            dir = dir.reflect(hit.normal);
            from = hit.pos.add(hit.normal.scale(0.5));
            r.emit(.spark, from, .zero, 0);
            continue;
        }
        const heat = heatAt(r, hit.y * r.field.w + hit.x, dps);
        switch (m) {
            .ice => if (heat > 5) r.cells.melt(&r.field, hit.x, hit.y),
            .moss => if (heat > 3) CellSim.ignite(&r.field, hit.x, hit.y, 90),
            .dirt, .glass, .rock, .flesh => _ = r.field.damage(hit.x, hit.y, dps * dt),
            else => {},
        }
        return 0;
    }
    return 0;
}

/// Adds beam heat to a tile or shot and returns the total so far.
fn heatAt(r: *Room, key: i32, dps: f32) f32 {
    for (r.heat.slice()) |*h| {
        if (h.key != key) continue;
        h.value += dps * dt;
        return h.value;
    }
    r.heat.add(.{ .key = key, .value = dps * dt });
    return dps * dt;
}

/// Melee arc. Swinging also bats projectiles back at whoever fired them.
fn slash(r: *Room, e: *Ent, aim: Vec2, reach: f32, arc: f32, damage: f32, t: defs.DamageType, knock: f32, style: i32) void {
    const me = e.ref();
    r.emit(.slash, e.pos.add(.init(0, -2)), aim.scale(reach), style);
    const cos = math.cos(arc);
    for (r.ents()) |*o| {
        const d = o.pos.sub(e.pos);
        const len = @max(0.1, d.len());
        if (len - o.half.x > reach or (len > 14 and Vec2.init(d.x / len, d.y / len).dot(aim) < cos)) continue;
        if (o.data == .shot) {
            const s = &o.data.shot;
            if (!s.owner.eql(me) and !o.dead) {
                o.vel = aim.scale(@max(o.vel.len(), 240)).scale(1.1);
                s.owner = me;
                s.target = .none;
                s.damage *= 1.5;
                s.stuck = false;
                r.emit(.deflect, o.pos, .zero, 0);
                continue;
            }
            if (o.isOrdnance() and s.owner.eql(me) and o.age > 0.25) {
                s.stuck = false;
                o.vel = aim.scale(320);
                o.pos = o.pos.add(.init(0, -2));
                continue;
            }
        }
        if (!shootable(o, me) or !sees(r, e.pos, o.pos)) continue;
        _ = r.hurt(o, damage, t, me, aim.scale(knock));
        r.emit(.blood, o.pos, aim, 0);
        if (t == .shock and o.kind == .creature and !o.is(.unoxcyte)) o.stun = @max(o.stun, 0.18);
    }
    var at: f32 = 8;
    while (at <= reach) : (at += 8) {
        const q = e.pos.add(aim.scale(at));
        const x = grid.truncTile(q.x);
        const y = grid.truncTile(q.y);
        if (!r.field.solid(x, y)) continue;
        chipTile(r, x, y, damage, t);
        break;
    }
}

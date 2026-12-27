//! What each species does with its time.
const std = @import("std");
const grid = @import("grid.zig");
const math = @import("math.zig");
const defs = @import("defs.zig");
const body = @import("body.zig");
const combat = @import("combat.zig");
const entity = @import("entity.zig");
const player = @import("player.zig");
const unoxcyte = @import("unoxcyte.zig");
const Room = @import("Room.zig");
const Vec2 = @import("Vec2.zig").Vec2;
const Ent = entity.Ent;
const Creature = entity.Creature;
const Sight = entity.Sight;
const Info = *const defs.SpeciesInfo;

const dt = Room.dt;
const tile = grid.tile;
const Trail = @import("Trail.zig");

/// Seconds a gift of food keeps the peace, and a kill.
pub const fed_time = 45;
const kill_time = 20;
const rival_distance = 110;
/// Hunters give whoever walks in this many seconds before they come looking.
const settle_time = 3;
const trail_ticks = 20;
const shards = 6;
const shard_gravity = 460;
/// Seconds a shardback goes bare after throwing its crystals.
const regrow_time = 4;
/// Seconds between two turns, so nothing trembles between two walls, and the least it rests after changing its mind.
const turn_time = 0.3;
const doubt = 1;
/// Tiles of wall it crawls up.
const climb_most = 9;

pub fn think(r: *Room, e: *Ent) void {
    if (e.is(.unoxcyte)) return unoxcyte.think(r, e);
    const c = &e.data.creature;
    const s = e.species().?;
    const i = s.info();
    c.t -= dt;
    c.hit_cool -= dt;
    c.provoked = @max(0, c.provoked - dt);
    c.reveal = @max(0, c.reveal - dt);
    c.fed = @max(0, c.fed - dt);
    c.appetite = @max(0, c.appetite - dt);
    c.sink = false;
    c.turning = @max(0, c.turning - dt);
    const was_left = e.left;
    if (e.stun <= 0) {
        if (r.tick_count % 10 == e.id % 10) acquire(r, e, i);
        const t = lookAt(r, c);
        const busy = c.state == .windup or c.state == .attack;
        const food = if (busy) null else r.resolve(c.bait);
        if (food != null and !food.?.dead) {
            forage(r, e, i, food.?);
        } else if (c.trailing and !busy) {
            follow(r, e, s, i);
        } else switch (s) {
            .skitter => skitter(r, e, i, t),
            .bulwark => bulwark(r, e, i, t),
            .volt_jelly => voltJelly(r, e, i, t),
            .burrower => burrower(r, e, i, t),
            .emberback => emberback(r, e, i, t),
            .rimewing => rimewing(r, e, i, t),
            .stalker => stalker(r, e, i, t),
            .sentry => sentry(r, e, i, t),
            .mosshorn => mosshorn(r, e, i, t),
            .eel => eel(r, e, i, t),
            .phage => phage(r, e, i, t),
            .shardback => shardback(r, e, i, t),
            .unoxcyte => unreachable,
        }
    } else if (i.flies) e.vel = e.vel.scale(0.92);
    integrate(r, e, i);
    if (e.left == was_left) return;
    if (c.turning > 0) {
        e.left = was_left;
        if (c.state != .idle) return;
        c.shots = 0;
        c.t = @max(c.t, doubt);
    } else c.turning = turn_time;
}

/// Where the target is, or was when it died.
fn lookAt(r: *Room, c: *const Creature) ?Sight {
    if (c.target.isNone()) return null;
    const t = r.resolve(c.target) orelse return c.corpse;
    return .{ .pos = t.pos, .left = t.left, .wet = t.wet > 0 };
}

/// Whether it means harm to anyone.
pub fn isAngry(e: *const Ent) bool {
    const c = &e.data.creature;
    return c.provoked > 0 or (e.species().?.info().hostile and c.fed <= 0);
}

fn acquire(r: *Room, e: *Ent, i: Info) void {
    const c = &e.data.creature;
    const h = e.species().?.habits();
    c.bait = if (c.fed > 0) .none else findFood(r, e, i, h);
    if (c.provoked > 0) if (r.resolve(c.target)) |t| {
        if (!t.dead and t.pos.dist(e.pos) < i.sight * 2.5) return;
    };
    c.target = .none;
    c.trailing = false;
    if (c.fed > 0) return;
    var best = i.sight;
    for (r.ents()) |*o| {
        if (o.dead or !(if (o.kind == .player) i.hostile else wants(e, o, h))) continue;
        const d = o.pos.dist(e.pos);
        if (d >= best or !combat.sees(r, e.pos, o.pos)) continue;
        best = d;
        c.target = o.ref();
    }
    if (c.target.isNone() and h.hunts) hunt(r, e, i);
}

/// Whether one creature attacks another without being provoked.
fn wants(e: *const Ent, o: *const Ent, h: defs.Habits) bool {
    const s = o.species() orelse return false;
    if (o.uid == e.uid or o.data.creature.hidden) return false;
    const hungry = h.guard or e.data.creature.appetite <= 0;
    if (o.sub == e.sub) {
        if (h.rival and o.pos.dist(e.pos) < rival_distance) return true;
        return h.cannibal and hungry and o.hp < o.max_hp * 0.5;
    }
    return hungry and h.prey.contains(s) and (!e.is(.eel) or o.wet > 0);
}

fn findFood(r: *Room, e: *const Ent, i: Info, h: defs.Habits) entity.Ref {
    var best = i.sight;
    var food: entity.Ref = .none;
    for (r.ents()) |*o| {
        if (o.dead or o.pickupKind() != .ingredient or !o.data.pickup.offered) continue;
        if (!h.eats.contains(@fromBackingInt(@intCast(o.data.pickup.item)))) continue;
        if (e.is(.eel) and r.field.view().atPos(o.pos).fluid != .water) continue;
        const d = o.pos.dist(e.pos);
        if (d >= best or !combat.sees(r, e.pos, o.pos)) continue;
        best = d;
        food = o.ref();
    }
    return food;
}

/// Goes after the nearest player it cannot see. All hunters of one gait in a room share a trail and so a victim.
fn hunt(r: *Room, e: *Ent, i: Info) void {
    const c = &e.data.creature;
    const gait: Trail.Gait = if (i.flies) .air else .ground;
    const trail = &r.trails[@backingInt(gait)];
    var victim = if (r.tick_count < trail.until) r.resolve(.{ .uid = trail.goal }) else null;
    if (victim == null or victim.?.dead) {
        var best = std.math.inf(f32);
        victim = null;
        for (r.ents()) |*p| {
            if (p.kind != .player or p.dead or p.age < settle_time or p.pos.dist(e.pos) >= best) continue;
            best = p.pos.dist(e.pos);
            victim = p;
        }
        const v = victim orelse return;
        trail.update(&r.field, gait, v.uid, v.pos, r.tick_count + trail_ticks);
    }
    c.target = victim.?.ref();
    c.trailing = true;
}

/// Walks, jumps, climbs or flies along the trail.
fn follow(r: *Room, e: *Ent, s: defs.Species, i: Info) void {
    const c = &e.data.creature;
    c.state = .chase;
    c.hidden = switch (s) {
        .stalker => c.reveal <= 0 and e.burn <= 0,
        .burrower => e.ground and isSoft(r, e),
        else => c.hidden,
    };
    const gait: Trail.Gait = if (i.flies) .air else .ground;
    const next = r.trails[@backingInt(gait)].ahead(&r.field, gait, .{ .x = grid.truncTile(e.pos.x), .y = grid.truncTile(e.pos.y) }, 4) orelse {
        return if (i.flies) drift(e, i.speed * 0.5) else wander(r, e, i.speed * 0.5);
    };
    const goal = grid.center(next.x, next.y);
    if (@abs(goal.x - e.pos.x) > 2) e.left = goal.x < e.pos.x;
    if (i.flies) return hover(e, goal, i.speed * 1.4, 0.08);
    if (@abs(goal.x - e.pos.x) > 2) walk(e, i.speed) else e.vel.x *= 0.8;
    const y = grid.truncTile(e.pos.y);
    const cell = r.field.view().atPos(e.pos);
    c.sink = next.y > y and next.x == grid.truncTile(e.pos.x);
    if (next.y >= y) return;
    if (cell.mat == .ladder or cell.fluid == .water) {
        e.vel.y = -90;
    } else if (e.ground and y - next.y >= 2) e.vel.y = -@sqrt(2 * 800 * tile * (math.float(y - next.y) + 1));
}

/// Makes for food that was put down, and eats one piece of it.
fn forage(r: *Room, e: *Ent, i: Info, food: *Ent) void {
    const c = &e.data.creature;
    c.state = .chase;
    c.hidden = false;
    if (@abs(food.pos.x - e.pos.x) > 2) e.left = food.pos.x < e.pos.x;
    if (i.flies) hover(e, food.pos, i.speed * 1.2, 0.08) else walk(e, i.speed);
    if (food.age < 0.5 or !food.overlaps(e.pos, e.half.add(.splat(3)))) return;
    food.data.pickup.count -= 1;
    food.dead = food.data.pickup.count <= 0;
    e.hp = @min(e.max_hp, e.hp + e.max_hp * 0.2);
    r.emit(.heal, e.pos.sub(.init(0, e.half.y)), .zero, 0);
    fill(r, c, fed_time);
}

fn fill(r: *Room, c: *Creature, seconds: f32) void {
    c.fed = seconds;
    c.appetite = seconds + r.appetite(20, 40);
    c.provoked = 0;
    c.target = .none;
    c.trailing = false;
    c.bait = .none;
    c.state = .idle;
}

/// A predator that brought something down is full for a while.
pub fn ateKill(r: *Room, by: entity.Ref) void {
    const e = r.resolve(by) orelse return;
    const s = e.species() orelse return;
    const h = s.habits();
    if (h.guard or !(h.cannibal or h.prey.count() > 0)) return;
    fill(r, &e.data.creature, kill_time);
}

fn integrate(r: *Room, e: *Ent, i: Info) void {
    const swim = r.field.view().atPos(e.pos).fluid == .water;
    if (!i.flies or (e.is(.eel) and !swim) or e.frozen > 0) {
        e.vel.y = @min(300, e.vel.y + @as(f32, if (swim) 250 else 800) * dt);
        if (swim) e.vel.y = @min(e.vel.y, 50);
    }
    const hit = body.move(r.field.view(), &e.pos, &e.vel, e.half, .{ .dt = dt, .grounded = e.ground and e.vel.y >= 0, .drop = e.data.creature.sink });
    e.ground = hit.floor;
    if (hit.left or hit.right) onWall(r, e, i, hit);
    if (e.ground and e.data.creature.state != .attack and e.stun > 0) e.vel.x *= 0.8;
    const x = e.pos.x;
    r.contain(e);
    // An open door is no way out for it.
    if (e.pos.x != x and e.data.creature.state == .idle) e.left = e.pos.x < x;
}

fn onWall(r: *Room, e: *Ent, i: Info, hit: body.Hit) void {
    const c = &e.data.creature;
    if (e.is(.bulwark) and c.state == .attack) {
        enter(c, .recover, 0.6);
        e.stun = 1.4;
        r.emit(.dust, e.pos, .init(if (e.left) -1 else 1, 0), 0);
        const x = grid.truncTile(e.pos.x + if (hit.right) e.half.x + 4 else -e.half.x - 4);
        const y1 = grid.truncTile(e.pos.y + e.half.y - 1);
        var y = grid.truncTile(e.pos.y - e.half.y);
        while (y <= y1) : (y += 1) combat.chipTile(r, x, y, 200, .blast);
        return;
    }
    if (e.is(.shardback) and climbs(r, e)) {
        e.vel.y = -60;
    } else if (c.state == .idle) {
        e.left = !e.left;
    } else if (e.ground and !i.flies and !(c.target.isNone() and c.bait.isNone())) e.vel.y = -250;
}

fn enter(c: *Creature, state: entity.AiState, seconds: f32) void {
    c.state = state;
    c.t = seconds;
}

fn walk(e: *Ent, speed: f32) void {
    e.vel.x = player.approach(e.vel.x, if (e.left) -speed else speed, 500 * dt);
}

fn cliffAhead(r: *const Room, e: *const Ent) bool {
    const x = grid.truncTile(e.pos.x + if (e.left) -e.half.x - 3 else e.half.x + 3);
    const y = grid.truncTile(e.pos.y + e.half.y + 2);
    for (0..4) |k| {
        const cell = r.field.at(x, y + @as(i32, @intCast(k)));
        if (cell.fluid == .lava) return true;
        if (cell.mat != .empty) return false;
    }
    return true;
}

fn fireAhead(r: *const Room, e: *const Ent) bool {
    const x = grid.truncTile(e.pos.x + @as(f32, if (e.left) -14 else 14));
    const y = grid.truncTile(e.pos.y + e.half.y - 2);
    return r.field.at(x, y).fire > 0 or r.field.at(if (e.left) x - 1 else x + 1, y).fire > 0;
}

fn wander(r: *Room, e: *Ent, speed: f32) void {
    const c = &e.data.creature;
    c.state = .idle;
    if (c.t <= 0) {
        c.t = r.rng.range(1, 3.5);
        c.shots = @intCast(r.rng.below(3));
        if (r.rng.chance(0.4)) e.left = !e.left;
    }
    if (c.shots == 0) {
        e.vel.x *= 0.85;
        return;
    }
    if (e.ground and cliffAhead(r, e)) e.left = !e.left;
    walk(e, speed);
}

fn hover(e: *Ent, goal: Vec2, speed: f32, gain: f32) void {
    const d = goal.sub(e.pos);
    const len = d.len();
    const want: Vec2 = if (len < 3) .zero else Vec2.init(d.x / len, d.y / len).scale(@min(speed, len * 3));
    e.vel = e.vel.lerp(want, gain);
}

/// A slow wave, out of step with everyone else's.
fn sway(e: *const Ent, rate: f32) f32 {
    return math.sin(e.age * rate + math.float(e.id));
}

fn drift(e: *Ent, speed: f32) void {
    const bob = math.sin(e.age * 0.9 + math.float(@as(u32, e.id) * 2));
    e.data.creature.state = .idle;
    hover(e, e.data.creature.home.add(.init(sway(e, 0.5) * 40, bob * 14)), speed, 0.05);
}

/// Touch damage against the current target and any player.
fn bite(r: *Room, e: *Ent, damage: f32, t: defs.DamageType, knock: f32, cool: f32) bool {
    const c = &e.data.creature;
    if (c.hit_cool > 0) return false;
    for (r.ents()) |*o| {
        if (o.uid == e.uid or o.dead or !(o.kind == .player or o.uid == c.target.uid)) continue;
        if (!o.overlaps(e.pos, e.half.add(.splat(2)))) continue;
        c.hit_cool = cool;
        _ = r.hurt(o, damage * @as(f32, if (e.elite) 1.4 else 1), t, e.ref(), .init(math.sign(o.pos.x - e.pos.x) * knock, -knock * 0.6));
        return true;
    }
    return false;
}

fn face(e: *Ent, t: Sight) void {
    e.left = t.pos.x < e.pos.x;
}

fn gap(e: *const Ent, t: Sight) f32 {
    return e.pos.dist(t.pos);
}

/// Pack hunter: rushes in and leaps. Will not cross fire.
fn skitter(r: *Room, e: *Ent, i: Info, target: ?Sight) void {
    const c = &e.data.creature;
    const t = target orelse return wander(r, e, i.speed * 0.5);
    switch (c.state) {
        .windup => {
            e.vel.x *= 0.8;
            if (c.t > 0) return;
            face(e, t);
            const leap = std.math.clamp(@abs(t.pos.x - e.pos.x) * 2.4, 90, 210);
            e.vel = .init(if (e.left) -leap else leap, -215);
            return enter(c, .attack, 0.8);
        },
        .attack => {
            _ = bite(r, e, i.damage, .kinetic, 90, 0.7);
            if (c.t <= 0 or (e.ground and c.t < 0.6)) enter(c, .recover, 0.5);
            return;
        },
        .recover => if (c.t > 0) {
            e.vel.x *= 0.9;
            return;
        },
        else => {},
    }
    c.state = .chase;
    face(e, t);
    if (fireAhead(r, e)) {
        e.vel.x = if (e.left) 40 else -40;
        return;
    }
    walk(e, i.speed);
    if (gap(e, t) < 62 and e.ground) enter(c, .windup, 0.28);
}

/// Armoured from the front. Charges until it hits something, and hitting a wall stuns it.
fn bulwark(r: *Room, e: *Ent, i: Info, target: ?Sight) void {
    const c = &e.data.creature;
    const t = target orelse return wander(r, e, i.speed * 0.6);
    switch (c.state) {
        .windup => {
            e.vel.x *= 0.8;
            if (c.t <= 0) enter(c, .attack, 1.6);
            return;
        },
        .attack => {
            e.vel.x = if (e.left) -215 else 215;
            _ = bite(r, e, i.damage, .kinetic, 230, 1.2);
            if (c.t <= 0) enter(c, .recover, 1.1);
            return;
        },
        .recover => if (c.t > 0) {
            e.vel.x *= 0.9;
            return;
        },
        else => {},
    }
    if (c.state != .chase) enter(c, .chase, 0.7);
    if (c.t <= 0) face(e, t);
    walk(e, i.speed);
    if (c.t <= 0 and gap(e, t) < 170 and @abs(t.pos.y - e.pos.y) < 40) enter(c, .windup, 0.6);
}

/// Placid until struck, then drifts in and discharges. Floating over water it electrifies the whole pool.
fn voltJelly(r: *Room, e: *Ent, i: Info, target: ?Sight) void {
    const c = &e.data.creature;
    if (c.state == .windup) {
        e.vel = e.vel.scale(0.9);
        if (c.t > 0) return;
        r.emit(.pulse, e.pos, .init(54, 0), 0);
        for (r.ents()) |*o| {
            if (o.uid == e.uid or !o.isBody() or o.is(.volt_jelly)) continue;
            if (o.pos.dist(e.pos) < 54 and combat.sees(r, e.pos, o.pos)) _ = r.hurt(o, i.damage, .shock, e.ref(), .zero);
        }
        combat.electrify(r, e.pos.add(.init(0, e.half.y + 4)), i.damage, e.ref(), 0.5);
        return enter(c, .recover, 1.8);
    }
    const t = target orelse return drift(e, i.speed);
    hover(e, t.pos.add(.init(0, -14)), i.speed * 1.9, 0.05);
    if (c.t <= 0 and gap(e, t) < 46) enter(c, .windup, 0.55);
}

/// Ground that a burrower can dig through.
fn isSoft(r: *const Room, e: *const Ent) bool {
    return switch (r.field.at(grid.truncTile(e.pos.x), grid.truncTile(e.pos.y + e.half.y + 3)).mat) {
        .rock, .dirt, .moss, .ice, .flesh => true,
        else => false,
    };
}

/// Tunnels unseen beneath soft ground and erupts underfoot. Bare metal keeps it on the surface.
fn burrower(r: *Room, e: *Ent, i: Info, target: ?Sight) void {
    const c = &e.data.creature;
    const soft = isSoft(r, e);
    const feet = e.pos.add(.init(0, e.half.y));
    if (c.hidden and e.ground and !soft) c.hidden = false;
    const t = target orelse {
        if (e.ground and soft and c.state != .attack) c.hidden = true;
        return wander(r, e, 18);
    };
    switch (c.state) {
        .windup => {
            e.vel.x *= 0.7;
            if (r.tick_count % 5 == 0) r.emit(.dust, feet, .zero, 0);
            if (c.t > 0) return;
            c.hidden = false;
            e.vel = .init((t.pos.x - e.pos.x) * 0.9, -285);
            r.emit(.dust, feet, .zero, 0);
            return enter(c, .attack, 0.9);
        },
        .attack => {
            _ = bite(r, e, i.damage, .kinetic, 150, 0.7);
            if (c.t <= 0 and e.ground) enter(c, .recover, 1.7);
            return;
        },
        .recover => if (c.t > 0) {
            e.vel.x *= 0.85;
            _ = bite(r, e, i.damage * 0.5, .kinetic, 90, 0.7);
            return;
        },
        else => {},
    }
    c.state = .chase;
    if (soft and e.ground) c.hidden = true;
    face(e, t);
    walk(e, if (c.hidden) i.speed else i.speed * 0.5);
    if (@abs(t.pos.x - e.pos.x) < 14 and @abs(t.pos.y - e.pos.y) < 70 and e.ground) enter(c, .windup, 0.45);
}

/// Grazes on heat. Lobs embers when angered and detonates on death unless it was soaked first.
fn emberback(r: *Room, e: *Ent, i: Info, target: ?Sight) void {
    const c = &e.data.creature;
    const t = target orelse return wander(r, e, i.speed);
    face(e, t);
    if (c.state == .windup) {
        e.vel.x *= 0.8;
        if (c.t > 0) return;
        const gravity: f32 = 480;
        const time: f32 = 0.8;
        for (0..3) |_| {
            const dx = t.pos.x - e.pos.x + r.rng.range(-26, 26);
            const vel: Vec2 = .init(dx / time, (t.pos.y - e.pos.y) / time - 0.5 * gravity * time);
            _ = combat.shoot(r, e.ref(), .ember, e.pos.sub(.init(0, 8)), vel, i.damage, .fire, .{ .life = 3, .gravity = gravity });
        }
        return enter(c, .recover, 1.7);
    }
    const away = gap(e, t);
    if (away > 110) walk(e, i.speed * 1.4) else e.vel.x *= 0.85;
    if (c.t <= 0 and away < 170) enter(c, .windup, 0.5);
}

/// Circles overhead, dives, and sheds ice that freezes any water it lands in.
fn rimewing(r: *Room, e: *Ent, i: Info, target: ?Sight) void {
    const c = &e.data.creature;
    const t = target orelse return drift(e, i.speed * 0.5);
    face(e, t);
    switch (c.state) {
        .windup => {
            e.vel = e.vel.scale(0.85);
            if (c.t > 0) return;
            e.vel = t.pos.sub(e.pos).add(.init(0, 4)).normalized().scale(250);
            return enter(c, .attack, 0.7);
        },
        .attack => {
            if (bite(r, e, i.damage, .cold, 90, 0.7)) c.t = 0;
            if (c.t <= 0) enter(c, .recover, 1.1);
            return;
        },
        else => {},
    }
    hover(e, t.pos.add(.init(sway(e, 1.3) * 56, -62)), i.speed, 0.07);
    if (c.t > 0) return;
    if (r.rng.chance(0.5)) return enter(c, .windup, 0.35);
    for ([3]f32{ -24, 0, 24 }) |x| {
        const dir = t.pos.sub(e.pos).add(.init(x, 0)).normalized();
        _ = combat.shoot(r, e.ref(), .ice_shard, e.pos, dir.scale(190), i.damage * 0.6, .cold, .{ .life = 1.5 });
    }
    c.t = 1.5;
}

/// Cloaked ambusher that strikes from behind and slips away. Shock shorts out the cloak; lasers slide off.
fn stalker(r: *Room, e: *Ent, i: Info, target: ?Sight) void {
    const c = &e.data.creature;
    c.hidden = c.reveal <= 0 and e.burn <= 0 and (c.state == .idle or c.state == .chase);
    const t = target orelse return wander(r, e, i.speed * 0.35);
    const seen = t.left == (e.pos.x < t.pos.x);
    switch (c.state) {
        .windup => {
            e.vel.x *= 0.7;
            if (c.t > 0) return;
            face(e, t);
            e.vel = .init(if (e.left) -270 else 270, -150);
            return enter(c, .attack, 0.6);
        },
        .attack => {
            _ = bite(r, e, i.damage, .blade, 130, 1);
            if (c.t <= 0) enter(c, .recover, 1.6);
            return;
        },
        .recover => if (c.t > 0) {
            e.left = t.pos.x > e.pos.x;
            return walk(e, i.speed * 1.3);
        },
        else => {},
    }
    if (c.state != .chase) enter(c, .chase, 2.2);
    face(e, t);
    const away = gap(e, t);
    if (away < 84 and e.ground and (!seen or away < 50 or c.t <= 0)) {
        enter(c, .windup, 0.32);
    } else if (away > 70 or !seen) walk(e, i.speed) else e.vel.x *= 0.9;
}

/// Abandoned base security. Holds range and fires bursts; shock knocks it out of the air.
fn sentry(r: *Room, e: *Ent, i: Info, target: ?Sight) void {
    const c = &e.data.creature;
    const t = target orelse return drift(e, i.speed * 0.5);
    face(e, t);
    const off = e.pos.sub(t.pos);
    const side = if (off.dot(off) < 1) 1 else math.sign(off.x);
    hover(e, t.pos.add(.init(side * 96, -36 + sway(e, 2) * 12)), i.speed, 0.06);
    switch (c.state) {
        .attack => {
            if (c.t > 0) return;
            const aim = t.pos.sub(e.pos).normalized();
            const muzzle = e.pos.add(aim.scale(8));
            _ = combat.shoot(r, e.ref(), .bolt, muzzle, aim.scale(230), i.damage, .energy, .{ .life = 1.5 });
            r.emit(.muzzle, muzzle, aim, 0);
            c.t = 0.13;
            c.shots -= 1;
            if (c.shots <= 0) enter(c, .chase, 1.7);
        },
        .windup => if (c.t <= 0) {
            c.state = .attack;
            c.shots = if (e.elite) 6 else 3;
        },
        else => {
            c.state = .chase;
            if (c.t <= 0 and combat.sees(r, e.pos, t.pos)) enter(c, .windup, 0.4);
        },
    }
}

/// Herd grazer. Hurt one and the whole herd lowers its horns.
fn mosshorn(r: *Room, e: *Ent, i: Info, target: ?Sight) void {
    const c = &e.data.creature;
    const t = target orelse return wander(r, e, i.speed * 0.5);
    switch (c.state) {
        .windup => {
            e.vel.x = if (e.left) 18 else -18;
            if (c.t <= 0) enter(c, .attack, 0.55);
            return;
        },
        .attack => {
            e.vel.x = if (e.left) -185 else 185;
            if (bite(r, e, i.damage, .kinetic, 190, 0.7) or c.t <= 0) enter(c, .recover, 1.2);
            return;
        },
        .recover => if (c.t > 0) {
            e.vel.x *= 0.9;
            return;
        },
        else => {},
    }
    c.state = .chase;
    face(e, t);
    walk(e, i.speed * 1.3);
    if (gap(e, t) < 80 and e.ground) enter(c, .windup, 0.4);
}

/// Whether the wall ahead ends low enough to crawl over, with room to get there.
fn climbs(r: *const Room, e: *const Ent) bool {
    const x = grid.truncTile(e.pos.x);
    const ahead = grid.truncTile(e.pos.x + if (e.left) -e.half.x - 3 else e.half.x + 3);
    const foot = grid.truncTile(e.pos.y + e.half.y - 1);
    for (1..climb_most + 1) |up| {
        const y = foot - @as(i32, @intCast(up));
        if (r.field.solid(x, y)) return false;
        if (!r.field.solid(ahead, y)) return true;
    }
    return false;
}

/// Crawls after its target and throws the crystals off its back. Until they have grown again it is soft and shies away.
fn shardback(r: *Room, e: *Ent, i: Info, target: ?Sight) void {
    const c = &e.data.creature;
    if (c.state == .recover and c.t > 0) {
        if (target) |t| e.left = t.pos.x > e.pos.x;
        return walk(e, i.speed * 0.7);
    }
    const t = target orelse {
        c.state = .idle;
        return if (e.ground) wander(r, e, i.speed * 0.6) else walk(e, i.speed * 0.6);
    };
    _ = bite(r, e, i.damage, .blade, 110, 0.8);
    if (c.state == .windup) {
        e.vel.x *= 0.8;
        if (c.t > 0) return;
        const back = e.pos.sub(.init(0, e.half.y + 3));
        for (0..shards) |n| {
            const time = r.rng.range(0.6, 1);
            const off = t.pos.sub(back).add(.init((math.float(n) - (shards - 1) / 2) * 16, 0));
            const vel: Vec2 = .init(off.x / time, off.y / time - 0.5 * shard_gravity * time);
            _ = combat.shoot(r, e.ref(), .shard, back, vel, i.damage, .kinetic, .{ .life = 3, .gravity = shard_gravity });
        }
        r.emit(.shatter, back, .zero, @backingInt(grid.Mat.crystal));
        return enter(c, .recover, regrow_time);
    }
    if (c.state != .chase) enter(c, .chase, 0.6);
    face(e, t);
    walk(e, i.speed);
    if (c.t <= 0 and e.ground and gap(e, t) < 140) enter(c, .windup, 0.7);
}

/// Lightning fast in water and helpless out of it.
fn eel(r: *Room, e: *Ent, i: Info, target: ?Sight) void {
    const c = &e.data.creature;
    if (r.field.view().atPos(e.pos).fluid != .water) {
        c.state = .recover;
        if (e.ground) e.vel = .init(r.rng.range(-60, 60), -130);
        e.hp -= 3 * dt;
        if (e.hp <= 0) r.kill(e, .none);
        return;
    }
    var goal = c.home.add(.init(sway(e, 0.7) * 50, sway(e, 1) * 6));
    const hunting = target != null and target.?.wet;
    c.state = if (hunting) .attack else .idle;
    if (hunting) {
        goal = if (c.t > 0) e.pos.add(e.vel) else target.?.pos;
        if (bite(r, e, i.damage, .kinetic, 60, 0.9)) c.t = 0.7;
    }
    hover(e, goal, if (hunting) i.speed else 40, 0.08);
    const ahead = grid.truncTile(e.pos.y + e.vel.y * 0.05 - e.half.y);
    if (e.vel.y < 0 and r.field.at(grid.truncTile(e.pos.x), ahead).fluid != .water) e.vel.y = 0;
    if (@abs(e.vel.x) > 4) e.left = e.vel.x < 0;
}

/// The ship's immune system. Ignores hunters until the ship is cut, then swarms, latches on and feeds.
fn phage(r: *Room, e: *Ent, i: Info, target: ?Sight) void {
    const c = &e.data.creature;
    const t = target orelse return drift(e, i.speed * 0.4);
    face(e, t);
    if (c.state == .recover and c.t > 0) {
        e.vel = e.vel.scale(0.96);
        return;
    }
    c.state = if (gap(e, t) < 40) .attack else .chase;
    const circle: Vec2 = .init(sway(e, 5) * 12, math.cos(e.age * 4 + math.float(e.id)) * 10);
    hover(e, t.pos.add(circle), i.speed, 0.08);
    if (!bite(r, e, i.damage, .kinetic, 30, 0.6)) return;
    e.hp = @min(e.max_hp, e.hp + 5);
    c.shots += 1;
    if (@mod(c.shots, 4) != 0) return;
    e.vel = e.pos.sub(t.pos).add(.init(0.01, -8)).normalized().scale(160);
    enter(c, .recover, 0.9);
}

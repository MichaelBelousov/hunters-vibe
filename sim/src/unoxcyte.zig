//! The unoxcyte: a body of living liquid as big as a corridor. It has no fixed shape, so instead of colliding with walls it
//! flows along a trail of places with room for it, and its box takes the shape of whatever space is there. Among its own
//! flesh it now and then leaves the floor to crawl over the wall behind, wherever it likes. A mouth forms on the side
//! where it touches a player and holds on until they have fought their way out.
const std = @import("std");
const grid = @import("grid.zig");
const math = @import("math.zig");
const defs = @import("defs.zig");
const body = @import("body.zig");
const player = @import("player.zig");
const combat = @import("combat.zig");
const entity = @import("entity.zig");
const Room = @import("Room.zig");
const Trail = @import("Trail.zig");
const Vec2 = @import("Vec2.zig").Vec2;
const Ent = entity.Ent;
const Creature = entity.Creature;

const dt = Room.dt;
const tile: f32 = grid.tile;

pub const speed: f32 = 58;
const crawl_speed: f32 = 44;
/// Seconds between changes from floor to wall and back.
const shift_least = 30;
const shift_most = 120;
const fall_speed: f32 = 170;
/// Half of what its box covers, which stays about the same however it is squeezed.
const bulk: f32 = 1050;
const lowest: f32 = 4 * tile;
const tallest: f32 = 6 * tile;
/// Newcomers have this many seconds before it notices them.
const settle_time = 1.5;
const trail_ticks = 15;
/// Steps from the players at which it is found.
const hiding_distance = 40;
/// Pixels between its surface and a player when a mouth forms, and as far as that pulls.
const mouth_range = 10;
const pull_range = 18;
const pull_speed: f32 = 85;
const windup = 0.6;
const pull_time = 1.3;
const pause = 1.1;
const bite_time = 0.5;
const bite_damage = 5;
/// What it takes to get loose: attacks, or damage.
const attacks_to_escape = 10;
const damage_to_escape = 150;
const let_go_time = 2.5;

pub fn think(r: *Room, e: *Ent) void {
    const c = &e.data.creature;
    c.t -= dt;
    c.hit_cool = @max(0, c.hit_cool - dt);
    const from = e.pos;
    shift(r, c);
    if (e.stun > 0) {
        letGo(r, e);
        rest(c, 0.3);
    } else {
        act(r, e);
        if (c.state == .chase or c.state == .idle or c.state == .recover) flow(r, e);
    }
    takeShape(r, e);
    e.vel = e.pos.sub(from).scale(1 / dt);
}

/// Takes to the wall or back to the floor when it is time for that.
fn shift(r: *Room, c: *Creature) void {
    if (!r.living) {
        c.crawling = false;
        return;
    }
    c.shift -= dt;
    if (c.shift <= 0) turn(r, c, !c.crawling);
}

fn turn(r: *Room, c: *Creature, crawling: bool) void {
    c.crawling = crawling;
    c.shift = r.rng.range(shift_least, shift_most);
    r.trails[@backingInt(Trail.Gait.ooze)].until = 0;
}

fn rest(c: *Creature, seconds: f32) void {
    c.state = .recover;
    c.t = seconds;
}

fn act(r: *Room, e: *Ent) void {
    const c = &e.data.creature;
    if (c.grip > 0) return hold(r, e);
    if (c.state == .recover and c.t > 0) return;
    const prey = nearest(r, e) orelse {
        c.state = .idle;
        c.target = .none;
        return;
    };
    c.target = prey.ref();
    e.left = prey.pos.x < e.pos.x;
    if (c.state == .windup or c.state == .attack) e.angle = prey.pos.sub(e.pos).angle();
    switch (c.state) {
        .windup => if (c.t <= 0) {
            c.state = .attack;
            c.t = pull_time;
        },
        .attack => {
            for (r.ents()) |*p| {
                if (isPrey(p) and gap(e, p) < pull_range and combat.sees(r, e.pos, p.pos)) pull(r, e, p);
            }
            if (c.t <= 0 and c.grip <= 0) rest(c, pause);
        },
        else => {
            c.state = .chase;
            if (c.away != null or c.hit_cool > 0 or gap(e, prey) > mouth_range or !combat.sees(r, e.pos, prey.pos)) return;
            c.state = .windup;
            c.t = windup;
        },
    }
}

fn isPrey(p: *const Ent) bool {
    return p.kind == .player and !p.dead and p.age > settle_time;
}

fn nearest(r: *Room, e: *const Ent) ?*Ent {
    var best: ?*Ent = null;
    for (r.ents()) |*p| {
        if (isPrey(p) and (best == null or p.pos.dist(e.pos) < best.?.pos.dist(e.pos))) best = p;
    }
    return best;
}

/// Between its box and that of someone else.
fn gap(e: *const Ent, o: *const Ent) f32 {
    const d = o.pos.sub(e.pos);
    return Vec2.init(@max(0, @abs(d.x) - e.half.x - o.half.x), @max(0, @abs(d.y) - e.half.y - o.half.y)).len();
}

/// Drags a player closer, and closes on them once they touch.
fn pull(r: *Room, e: *Ent, o: *Ent) void {
    const c = &e.data.creature;
    const p = r.playerOf(o).?;
    if (p.move.dash_time > 0 or o.invuln > 0) return;
    if (gap(e, o) < 5 and c.grip <= 0) {
        c.grip = 1;
        c.t = bite_time;
        c.target = o.ref();
        e.angle = o.pos.sub(e.pos).angle();
        p.move.held = true;
        r.emit(.splash, o.pos, .zero, 0);
        return;
    }
    var vel = e.pos.sub(o.pos).normalized().scale(pull_speed);
    _ = body.move(r.field.view(), &p.move.pos, &vel, o.half, .{ .dt = dt, .grounded = p.move.ground, .barriers = .{ .gates = r.gates, .abilities = p.abilities } });
    o.pos = p.move.pos;
}

/// Feeds on whoever it caught.
fn hold(r: *Room, e: *Ent) void {
    const c = &e.data.creature;
    const o = r.resolve(c.target) orelse return letGo(r, e);
    if (o.dead or gap(e, o) > 24) return letGo(r, e);
    e.angle = o.pos.sub(e.pos).angle();
    r.playerOf(o).?.move.held = true;
    if (c.t > 0) return;
    c.t = bite_time;
    r.emit(.blood, o.pos, e.pos.sub(o.pos).normalized(), 0);
    _ = r.hurt(o, bite_damage, .kinetic, e.ref(), .zero);
}

/// Counts what a held player does towards getting loose. `effort` is a fraction of what that takes.
fn struggle(r: *Room, e: *Ent, effort: f32) void {
    const c = &e.data.creature;
    if (c.grip <= 0) return;
    if (c.grip - effort <= 0.001) letGo(r, e) else c.grip -= effort;
}

pub fn attacked(r: *Room, by: *const Ent) void {
    for (r.ents()) |*e| {
        if (e.is(.unoxcyte) and e.data.creature.target.eql(by.ref())) struggle(r, e, 1.0 / @as(f32, attacks_to_escape));
    }
}

pub fn wounded(r: *Room, e: *Ent, source: entity.Ref, damage: f32) void {
    if (e.data.creature.target.eql(source)) struggle(r, e, damage / damage_to_escape);
}

fn letGo(r: *Room, e: *Ent) void {
    const c = &e.data.creature;
    if (c.grip <= 0) return;
    c.grip = 0;
    c.hit_cool = let_go_time;
    rest(c, pause);
    const o = r.resolve(c.target) orelse return;
    if (o.dead) return;
    const p = r.playerOf(o).?;
    p.move.held = false;
    p.move.vel = .init(if (o.pos.x < e.pos.x) -240 else 240, -190);
    o.invuln = @max(o.invuln, 0.5);
    r.emit(.splash, o.pos, .zero, 0);
}

fn tileAt(p: Vec2) Trail.Step {
    return .{ .x = grid.tileOf(p.x), .y = math.round(p.y / tile) };
}

/// Pours along the trail, in surges, and drops where there is nothing to cling to.
fn flow(r: *Room, e: *Ent) void {
    const c = &e.data.creature;
    const f = &r.field;
    const here = tileAt(c.home);
    if (!Trail.roomy(f, here.x, here.y)) {
        if (Trail.nearestRoomy(f, c.home, 12)) |near| approach(&c.home, Trail.middle(near), speed * 2 * dt);
        return;
    }
    const held = c.crawling or Trail.clings(f, here.x, here.y);
    const goal: ?Vec2 = c.away orelse if (r.resolve(c.target)) |prey| prey.pos else null;
    const way = if (goal) |at| ahead(r, e, here, at) else null;
    if (way == null and goal != null and r.living and !c.crawling) turn(r, c, true);
    const next = way orelse
        if (!c.crawling and !Trail.rests(f, here.x, here.y) and Trail.roomy(f, here.x, here.y + 1)) Trail.Step{ .x = here.x, .y = here.y + 1 } else here;
    const cold = 1 - 0.5 * @min(1, e.chill);
    const pace = if (!held and next.y > here.y) fall_speed else (if (c.crawling) crawl_speed else speed) * cold * (0.6 + 0.8 * @max(0, math.sin(e.age * 3.2)));
    if (c.state != .recover or !held) approach(&c.home, Trail.middle(next), pace * dt);
}

fn ahead(r: *Room, e: *const Ent, here: Trail.Step, goal: Vec2) ?Trail.Step {
    const c = &e.data.creature;
    const t = &r.trails[@backingInt(Trail.Gait.ooze)];
    const gait: Trail.Gait = if (c.crawling) .crawl else .ooze;
    const who = if (c.away != null) std.math.maxInt(u32) else c.target.uid;
    if (r.tick_count >= t.until or t.goal != who) t.update(&r.field, gait, who, goal, r.tick_count + trail_ticks);
    return t.towards(&r.field, gait, here, goal);
}

fn approach(p: *Vec2, goal: Vec2, by: f32) void {
    const d = goal.sub(p.*);
    const len = d.len();
    p.* = if (len <= by) goal else p.add(d.scale(by / len));
}

/// Fills the height there is and spreads out sideways when there is little.
fn takeShape(r: *Room, e: *Ent) void {
    const c = &e.data.creature;
    const at = tileAt(c.home);
    var high = lowest;
    for (3..5) |k| {
        if (high >= tallest or r.field.solid(at.x, at.y - @as(i32, @intCast(k)))) break;
        high += tile;
    }
    const half_h = player.approach(e.half.y, high / 2, 20 * dt);
    e.half = .init(bulk / (2 * half_h), half_h);
    e.pos = .init(c.home.x, c.home.y + 2 * tile - half_h);
    e.ground = !c.crawling and Trail.rests(&r.field, at.x, at.y);
}

/// The nearest place to a point that it fits in, or null if there is none.
pub fn placeNear(r: *const Room, at: Vec2) ?Vec2 {
    return Trail.middle(Trail.nearestRoomy(&r.field, at, 10) orelse return null);
}

/// Somewhere to be found by the players in the room rather than find them.
pub fn hidingPlace(r: *Room) ?Vec2 {
    const p = for (r.ents()) |*e| {
        if (e.kind == .player and !e.dead) break e;
    } else return null;
    const t = &r.trails[@backingInt(Trail.Gait.ooze)];
    t.update(&r.field, if (r.living) .crawl else .ooze, p.uid, p.pos, 0);
    var best: ?Vec2 = null;
    var most: u16 = 0;
    for (0..60) |_| {
        const s: Trail.Step = .{ .x = @intCast(r.rng.below(@intCast(r.field.w))), .y = @intCast(r.rng.below(@intCast(r.field.h))) };
        const d = t.distance(&r.field, s) orelse continue;
        if (d <= most or !(r.living or Trail.rests(&r.field, s.x, s.y))) continue;
        most = d;
        best = Trail.middle(s);
        if (d > hiding_distance) break;
    }
    return if (most > hiding_distance / 2) best else null;
}

/// Puts one that came from elsewhere in the room, with its middle at a place it fits. Null if the room is full.
pub fn arrive(r: *Room, e: Ent, at: Vec2) ?u32 {
    var guest = e;
    const c = &guest.data.creature;
    guest.uid = 0;
    guest.pos = at;
    c.home = at;
    c.grip = 0;
    c.away = null;
    c.target = .none;
    c.crawling = false;
    if (r.living) turn(r, c, r.rng.chance(0.5));
    c.state = .chase;
    guest.stun = 0;
    guest.frozen = 0;
    const uid = r.add(guest).uid;
    r.flush();
    return if (r.resolve(.{ .uid = uid }) != null) uid else null;
}

/// Everything it was digesting.
pub fn spill(r: *Room, e: *const Ent) void {
    for (0..8) |_| _ = r.drop(.ingredient, @backingInt(defs.Ingredient.biomass), e.pos, .{});
    for (0..2) |_| {
        _ = r.drop(.module, @intCast(r.rng.below(defs.count(defs.Module))), e.pos, .{});
        _ = r.drop(.medkit, 0, e.pos, .{});
    }
    _ = r.drop(.weapon, @backingInt(defs.loot.roll(&r.rng, 2)), e.pos, .{});
    r.emit(.pulse, e.pos, .init(70, 0), 3);
}

//! Weapons that set each other up: cold, position swaps, energy walls, mines and discs that bank off everything.
const std = @import("std");
const grid = @import("grid.zig");
const math = @import("math.zig");
const defs = @import("defs.zig");
const body = @import("body.zig");
const combat = @import("combat.zig");
const entity = @import("entity.zig");
const Room = @import("Room.zig");
const Vec2 = @import("Vec2.zig").Vec2;
const Ent = entity.Ent;
const Ref = entity.Ref;

const dt = Room.dt;
const tile: f32 = grid.tile;
const wall_seconds: f32 = 7;
const fuse_seconds: f32 = 0.5;
const breath_seconds: f32 = 12;
const breath_refill: f32 = 1.2;
const wall_height = 7;
const max_bounces = 10;
const max_mines = 5;
const scan_reach = 130;
const scan_seconds: f32 = 2;
/// For more of what was scanned before.
const rescan_seconds: f32 = 0.2;
/// How much faster a scan fades than it fills while the aim is off the target.
const scan_fade = 4;

pub fn announce(r: *Room, c: entity.Combo, at: Vec2) void {
    r.emit(.combo, at.sub(.init(0, 14)), .zero, @backingInt(c));
}

pub fn chill(r: *Room, e: *Ent, base: f32) void {
    if (!e.isBody() or e.frozen > 0 or e.chill_proof > 0 or e.dead) return;
    var amount = base;
    if (e.wet > 0) amount *= 2;
    if (e.elite or e.is(.bulwark) or e.is(.unoxcyte)) amount *= 0.5;
    e.chill += amount;
    if (e.chill < 1) return;
    e.chill = 0;
    e.burn = 0;
    e.frozen = if (e.kind == .player) 1.3 else 3;
    e.stun = @max(e.stun, e.frozen);
    if (r.playerOf(e)) |p| p.move.vel.x = 0 else e.vel.x = 0;
    r.emit(.pulse, e.pos, .init(20, 0), 1);
}

pub fn tickCold(e: *Ent) void {
    e.chill = @max(0, e.chill - 0.25 * dt);
    e.chill_proof = @max(0, e.chill_proof - dt);
    if (e.frozen <= 0) return;
    e.frozen -= dt;
    if (e.frozen <= 0) e.chill_proof = 2.5;
}

/// Blades and blasts break frozen bodies apart; sudden heat cracks them. Either way they are free afterwards. Returns
/// how much harder the blow lands.
pub fn breakIce(r: *Room, e: *Ent, amount: f32, t: defs.DamageType) f32 {
    const heat = t == .fire and amount >= 3;
    const blow = (t == .blade or t == .blast) and amount >= 5;
    if (e.frozen <= 0 or !(heat or blow)) return 1;
    e.frozen = 0;
    e.stun = 0;
    e.chill_proof = 2.5;
    r.emit(.shatter, e.pos, .zero, @backingInt(grid.Mat.ice));
    announce(r, if (heat) .thermal_shock else .shatter, e.pos);
    return if (heat) 3 else 2.5;
}

pub fn tickBreath(r: *Room, e: *Ent) void {
    const p = r.playerOf(e).?;
    const head = r.field.view().atPos(e.pos.sub(.init(0, 6)));
    if (head.fluid != .water or head.level < 3) {
        p.breath = @min(1, p.breath + dt / breath_refill);
        return;
    }
    p.breath = @max(0, p.breath - dt / breath_seconds);
    if (p.breath > 0 or r.tick_count % 30 != 0) return;
    r.emit(.splash, e.pos.sub(.init(0, 8)), .zero, 0);
    _ = r.hurt(e, 7, .kinetic, .none, .zero);
}

pub fn useFreeze(g: *combat.Grip, from: Vec2, aim: Vec2) void {
    const r = g.r;
    if (!heatUp(g, from)) return;
    g.wear(dt);
    const big = g.w.big();
    var hit = combat.trace(r, from, aim, if (big) 190 else 130, 0, combat.Targets{ .owner = g.e.ref() });
    var d: f32 = 0;
    while (d <= hit.dist + 3) : (d += tile * 0.5) {
        const q = from.add(aim.scale(d));
        const x = grid.truncTile(q.x);
        const y = grid.truncTile(q.y);
        const c = r.field.at(x, y);
        if (c.fire > 0) r.field.setFire(x, y, 0);
        if (c.fluid == .none or !r.rng.chance(0.3)) continue;
        r.field.setMat(x, y, if (c.fluid == .water) .ice else .obsidian);
        hit.pos = q;
        hit.ent = null;
        break;
    }
    r.emit(.frost, from, hit.pos, 0);
    const e = hit.ent orelse return;
    e.burn = 0;
    _ = r.hurt(e, combat.power(g.p, &g.w) * dt, .cold, g.e.ref(), .zero);
    chill(r, e, @as(f32, if (big) 1.1 else 0.75) * dt);
}

/// Whether a player could point a scanner at it: everything they can see that is not part of the terrain.
fn scannable(e: *const Ent, p: *const entity.Player) bool {
    if (e.dead) return false;
    return switch (e.data) {
        .shot => e.shotKind() == .bomb or e.shotKind() == .mine,
        .creature => |c| !(e.is(.burrower) and c.hidden),
        .pickup => |item| p.bag.wants(e.pickupKind().?, item.item),
        else => true,
    };
}

/// Reads whatever it is held on for long enough, and tells its owner once.
pub fn useScanner(g: *combat.Grip, muzzle: Vec2, aim: Vec2) void {
    const r = g.r;
    // Things at the player's feet are closer than the muzzle.
    const from = g.e.pos;
    const w = &g.w;
    const reach = combat.traceTiles(r, from, aim, scan_reach).dist + 2;
    var end = from.add(aim.scale(reach));
    var best = std.math.inf(f32);
    var found: ?*const Ent = null;
    var around: ?*const Ent = null;
    for (r.ents()) |*e| {
        if (e.uid == g.e.uid or !scannable(e, g.p)) continue;
        const d = combat.rayBox(from, aim, e.pos, e.half.add(.splat(3))) orelse continue;
        if (d > reach) continue;
        const to = e.pos.sub(from);
        // What lies underfoot only counts while the aim is on nothing else.
        if (e.kind != .creature and (d == 0 or to.dot(to) < 12 * 12)) {
            if (around == null or e.half.x * e.half.y < around.?.half.x * around.?.half.y) around = e;
            continue;
        }
        // Creatures come before what they hide behind, then whatever the aim goes through the middle of. Stays on its target.
        var miss = @abs(to.x * aim.y - to.y * aim.x) / @max(1, to.len()) * 30 + d * 0.04;
        if (e.kind == .creature) miss -= 20;
        if (w.focus_id == e.id) miss -= if (e.kind == .creature) 10 else 3;
        if (miss >= best) continue;
        best = miss;
        found = e;
    }
    const e = found orelse around orelse {
        if (w.focus < 1) w.focus = @max(0, w.focus - scan_fade * dt / scan_seconds);
        return r.emit(.scan, muzzle, end, 0);
    };
    end = e.pos;
    const was = if (w.focus_id == e.id) w.focus else 0;
    w.focus = @min(1, was + dt / if (g.p.scanned.has(e)) rescan_seconds else scan_seconds);
    w.focus_id = e.id;
    r.emit(.scan, muzzle, end, math.int(1 + w.focus * 254));
    if (was >= 1 or w.focus < 1) return;
    g.p.scanned.add(e);
    r.notices.add(.{
        .player = g.e.uid & ~@as(u32, Room.player_bit),
        .kind = .scanned,
        .item_kind = @backingInt(e.kind),
        .item = e.sub,
        .level = if (e.data == .pickup) e.data.pickup.item else 0,
    });
}

/// Returns false while the weapon is too hot to fire.
pub fn heatUp(g: *combat.Grip, at: Vec2) bool {
    const w = &g.w;
    if (w.overheated) return false;
    w.heat += dt * @as(f32, if (w.big()) 0.72 else 1.1);
    w.overheated = w.heat >= 1;
    if (w.overheated) g.r.emit(.steam, at, .zero, 0);
    return !w.overheated;
}

/// The nearest place around a point where a body fits, clear of gates.
fn fitAt(r: *const Room, at: Vec2, half: Vec2) ?Vec2 {
    for (0..5) |ring| for (0..8) |k| {
        const reach = @as(i32, @intCast(ring)) * 4;
        const n: i32 = @intCast(k);
        const p = if (ring == 0) at else at.add(.init(math.float((@mod(n, 3) - 1) * reach), math.float((@divTrunc(n, 3) - 2) * reach)));
        if (p.x < 8 + half.x or p.x > r.width() - 8 - half.x or p.y < 8 + half.y or p.y > r.height() - 8 - half.y) continue;
        if (body.overlaps(r.field.view(), p, half)) continue;
        const gated = for (r.gates) |g| {
            if (g.overlaps(p, half)) break true;
        } else false;
        if (!gated) return p;
    };
    return null;
}

fn put(r: *Room, e: *Ent, at: Vec2) void {
    e.pos = at;
    if (r.playerOf(e)) |p| {
        p.move.pos = at;
        p.move.climb = false;
    }
}

/// Trades places, feet to feet. Works on people, animals, crates and anything about to explode.
pub fn swapPlaces(r: *Room, e: *Ent, o: *Ent, daze: f32) bool {
    if (e.dead or o.dead or o.kind == .boss or o.kind == .bank or o.kind == .flora or o.kind == .lock or o.is(.unoxcyte)) return false;
    const mine = fitAt(r, .init(o.pos.x, o.pos.y + o.half.y - e.half.y), e.half);
    const theirs = fitAt(r, .init(e.pos.x, e.pos.y + e.half.y - o.half.y), o.half);
    if (mine == null or theirs == null) {
        r.emit(.deflect, o.pos, .zero, 0);
        return false;
    }
    r.emit(.teleport, e.pos, .zero, 0);
    r.emit(.teleport, o.pos, .zero, 0);
    put(r, e, mine.?);
    put(r, o, theirs.?);
    if (o.data == .shot) {
        o.data.shot.stuck = false;
        o.data.shot.owner = e.ref();
        o.vel = .zero;
    } else o.stun = @max(o.stun, daze);
    return true;
}

/// Rounds halves to even.
fn round(v: f32) i32 {
    const near = @round(v);
    return math.int(if (@abs(v - @trunc(v)) == 0.5) 2 * @round(v / 2) else near);
}

/// Stands a wall of light on the nearest floor below, or in mid-air if there is none.
pub fn raiseWall(r: *Room, e: *Ent, at: Vec2, normal: Vec2) void {
    const field = &r.field;
    const s = e.data.shot;
    const x = std.math.clamp(grid.tileOf(at.x) + round(normal.x), 2, field.w - 3);
    var y = grid.tileOf(at.y);
    if (field.solid(x, y)) y -= 1;
    var foot = y;
    for (0..14) |_| {
        if (!field.open(x, foot + 1) or field.view().rests(x, foot + 1)) break;
        foot += 1;
    }
    if (foot - y >= 14) foot = y + wall_height / 2;
    const height: i32 = if (s.alt) wall_height + 5 else wall_height;
    const seconds = if (s.alt) wall_seconds * 1.6 else wall_seconds;
    var cy = foot;
    while (cy > foot - height) : (cy -= 1) {
        const m = field.at(x, cy).mat;
        if (cy < 1 or (m != .empty and m != .energy)) break;
        const c = grid.center(x, cy);
        const blocked = for (r.ents()) |*o| {
            const large = o.isBody() or o.kind == .boss or o.kind == .bank or o.kind == .lock;
            if (!o.dead and large and o.overlaps(c, .splat(tile / 2 + 1))) break true;
        } else false;
        if (blocked) continue;
        field.setMat(x, cy, .energy);
        const i = field.index(x, cy);
        for (r.walls.slice(), 0..) |w, k| {
            if (w.cell != i) continue;
            r.walls.removeAt(k);
            break;
        }
        r.walls.add(.{ .cell = i, .due = r.tick_count + @as(u32, @intCast(math.int(seconds * 60))), .owner = s.owner.orElse(e.ref()) });
    }
    r.emit(.pulse, at, .init(24, 0), 0);
}

pub fn tickWalls(r: *Room) void {
    const field = &r.field;
    var k = r.walls.len;
    while (k > 0) {
        k -= 1;
        const w = r.walls.buf[k];
        const gone = field.cells[w.cell].mat != .energy;
        if (!gone and r.tick_count < w.due) continue;
        if (!gone) {
            field.setMat(@mod(@as(i32, w.cell), field.w), @divTrunc(@as(i32, w.cell), field.w), .empty);
            r.emit(.deflect, r.cellCenter(w.cell), .zero, 0);
        }
        r.walls.removeAt(k);
    }
    if (r.walls.len == 0 or r.tick_count % 15 != 0) return;
    for (r.ents()) |*e| {
        if (e.dead or !e.isBody()) continue;
        for (r.walls.slice()) |w| {
            const c = r.cellCenter(w.cell);
            if (e.uid == w.owner.uid or !e.overlaps(c, .splat(tile / 2 + 2))) continue;
            _ = r.hurt(e, 4, .energy, w.owner, .init(math.sign(e.pos.x - c.x) * 90, 0));
            break;
        }
    }
}

pub fn mineTripped(r: *Room, s: *const Ent) bool {
    if (s.shotKind() != .mine or !(s.age > 0.7)) return false;
    for (r.ents()) |*e| {
        if (e.dead or e.uid == s.data.shot.owner.uid or !e.isBody()) continue;
        if (e.pos.dist(s.pos) < 20 + e.half.x and combat.sees(r, s.pos, e.pos)) return true;
    }
    return false;
}

/// Lays a mine, retiring the owner's oldest once they have too many.
pub fn layMine(r: *Room, owner: Ref, at: Vec2, vel: Vec2, damage: f32, big: bool) void {
    const most: usize = if (big) max_mines * 2 else max_mines;
    var laid: usize = 0;
    var oldest: ?*Ent = null;
    for ([2][]Ent{ r.ents(), r.freshEnts() }) |list| for (list) |*e| {
        if (e.shotKind() != .mine or e.dead or !e.data.shot.owner.eql(owner)) continue;
        laid += 1;
        if (oldest == null or e.age > oldest.?.age) oldest = e;
    };
    if (laid >= most) oldest.?.dead = true;
    _ = combat.shoot(r, owner, .mine, at, vel, damage, .blast, .{ .life = 90, .gravity = 620 });
}

/// Each bounce adds damage, and the disc leans toward anything it can see on the way out.
pub fn bounceDisc(r: *Room, e: *Ent, hit: combat.TraceHit) void {
    const s = &e.data.shot;
    s.bounces += 1;
    if (s.bounces > max_bounces) {
        e.dead = true;
        r.emit(.spark, e.pos, .zero, 0);
        return;
    }
    const wall = r.field.at(hit.x, hit.y).mat == .energy;
    combat.chipTile(r, hit.x, hit.y, if (wall) 0 else s.damage * 0.4, s.type);
    const speed = @min(560, e.vel.len() * @as(f32, if (wall) 1.25 else 1.03));
    var dir = e.vel.reflect(hit.normal).normalized();
    s.damage *= if (wall) 1.5 else 1.2;
    e.pos = hit.pos.add(hit.normal);
    var mark: ?*Ent = null;
    var best: f32 = 170;
    for (r.ents()) |*o| {
        if (!combat.shootable(o, s.owner) or o.kind == .flora or o.kind == .crate) continue;
        const d = o.pos.sub(e.pos);
        const len = d.len();
        if (len >= best or len < 1 or Vec2.init(d.x / len, d.y / len).dot(dir) < 0.8 or !combat.sees(r, e.pos, o.pos)) continue;
        best = len;
        mark = o;
    }
    if (mark) |o| dir = o.pos.sub(e.pos).normalized();
    e.vel = dir.scale(speed);
    r.emit(.spark, e.pos, .zero, 0);
}

pub fn bounceGrenade(r: *Room, e: *Ent, hit: combat.TraceHit, dir: Vec2) void {
    const s = &e.data.shot;
    if (hit.ent) |o| {
        if (o.burn > 0) return combat.detonate(r, e, .{ .fiery = true });
        s.alt = true;
        e.vel = .init(-dir.x * 45, -60);
        return;
    }
    e.pos = hit.pos.add(hit.normal.scale(1.5));
    e.vel = e.vel.reflect(hit.normal).scale(0.45);
    if (hit.normal.y < -0.5 and s.fuse < 0) s.fuse = fuse_seconds;
}

const slam_damage = [4]f32{ 0, 18, 28, 38 };
const slam_radius = [4]f32{ 0, 42, 50, 58 };

/// The shockwave of a power jump. It passes over explosives and leaves the ground whole.
pub fn slam(r: *Room, e: *Ent) void {
    const p = r.playerOf(e).?;
    const level = body.level(p.abilities, .power_jump);
    if (level == 0 or p.slam_cool > 0) return;
    p.slam_cool = 0.3;
    const at = e.pos.add(.init(0, e.half.y - 2));
    r.emit(.pulse, at, .init(slam_radius[level], 0), 4);
    for (r.ents()) |*o| {
        if (!combat.shootable(o, e.ref()) or o.pos.dist(at) > slam_radius[level] + o.half.x or !combat.sees(r, e.pos, o.pos)) continue;
        const away: f32 = if (o.pos.x < at.x) -1 else 1;
        _ = r.hurt(o, slam_damage[level], .blast, e.ref(), .init(away * 170, -120));
    }
}

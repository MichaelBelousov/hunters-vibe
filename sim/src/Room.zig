//! One room's live state. Everything is allocated when the room is made; stepping it never allocates. When a list is
//! full, further entities, effects or notices are dropped.
const std = @import("std");
const grid = @import("grid.zig");
const math = @import("math.zig");
const defs = @import("defs.zig");
const body = @import("body.zig");
const player = @import("player.zig");
const entity = @import("entity.zig");
const Field = @import("Field.zig");
const CellSim = @import("CellSim.zig");
const Rng = @import("Rng.zig");
const Bag = @import("Bag.zig");
const Vec2 = @import("Vec2.zig").Vec2;
const combat = @import("combat.zig");
const gadgets = @import("gadgets.zig");
const creatures = @import("creatures.zig");
const boss = @import("boss.zig");
const unoxcyte = @import("unoxcyte.zig");
const Trail = @import("Trail.zig");
const Command = @import("command.zig").Command;
const Ent = entity.Ent;
const Player = entity.Player;
const Ref = entity.Ref;

const Room = @This();

pub const dt = player.dt;
const tile: f32 = grid.tile;
pub const max_fx = 90;
const max_notices = 32;
const max_events = 16;
const max_wounds = 1024;
const heal_min = 600;
const heal_max = 960;
pub const medkit_heal = 45;
/// Health comes back by itself, per second, once a player has gone this many seconds without losing any.
pub const regen = 1;
pub const regen_delay = 5;
const portal_half: Vec2 = .init(28, 42);
const use_reach: f32 = 26;
/// Set in the uid of every player, so they never collide with a room's own numbering.
pub const player_bit = 1 << 31;
/// Lost each second while on fire.
pub const burn_damage = 7;

pub const SpawnKind = enum(u8) { creature, flora, crate, lamp, terminal, portal, weapon, module, medkit, ability, boss, generator, part };
/// Something to put in a new room. The position is where its feet go.
pub const Spawn = extern struct { kind: SpawnKind, sub: u8 = 0, elite: bool = false, pos: Vec2 };

pub const Options = struct {
    w: u16,
    h: u16,
    cells: []const grid.Cell,
    gates: []const body.Gate = &.{},
    spawns: []const Spawn = &.{},
    /// Where the feet of security terminals go once someone sets off the lockdown. None means there never is one.
    locks: []const Vec2 = &.{},
    ring: u32 = 0,
    /// Whether predators here go after other creatures for food.
    hungry: bool = false,
    /// Whether the wall behind is flesh, which the unoxcyte can crawl on.
    living: bool = false,
    seed: u64,
    /// What the pattern of sprays is drawn from. Players know it, unlike `seed`, which decides everything else.
    spray_seed: u32 = 0,
    /// Most entities at once, players included.
    max_ents: u16 = 256,
    max_players: u16 = 8,
};

/// A player between rooms.
pub const Traveler = struct {
    ent: Ent,
    player: Player,

    /// `id` tells players apart for as long as they are connected. `sub` is what clients see.
    pub fn init(id: u32, sub: u8) Traveler {
        var t: Traveler = .{
            .ent = .{ .uid = id | player_bit, .kind = .player, .sub = sub, .half = player.half, .hp = 100, .max_hp = 100 },
            .player = .{ .move = .{ .face = 1 } },
        };
        _ = give(&t.ent, &t.player, .weapon, @backingInt(defs.WeaponType.sidearm), .{});
        return t;
    }
};

pub const max_locks = 4;
const Lockdown = enum { none, armed, active, over };
/// How far from every door someone has to be to set off a lockdown.
const lock_depth = 100;

pub const Heat = struct { key: i32, value: f32 };
pub const Wall = struct { cell: u16, due: u32, owner: Ref };
const Wound = struct { cell: u16, due: u32 };

fn List(comptime T: type, comptime capacity: usize) type {
    return struct {
        buf: [capacity]T = undefined,
        len: usize = 0,

        const Self = @This();

        pub fn slice(l: *Self) []T {
            return l.buf[0..l.len];
        }

        pub fn add(l: *Self, v: T) void {
            if (l.len == capacity) return;
            l.buf[l.len] = v;
            l.len += 1;
        }

        pub fn removeAt(l: *Self, i: usize) void {
            std.mem.copyForwards(T, l.buf[i .. l.len - 1], l.buf[i + 1 .. l.len]);
            l.len -= 1;
        }
    };
}

field: Field,
cells: CellSim = .{},
gates: []body.Gate,
ring: u32,
hungry: bool,
living: bool,
rng: Rng,
spray_seed: u32,
/// Number of the last update that players were sent.
volley: u32 = 0,
tick_count: u32 = 0,
/// When its last player left, by the clock of whoever runs it.
empty_since: u64 = 0,

/// Live entities, then those added since the last flush, then one spare to write to when full.
buf: []Ent,
len: usize = 0,
fresh: usize = 0,
next_uid: u32 = 1,
next_id: u16 = 1,

players: []Player,
seat_used: []bool,
/// The way to whichever player is being hunted, by gait.
trails: [Trail.gaits]Trail = @splat(.{}),

fx: List(entity.Fx, max_fx) = .{},
fired: List(entity.Fired, max_fx) = .{},
notices: List(entity.Notice, max_notices) = .{},
events: List(entity.Event, max_events) = .{},
/// Beam heat by tile, or by shot when negative, forgotten twice a second.
heat: List(Heat, 512) = .{},
wounds: List(Wound, max_wounds) = .{},
walls: List(Wall, 256) = .{},
charge: CellSim.Charge = .{},
lockdown: Lockdown = .none,
locks: List(Vec2, max_locks) = .{},

pub fn init(gpa: std.mem.Allocator, o: Options) !Room {
    var field: Field = try .init(gpa, o.w, o.h, o.cells);
    errdefer field.deinit(gpa);
    const gates = try gpa.dupe(body.Gate, o.gates);
    errdefer gpa.free(gates);
    const buf = try gpa.alloc(Ent, @as(usize, o.max_ents) + 1);
    errdefer gpa.free(buf);
    const players = try gpa.alloc(Player, o.max_players);
    errdefer gpa.free(players);
    const seat_used = try gpa.alloc(bool, o.max_players);
    errdefer gpa.free(seat_used);
    @memset(seat_used, false);
    const trails = try newTrails(gpa, field.cells.len);
    var r: Room = .{ .trails = trails, .field = field, .gates = gates, .ring = o.ring, .hungry = o.hungry, .living = o.living, .rng = .init(o.seed), .spray_seed = o.spray_seed, .buf = buf, .players = players, .seat_used = seat_used };
    for (o.spawns) |s| r.spawn(s);
    for (o.locks) |at| r.locks.add(at);
    if (o.locks.len > 0) r.lockdown = .armed;
    r.flush();
    return r;
}

pub fn deinit(r: *Room, gpa: std.mem.Allocator) void {
    r.field.deinit(gpa);
    gpa.free(r.gates);
    gpa.free(r.buf);
    gpa.free(r.players);
    gpa.free(r.seat_used);
    for (r.trails) |t| gpa.free(t.dist);
}

fn newTrails(gpa: std.mem.Allocator, cells: usize) ![Trail.gaits]Trail {
    var trails: [Trail.gaits]Trail = @splat(.{});
    errdefer for (trails) |t| gpa.free(t.dist);
    for (&trails) |*t| t.dist = try gpa.alloc(u16, cells);
    return trails;
}

/// Gives back the memory that only a room with players in it needs. Nothing may happen in it until `wake`.
pub fn rest(r: *Room, gpa: std.mem.Allocator) void {
    std.debug.assert(r.fresh == 0);
    gpa.free(r.players);
    r.players = &.{};
    for (&r.trails) |*t| {
        gpa.free(t.dist);
        t.* = .{};
    }
    const kept = gpa.realloc(r.buf, r.len) catch return;
    r.buf = kept;
}

pub fn wake(r: *Room, gpa: std.mem.Allocator, max_ents: u16) !void {
    if (r.players.len > 0) return;
    if (r.buf.len <= max_ents) r.buf = try gpa.realloc(r.buf, @as(usize, max_ents) + 1);
    const players = try gpa.alloc(Player, r.seat_used.len);
    errdefer gpa.free(players);
    r.trails = try newTrails(gpa, r.field.cells.len);
    r.players = players;
}

/// Excludes whatever was added since the last flush.
pub fn ents(r: *Room) []Ent {
    return r.buf[0..r.len];
}

pub fn freshEnts(r: *Room) []Ent {
    return r.buf[r.len..][0..r.fresh];
}

pub fn width(r: *const Room) f32 {
    return math.float(r.field.w) * tile;
}

pub fn height(r: *const Room) f32 {
    return math.float(r.field.h) * tile;
}

pub fn playerOf(r: *Room, e: *const Ent) ?*Player {
    return if (e.data == .player) &r.players[e.data.player] else null;
}

pub fn resolve(r: *Room, ref: Ref) ?*Ent {
    if (ref.isNone()) return null;
    for (r.buf[0 .. r.len + r.fresh]) |*e| {
        if (e.uid == ref.uid) return e;
    }
    return null;
}

/// The player with this id, if they are in the room.
pub fn playerById(r: *Room, id: u32) ?*Ent {
    return r.resolve(.{ .uid = id | player_bit });
}

/// Where a body of this size fits just inside a doorway that opens at a point.
pub fn threshold(r: *const Room, at: Vec2, half: Vec2) ?Vec2 {
    const p: Vec2 = .init(std.math.clamp(at.x, 8 + half.x, r.width() - 8 - half.x), std.math.clamp(at.y, 8 + half.y, r.height() - 8 - half.y));
    for (0..4) |k| {
        const up = p.sub(.init(0, math.float(k) * tile * 0.5));
        if (!body.overlaps(r.field.view(), up, half)) return up;
    }
    return null;
}

/// How far from the door a creature from another room settles down.
const welcome = [_]f32{ 140, 100, 60, 0 };

/// Takes in a creature from another room, to stay around there or, with `home`, for good.
pub fn receive(r: *Room, creature: Ent, at: Vec2, home: ?Vec2) void {
    var e = creature;
    e.uid = 0;
    e.pos = at;
    const c = &e.data.creature;
    if (home) |h| {
        c.home = h;
        c.origin = null;
    } else {
        const inward: f32 = if (at.x < r.width() / 2) 1 else -1;
        c.home = for (welcome) |far| {
            const p = at.add(.init(inward * far, 0));
            if (!body.overlaps(r.field.view(), p, e.half)) break p;
        } else at;
    }
    c.bait = .none;
    c.state = .chase;
    c.t = 0.5;
    _ = r.add(e);
    r.emit(.dust, at.add(.init(0, e.half.y)), .zero, 0);
    r.flush();
}

/// Sends everyone back to where they live, after nobody has been here for a while.
pub fn regather(r: *Room) void {
    for (r.ents()) |*e| {
        if (e.kind != .creature or e.is(.unoxcyte) or e.dead) continue;
        const c = &e.data.creature;
        c.target = .none;
        c.trailing = false;
        c.bait = .none;
        c.state = .idle;
        if (body.overlaps(r.field.view(), c.home, e.half)) continue;
        e.pos = c.home;
        e.vel = .zero;
    }
}

/// Joins the room at the next flush. The pointer stays valid until then.
pub fn add(r: *Room, e: Ent) *Ent {
    const i = r.len + r.fresh;
    r.buf[i] = e;
    const at = &r.buf[i];
    for (0..std.math.maxInt(u16)) |_| {
        at.id = r.next_id;
        r.next_id +%= 1;
        if (at.id != 0 and !r.idTaken(at.id)) break;
    }
    if (at.uid == 0) {
        at.uid = r.next_uid;
        r.next_uid += 1;
    }
    if (i + 1 < r.buf.len) r.fresh += 1;
    return at;
}

fn idTaken(r: *Room, id: u16) bool {
    for (r.ents()) |*e| {
        if (e.id == id) return true;
    }
    return false;
}

/// Lets added entities in and dead ones go.
pub fn flush(r: *Room) void {
    r.len += r.fresh;
    r.fresh = 0;
    for (r.ents()) |*gone| {
        if (!gone.dead) continue;
        if (gone.data == .player) {
            r.seat_used[gone.data.player] = false;
            r.forget(gone.ref());
            continue;
        }
        const sight: entity.Sight = .{ .pos = gone.pos, .left = gone.left, .wet = gone.wet > 0 };
        for (r.ents()) |*e| {
            if (e.data == .creature and e.data.creature.target.eql(gone.ref())) e.data.creature.corpse = sight;
        }
    }
    var n: usize = 0;
    for (r.ents()) |*e| {
        if (e.dead) continue;
        if (&r.buf[n] != e) r.buf[n] = e.*;
        n += 1;
    }
    r.len = n;
}

fn shutIn(e: *Ent, p: *Player, on: bool) void {
    p.locked_in = on;
    changed(e, p);
}

/// Bars the doors once someone is well inside, until every security terminal is gone.
fn tickLockdown(r: *Room) void {
    const begin = switch (r.lockdown) {
        .none, .over => return,
        .armed => for (r.ents()) |*e| {
            if (e.kind == .player and !e.dead and e.age > 1 and r.isDeep(e.pos)) break true;
        } else return,
        .active => for (r.ents()) |*e| {
            if (e.kind == .lock and !e.dead) return;
        } else false,
    };
    r.lockdown = if (begin) .active else .over;
    if (begin) for (r.locks.slice()) |feet| {
        r.stand(.lock, 0, .init(6, 10), feet, 80 * (1 + 0.3 * math.float(@min(r.ring, 3))));
        r.emit(.dust, feet, .zero, 0);
    };
    for (r.ents()) |*e| {
        const p = r.playerOf(e) orelse continue;
        shutIn(e, p, begin);
        r.notify(e, if (begin) .locked_in else .unlocked, .weapon, 0, @intCast(r.locks.len));
    }
}

fn isDeep(r: *const Room, at: Vec2) bool {
    for (r.gates) |g| {
        const door: Vec2 = .init((g.x0 + g.x1) / 2, (g.y0 + g.y1) / 2);
        if (g.ability == .clearance and door.dist(at) < lock_depth) return false;
    }
    return true;
}

fn forget(r: *Room, who: Ref) void {
    for (r.ents()) |*e| switch (e.data) {
        .creature => |*c| if (c.target.eql(who)) {
            c.target = .none;
        },
        .shot => |*s| if (s.target.eql(who)) {
            s.target = .none;
        },
        else => {},
    };
}

pub fn hasSpace(r: *const Room) bool {
    return std.mem.findScalar(bool, r.seat_used, false) != null and r.len + r.fresh + 1 < r.buf.len;
}

/// Returns null if there is no space.
pub fn enter(r: *Room, t: Traveler, at: Vec2) ?*Ent {
    if (!r.hasSpace()) return null;
    const seat = std.mem.findScalar(bool, r.seat_used, false).?;
    r.seat_used[seat] = true;
    r.players[seat] = t.player;
    r.players[seat].move.pos = at;
    var e = t.ent;
    e.dead = false;
    e.age = 0;
    e.pos = at;
    e.data = .{ .player = @intCast(seat) };
    const uid = r.add(e).uid;
    r.flush();
    const in = r.resolve(.{ .uid = uid }).?;
    if (r.lockdown == .active) shutIn(in, r.playerOf(in).?, true);
    return in;
}

pub fn leave(r: *Room, e: *const Ent) Traveler {
    const seat = e.data.player;
    var t: Traveler = .{ .ent = e.*, .player = r.players[seat] };
    // Numbers from this room mean nothing in the next, but what kind of thing it was still does.
    const hit = &t.player.last_hit_by;
    if (!hit.isNone() and hit.uid & player_bit == 0) hit.uid = Ref.elsewhere;
    t.player.move.held = false;
    if (t.player.locked_in) shutIn(&t.ent, &t.player, false);
    r.seat_used[seat] = false;
    const i = for (r.ents(), 0..) |*o, i| {
        if (o.uid == t.ent.uid) break i;
    } else unreachable;
    std.mem.copyForwards(Ent, r.buf[i .. r.len + r.fresh - 1], r.buf[i + 1 .. r.len + r.fresh]);
    r.len -= 1;
    r.forget(t.ent.ref());
    return t;
}

pub fn spawn(r: *Room, s: Spawn) void {
    switch (s.kind) {
        .creature => _ = r.spawnCreature(@fromBackingInt(@intCast(s.sub)), s.pos, s.elite),
        .flora => r.stand(.flora, s.sub, .init(5, 6), s.pos, 12),
        .crate => r.stand(.crate, 0, .init(6, 6), s.pos, 18),
        .lamp => _ = r.add(.{ .kind = .lamp, .pos = s.pos.sub(.init(0, 4)) }),
        .terminal => r.stand(.terminal, 0, .init(6, 9), s.pos, 1),
        .portal => r.stand(.portal, 0, portal_half, s.pos, 1),
        .generator => r.stand(.generator, 0, .init(18, 17), s.pos, 1),
        .weapon => _ = r.drop(.weapon, s.sub, s.pos.sub(.init(0, 7)), .{ .floating = true }),
        .ability => _ = r.drop(.ability, s.sub, s.pos.sub(.init(0, 12)), .{ .floating = true }),
        .part => _ = r.drop(.part, s.sub, s.pos.sub(.init(0, 12)), .{ .floating = true }),
        .module => _ = r.drop(.module, s.sub, s.pos.sub(.init(0, 7)), .{ .floating = true }),
        .medkit => _ = r.drop(.medkit, 0, s.pos.sub(.init(0, 7)), .{ .floating = true }),
        .boss => boss.spawn(r, s.pos),
    }
}

fn stand(r: *Room, kind: entity.Kind, sub: u8, half: Vec2, feet: Vec2, hp: f32) void {
    _ = r.add(.{
        .kind = kind,
        .sub = sub,
        .half = half,
        .pos = feet.sub(.init(0, half.y)),
        .hp = hp,
        .max_hp = hp,
        .data = if (kind == .portal or kind == .generator) .{ .tally = 0 } else .none,
    });
}

pub fn spawnCreature(r: *Room, s: defs.Species, feet: Vec2, elite: bool) *Ent {
    const i = s.info();
    const hp = i.hp * (1 + 0.3 * math.float(@min(r.ring, 3))) * @as(f32, if (elite) 2.6 else 1);
    const half: Vec2 = .init(i.half_w, i.half_h);
    const left = r.rng.chance(0.5);
    const t = r.rng.range(0, 2);
    var pos = feet.sub(.init(r.rng.range(-6, 6), i.half_h));
    if (body.overlaps(r.field.view(), pos, half)) pos = r.freeNear(.init(feet.x, feet.y - i.half_h), half);
    return r.add(.{
        .kind = .creature,
        .sub = @backingInt(s),
        .half = half,
        .pos = pos,
        .hp = hp,
        .max_hp = hp,
        .elite = elite,
        .left = left,
        .data = .{ .creature = .{ .t = t, .home = pos, .hidden = s == .burrower or s == .stalker, .appetite = r.appetite(5, 40) } },
    });
}

/// The nearest place a body fits, no more than a few tiles off, or else where it was.
fn freeNear(r: *const Room, at: Vec2, half: Vec2) Vec2 {
    const most = 5;
    var best = at;
    var least = std.math.inf(f32);
    var y: i32 = -most;
    while (y <= 1) : (y += 1) {
        var x: i32 = -2 * most;
        while (x <= 2 * most) : (x += 1) {
            const off: Vec2 = .init(math.float(x) * grid.tile / 2, math.float(y) * grid.tile);
            // Rather to the side than up in the air.
            const cost = @abs(off.x) + 2 * @abs(off.y);
            if (cost >= least or body.overlaps(r.field.view(), at.add(off), half)) continue;
            least = cost;
            best = at.add(off);
        }
    }
    return best;
}

/// Seconds until a creature here is hungry, which may be never.
pub fn appetite(r: *Room, least: f32, most: f32) f32 {
    return if (r.hungry) r.rng.range(least, most) else std.math.inf(f32);
}

const DropOptions = struct { count: i32 = 1, level: i32 = 1, condition: f32 = 1, floating: bool = false };

pub fn drop(r: *Room, kind: Bag.PickupKind, sub: u8, at: Vec2, o: DropOptions) *Ent {
    var vel: Vec2 = .zero;
    if (!o.floating) {
        vel.x = r.rng.range(-70, 70);
        vel.y = r.rng.range(-170, -80);
    }
    return r.add(.{
        .kind = .pickup,
        .sub = @backingInt(kind),
        .pos = at,
        .vel = vel,
        .half = .init(5, 5),
        .data = .{ .pickup = .{ .item = sub, .count = o.count, .level = o.level, .condition = o.condition, .floating = o.floating } },
    });
}

pub fn emit(r: *Room, kind: entity.FxKind, a: Vec2, b: Vec2, p: i32) void {
    const fx: entity.Fx = .{ .kind = kind, .p = @intCast(std.math.clamp(p, 0, 255)), .a = a, .b = b };
    if (r.fx.len < max_fx or !kind.matters()) return r.fx.add(fx);
    for (r.fx.slice()) |*old| {
        if (old.kind.matters()) continue;
        old.* = fx;
        return;
    }
}

pub fn notify(r: *Room, e: *const Ent, n: entity.Notice.Kind_, kind: Bag.PickupKind, sub: u8, level: i32) void {
    r.notices.add(.{ .player = e.uid & ~@as(u32, player_bit), .kind = n, .item_kind = @backingInt(kind), .item = sub, .level = @intCast(std.math.clamp(level, 0, 255)) });
}

/// Runs everything but the players, who move when their input arrives.
pub fn tick(r: *Room) void {
    r.tick_count += 1;
    if (r.tick_count % 3 == 0) {
        _ = r.cells.step(&r.field, &r.rng);
        for (r.cells.steam[0..r.cells.steam_len]) |c| r.emit(.steam, grid.center(c[0], c[1]), .zero, 0);
        r.cells.steam_len = 0;
    }
    r.tickTissue();
    gadgets.tickWalls(r);
    r.tickLockdown();
    for (r.players, r.seat_used) |*p, used| {
        if (used) p.move.held = false;
    }
    for (r.ents()) |*e| {
        if (e.dead) continue;
        e.age += dt;
        r.environment(e);
        if (e.dead) continue;
        switch (e.data) {
            .creature => creatures.think(r, e),
            .shot => combat.fly(r, e),
            .pickup => r.tickPickup(e),
            .boss => boss.tick(r, e),
            else => {},
        }
    }
    if (r.tick_count % 30 == 0) r.heat.len = 0;
    r.flush();
}

/// Moves a player by one input and does whatever they pressed. Returns the fixture they used, if any, which is for the
/// owner of the room to act on.
pub fn stepPlayer(r: *Room, e: *Ent, input: player.Input) ?entity.Kind {
    if (e.dead) return null;
    const p = r.playerOf(e).?;
    var in = input;
    const prev = p.move.prev;
    if (e.stun > 0) in.buttons = .{};
    const air_jumps = p.move.air_jumps;
    player.step(&p.move, in, r.field.view(), r.gates, p.abilities);
    const angle = combat.roundTurn(math.float(in.aim) * (std.math.tau / 65536.0));
    const aim: Vec2 = .polar(angle);
    e.pos = p.move.pos;
    e.vel = p.move.vel;
    e.ground = p.move.ground;
    e.angle = angle;
    e.left = aim.x < 0;
    p.slam_cool = @max(0, p.slam_cool - dt);
    if (p.move.jumped) {
        if (p.move.air_jumps < air_jumps) r.emit(.thrust, e.pos.add(.init(0, e.half.y)), .zero, 0);
        gadgets.slam(r, e);
    }

    const pressed = in.buttons.since(prev);
    if (p.move.held and (pressed.fire_l or pressed.fire_r)) unoxcyte.attacked(r, e);
    combat.usePlayer(r, e, in.buttons, prev, aim);
    r.autoPickup(e);
    if (p.move.held) return null;
    return if (in.buttons.since(prev).interact) r.interact(e) else null;
}

/// Living walls close their wounds, and phages converge on whoever is nearest to a fresh one.
fn tickTissue(r: *Room) void {
    for (r.field.cut[0..r.field.cut_len]) |i| {
        r.wounds.add(.{ .cell = i, .due = r.tick_count + heal_min + r.rng.below(heal_max - heal_min) });
        const at = r.cellCenter(i);
        r.emit(.blood, at, .init(0, -1), 0);
        var culprit: ?*Ent = null;
        var best: f32 = 0;
        for (r.ents()) |*e| {
            if (e.kind != .player or e.dead) continue;
            const d = e.pos.sub(at);
            if (culprit != null and d.dot(d) >= best) continue;
            culprit = e;
            best = d.dot(d);
        }
        const who = culprit orelse continue;
        for (r.ents()) |*e| {
            if (e.is(.phage) and e.pos.dist(at) < 260) r.provoke(e, who.ref());
        }
    }
    r.field.cut_len = 0;
    var k = r.wounds.len;
    while (k > 0) {
        k -= 1;
        const w = &r.wounds.buf[k];
        if (r.tick_count < w.due) continue;
        const at = r.cellCenter(w.cell);
        const blocked = for (r.ents()) |*e| {
            if (e.overlaps(at, .splat(12))) break true;
        } else false;
        if (blocked) {
            w.due = r.tick_count + 60;
            continue;
        }
        const x = @mod(@as(i32, w.cell), r.field.w);
        const y = @divTrunc(@as(i32, w.cell), r.field.w);
        r.wounds.removeAt(k);
        if (r.field.at(x, y).mat == .empty) r.field.setMat(x, y, .flesh);
    }
}

pub fn cellCenter(r: *const Room, i: u16) Vec2 {
    return grid.center(@mod(@as(i32, i), r.field.w), @divTrunc(@as(i32, i), r.field.w));
}

fn tickPickup(r: *Room, e: *Ent) void {
    const p = &e.data.pickup;
    if (p.floating) return;
    e.vel.y = @min(260, e.vel.y + 700 * dt);
    if (r.field.view().atPos(e.pos).fluid != .none) e.vel.y = @min(e.vel.y, 30);
    const hit = body.move(r.field.view(), &e.pos, &e.vel, e.half, .{ .dt = dt });
    if (hit.floor) e.vel.x *= 0.8;
    r.contain(e);
    if (!p.dropped_by.isNone()) {
        const who = r.resolve(p.dropped_by);
        if (who == null or who.?.pos.dist(e.pos) > 48) p.dropped_by = .none;
    }
    const kind = e.pickupKind().?;
    if (e.age < 0.5 or isUsable(e.kind, e.sub)) return;
    for (r.ents()) |*o| {
        const pl = r.playerOf(o) orelse continue;
        const d = o.pos.sub(e.pos);
        if (o.uid == p.dropped_by.uid or !(d.dot(d) < 44 * 44) or d.dot(d) == 0 or !pl.bag.hasRoom(kind, p.item)) continue;
        e.vel = e.vel.add(d.normalized().scale(40));
    }
}

pub fn contain(r: *const Room, e: *Ent) void {
    const x = std.math.clamp(e.pos.x, 8 + e.half.x, r.width() - 8 - e.half.x);
    const y = std.math.clamp(e.pos.y, 8, r.height() - 8 - e.half.y);
    if (x != e.pos.x) {
        e.pos.x = x;
        e.vel.x = -e.vel.x * 0.5;
    }
    if (y != e.pos.y) {
        e.pos.y = y;
        e.vel.y = 0;
    }
}

fn environment(r: *Room, e: *Ent) void {
    e.invuln = @max(0, e.invuln - dt);
    e.stun = @max(0, e.stun - dt);
    gadgets.tickCold(e);
    if (e.kind == .player) gadgets.tickBreath(r, e);
    if (e.dead) return;
    switch (e.kind) {
        .player, .creature, .flora, .bank, .boss => {},
        else => return,
    }

    var lava = false;
    var fire = false;
    var water = false;
    const x1 = grid.truncTile(e.pos.x + e.half.x);
    const y1 = grid.truncTile(e.pos.y + e.half.y + 1);
    var y = grid.truncTile(e.pos.y - e.half.y);
    while (y <= y1) : (y += 1) {
        var x = grid.truncTile(e.pos.x - e.half.x);
        while (x <= x1) : (x += 1) {
            const c = r.field.at(x, y);
            if (c.fluid == .lava and c.level > 1) lava = true;
            if (c.fluid == .water and c.level > 2) water = true;
            if (c.fire > 0) fire = true;
        }
    }
    if (water) {
        if (e.wet <= 0 and e.vel.y > 80) r.emit(.splash, e.pos.add(.init(0, e.half.y)), .zero, 0);
        e.wet = 3;
        e.burn = 0;
    } else e.wet = @max(0, e.wet - dt);

    const heatproof = if (r.playerOf(e)) |p| p.has(.thermal_shell) else e.is(.emberback) or e.is(.burrower);
    const vulnerable = !heatproof and e.kind != .boss;
    if (e.is(.unoxcyte)) lava = false;
    if (lava and vulnerable) _ = r.hurt(e, 45 * dt, .fire, .none, .zero);
    if ((fire or lava) and !water and vulnerable) e.burn = @max(e.burn, 2);
    if (e.burn > 0) {
        e.burn -= dt;
        if (!heatproof) _ = r.hurt(e, burn_damage * dt, .fire, .none, .zero);
    }
    if (e.is(.emberback) and water) _ = r.hurt(e, 10 * dt, .cold, .none, .zero);
    if (r.playerOf(e)) |p| {
        p.unhurt += dt;
        if (!e.dead and p.unhurt > regen_delay) e.hp = @min(e.max_hp, e.hp + regen * dt);
    }
}

/// What a data bank takes from each kind of damage.
fn bankWeakness(bank: u8, t: defs.DamageType) f32 {
    const weak = switch (bank) {
        0 => t == .kinetic or t == .blast,
        1 => t == .energy or t == .fire,
        else => t == .shock or t == .blade,
    };
    return if (weak) 2 else 0.7;
}

fn findBoss(r: *Room) ?*Ent {
    for (r.ents()) |*e| {
        if (e.kind == .boss) return e;
    }
    return null;
}

/// Returns the damage dealt.
pub fn hurt(r: *Room, e: *Ent, amount: f32, t: defs.DamageType, source: Ref, knock: Vec2) f32 {
    if (e.dead or e.invuln > 0 or !(amount > 0)) return 0;
    var mul: f32 = 1;
    switch (e.data) {
        .player => {
            const p = r.playerOf(e).?;
            if (p.move.dash_time > 0) return 0;
            mul = math.powi(0.92, p.module(.plating));
            if (t == .fire and p.has(.thermal_shell)) return 0;
            if (!source.isNone()) p.last_hit_by = source;
        },
        .creature => |*c| {
            const s = e.species().?;
            mul = s.info().resist[@backingInt(t)];
            const armored = t != .blast and t != .shock and t != .fire;
            if (s == .bulwark and e.stun <= 0 and knock.x != 0 and armored and e.left == (knock.x > 0)) {
                mul *= 0.15;
                r.emit(.deflect, e.pos.add(.init(if (e.left) -10 else 10, 0)), .zero, 0);
            }
            if (s == .burrower and c.hidden) {
                if (t != .blast) return 0;
                c.hidden = false;
                e.stun = 2;
            }
            if (s == .shardback and c.state == .recover) mul *= 1.6;
            if (s == .stalker and t == .shock) c.reveal = 5;
            if (s == .volt_jelly and t == .shock) {
                e.hp = @min(e.max_hp, e.hp + amount);
                c.state = .windup;
                c.t = 0.2;
                return 0;
            }
            if (!source.isNone() and !source.eql(e.ref())) r.provoke(e, source);
        },
        .boss => |b| if (!b.open or b.move == .dormant) {
            r.emit(.deflect, e.pos, .zero, 0);
            return 0;
        },
        else => switch (e.kind) {
            .bank => {
                const b = r.findBoss() orelse return 0;
                if (b.data.boss.move == .dormant) return 0;
                mul = bankWeakness(e.sub, t);
            },
            .flora, .crate, .lock => {},
            else => return 0,
        },
    }
    mul *= gadgets.breakIce(r, e, amount, t);
    if (t == .cold and !source.isNone()) gadgets.chill(r, e, amount * 0.04);
    if (t == .shock and e.wet > 0) mul *= 1.6;
    if (t == .fire and e.wet > 0) mul *= 0.3;
    const dealt = amount * mul;
    e.hp -= dealt;
    if (dealt >= 1) {
        const tone: f32 = if (mul > 1.3) 1 else if (mul < 0.75) 2 else 0;
        r.emit(.number, e.pos.sub(.init(0, e.half.y)), .init(tone, 0), math.int(@ceil(dealt)));
    }
    if (r.playerOf(e)) |p| {
        if (dealt > 0) p.unhurt = 0;
        p.move.vel = p.move.vel.add(knock);
    } else if (e.kind == .creature and !e.is(.bulwark)) {
        e.vel = e.vel.add(knock.scale(if (e.elite) 0.4 else 1));
    }
    if (e.is(.unoxcyte)) unoxcyte.wounded(r, e, source, dealt);
    if (e.hp <= 0) r.kill(e, source);
    return dealt;
}

pub fn provoke(r: *Room, e: *Ent, source: Ref) void {
    if (e.is(.unoxcyte)) return;
    var who = r.resolve(source) orelse return;
    if (who.data == .shot) who = r.resolve(who.data.shot.owner) orelse return;
    if (who.dead) return;
    e.data.creature.provoked = 14;
    e.data.creature.target = who.ref();
    e.data.creature.trailing = false;
    e.data.creature.fed = 0;
    if (!e.is(.mosshorn)) return;
    for (r.ents()) |*o| {
        if (!o.is(.mosshorn) or o.uid == e.uid or o.pos.dist(e.pos) >= 220) continue;
        o.data.creature.provoked = 14;
        o.data.creature.target = who.ref();
        o.data.creature.fed = 0;
    }
}

pub fn kill(r: *Room, e: *Ent, source: Ref) void {
    e.dead = true;
    r.emit(.death, e.pos, e.half, @as(i32, @backingInt(e.kind)) * 16 + e.sub);
    switch (e.kind) {
        .player => {
            var killer = source.orElse(r.playerOf(e).?.last_hit_by);
            if (killer.kind == .shot) killer = if (r.resolve(killer)) |s| s.data.shot.owner else .none;
            r.scatterLoot(e, killer);
            r.events.add(.{ .kind = .player_died, .who = e.ref(), .killer = killer });
        },
        .creature => {
            const s = e.species().?;
            if (s == .unoxcyte) {
                unoxcyte.spill(r, e);
                r.events.add(.{ .kind = .unoxcyte_died, .who = e.ref(), .killer = source });
                return;
            }
            const n = 1 + r.rng.below(s.info().drop_max) + @as(u32, if (e.elite) 3 else 0);
            for (0..n) |_| _ = r.drop(.ingredient, @backingInt(s.info().drop), e.pos, .{});
            if (r.rng.chance(if (e.elite) 1 else 0.1)) _ = r.drop(.medkit, 0, e.pos, .{});
            if (e.elite) _ = r.drop(.module, @intCast(r.rng.below(defs.count(defs.Module))), e.pos, .{});
            creatures.ateKill(r, source);
            if (s == .emberback) combat.explode(r, e.pos, 34, 26, e.ref(), e.wet <= 0);
        },
        .boss => r.events.add(.{ .kind = .boss_died, .who = e.ref(), .killer = source }),
        .flora => r.burstFlora(e, source.orElse(e.ref())),
        .crate => {
            const item = if (r.rng.chance(0.6)) @backingInt(defs.Ingredient.circuit) else r.rng.below(defs.count(defs.Ingredient));
            _ = r.drop(.ingredient, @intCast(item), e.pos, .{});
            if (r.rng.chance(0.35)) _ = r.drop(.medkit, 0, e.pos, .{});
        },
        .lock => {
            combat.explode(r, e.pos, 22, 0, e.ref(), false);
            _ = r.drop(.ingredient, @backingInt(defs.Ingredient.circuit), e.pos, .{});
        },
        .bank => combat.explode(r, e.pos, 26, 0, e.ref(), false),
        else => {},
    }
}

fn burstFlora(r: *Room, e: *Ent, source: Ref) void {
    const dropped: defs.Ingredient = switch (@as(defs.Flora, @fromBackingInt(@intCast(e.sub)))) {
        .glow_cap, .bladder => .biomass,
        .fire_bulb => .volatiles,
        .frost_lily, .shard_bloom => .crystal,
    };
    _ = r.drop(.ingredient, @backingInt(dropped), e.pos, .{});
    switch (@as(defs.Flora, @fromBackingInt(@intCast(e.sub)))) {
        .glow_cap => for (r.ents()) |*p| {
            if (p.kind != .player or p.pos.dist(e.pos) >= 34 or p.hp >= p.max_hp) continue;
            p.hp = @min(p.max_hp, p.hp + 6);
            r.emit(.heal, p.pos, .zero, 0);
        },
        .fire_bulb => combat.explode(r, e.pos, 26, 18, source, true),
        .frost_lily => r.freeze(e.pos, 30, 14, source),
        .bladder => {
            r.emit(.pulse, e.pos, .init(46, 0), 3);
            for (r.ents()) |*o| {
                const d = o.pos.sub(e.pos).sub(.init(0, 8));
                if (o.dead or d.len() > 46) continue;
                const push = d.add(.init(0.01, 0)).normalized().scale(330);
                switch (o.data) {
                    .player => r.playerOf(o).?.move.vel = push,
                    .creature => o.vel = push,
                    .shot => |s| if (!s.stuck) {
                        o.vel = push;
                    },
                    else => {},
                }
            }
        },
        .shard_bloom => for (0..6) |i| {
            const dir: Vec2 = .polar(math.float(i) * 0.6 + 3.3);
            _ = combat.shoot(r, source, .ice_shard, e.pos, dir.scale(200), 8, .kinetic, .{ .life = 0.6 });
        },
    }
}

fn freeze(r: *Room, at: Vec2, radius: f32, damage: f32, source: Ref) void {
    r.emit(.pulse, at, .init(radius, 0), 1);
    var disc = r.tilesWithin(at, radius);
    while (disc.next()) |t| {
        const c = r.field.at(t.x, t.y);
        r.field.setFire(t.x, t.y, 0);
        if (c.fluid == .water and c.level > 4) {
            r.field.setMat(t.x, t.y, .ice);
        } else if (c.fluid == .lava) r.field.setMat(t.x, t.y, .obsidian);
    }
    for (r.ents()) |*e| {
        if (e.uid != source.uid and e.isBody() and e.pos.dist(at) < radius + e.half.x) _ = r.hurt(e, damage, .cold, source, .zero);
    }
}

/// Tiles of the room whose centres lie within a circle, row by row.
pub const Disc = struct {
    w: i32,
    h: i32,
    at: Vec2,
    radius: f32,
    x0: i32,
    x1: i32,
    y1: i32,
    x: i32,
    y: i32,

    pub fn next(d: *Disc) ?struct { x: i32, y: i32 } {
        while (d.y <= d.y1) {
            const x = d.x;
            const y = d.y;
            d.x += 1;
            if (d.x > d.x1) {
                d.x = d.x0;
                d.y += 1;
            }
            if (x >= 0 and y >= 0 and x < d.w and y < d.h and grid.center(x, y).dist(d.at) <= d.radius) return .{ .x = x, .y = y };
        }
        return null;
    }
};

pub fn tilesWithin(r: *const Room, at: Vec2, radius: f32) Disc {
    const n = grid.truncTile(radius) + 1;
    const cx = grid.truncTile(at.x);
    const cy = grid.truncTile(at.y);
    return .{ .w = r.field.w, .h = r.field.h, .at = at, .radius = radius, .x0 = cx - n, .x1 = cx + n, .y1 = cy + n, .x = cx - n, .y = cy - n };
}

/// Everything but the sidearm and abilities falls out. A player's kill also pays out the victim's bounty.
fn scatterLoot(r: *Room, e: *Ent, killer: Ref) void {
    const p = r.playerOf(e).?;
    for (p.bag.view()) |*i| {
        if (!Bag.isBound(i.kind, i.sub)) _ = r.drop(i.kind, i.sub, e.pos, .{ .count = i.count, .level = i.level(), .condition = i.condition() });
    }
    if (!killer.isNone() and killer.kind == .player and !killer.eql(e.ref())) {
        for (0..3 + p.bounty()) |_| _ = r.drop(.ingredient, @intCast(r.rng.below(defs.count(defs.Ingredient))), e.pos, .{ .count = 2 });
        _ = r.drop(.module, @intCast(r.rng.below(defs.count(defs.Module))), e.pos, .{});
        _ = r.drop(.weapon, @backingInt(defs.loot.roll(&r.rng, 2)), e.pos, .{});
        for (0..2) |_| _ = r.drop(.medkit, 0, e.pos, .{});
        if (r.resolve(killer)) |k| r.playerOf(k).?.kills += 1;
    }
    var n: usize = 0;
    for (p.bag.items()) |i| {
        if (!Bag.isBound(i.kind, i.sub)) continue;
        p.bag.buf[n] = i;
        n += 1;
    }
    p.bag.len = n;
    refresh(e, p);
}

/// Recomputes what a player's bag gives them.
pub fn refresh(e: *Ent, p: *Player) void {
    p.abilities = 0;
    if (p.core_power) p.abilities |= 1 << @backingInt(body.Ability.core_power);
    if (!p.locked_in) p.abilities |= 1 << @backingInt(body.Ability.clearance);
    for (p.bag.view()) |*i| {
        if (i.kind != .ability) continue;
        if (Bag.isKey(i.kind, i.sub)) {
            p.abilities |= @as(u32, 1) << @intCast(i.sub);
        } else if (i.place.zone == .body) p.abilities |= body.worn(@fromBackingInt(@intCast(i.sub)), @intCast(i.count));
    }
    for (&p.modules, 0..) |*m, i| m.* = p.bag.worn(.module, @intCast(i));
    e.max_hp = 100 + 20 * math.float(p.module(.vital));
    e.hp = @min(e.hp, e.max_hp);
}

const GiveOptions = struct { count: i32 = 1, level: i32 = 1, condition: f32 = 1 };

/// Returns how many did not fit. The last piece of a keycard turns all of them into the card.
pub fn give(e: *Ent, p: *Player, kind: Bag.PickupKind, sub: u8, o: GiveOptions) i32 {
    const left = p.bag.add(kind, sub, o.count, o.level, o.condition);
    if (kind == .part) assemble(&p.bag, sub);
    refresh(e, p);
    p.bag_changed = true;
    return left;
}

fn assemble(bag: *Bag, part: u8) void {
    const first = part / Bag.parts_per_key * Bag.parts_per_key;
    for (0..Bag.parts_per_key) |i| {
        if (!bag.carries(.part, first + @as(u8, @intCast(i)))) return;
    }
    for (0..Bag.parts_per_key) |i| _ = bag.spend(.part, first + @as(u8, @intCast(i)), 1);
    _ = bag.add(.ability, Bag.keyOfPart(part), 1, 1, 1);
}

/// How far something is from a player who wants to use it, or null if it is out of reach or of no use.
pub fn useDistance(kind: entity.Kind, sub: u8, pos: Vec2, at: Vec2) ?f32 {
    if (!isUsable(kind, sub)) return null;
    const d = at.sub(pos);
    const dist = switch (kind) {
        .portal => 20 + Vec2.init(@max(@abs(d.x) - portal_half.x, 0), @max(@abs(d.y) - portal_half.y, 0)).len(),
        .generator => @max(0, pos.dist(at) - 14),
        else => pos.dist(at),
    };
    return if (dist < use_reach) dist else null;
}

fn isUsable(kind: entity.Kind, sub: u8) bool {
    return switch (kind) {
        .portal, .terminal, .generator => true,
        .pickup => switch (std.enums.fromInt(Bag.PickupKind, sub) orelse return false) {
            .weapon, .ability, .part => true,
            else => false,
        },
        else => false,
    };
}

fn interact(r: *Room, e: *Ent) ?entity.Kind {
    const p = r.playerOf(e).?;
    var best: ?*Ent = null;
    var reach = use_reach;
    for (r.ents()) |*o| {
        if (o.dead) continue;
        if (o.pickupKind()) |kind| if (!p.bag.wants(kind, o.data.pickup.item)) continue;
        const d = useDistance(o.kind, o.sub, o.pos, e.pos) orelse continue;
        if (d >= reach) continue;
        best = o;
        reach = d;
    }
    const o = best orelse return null;
    if (o.kind != .pickup) return o.kind;
    r.take(e, o);
    return null;
}

/// Pieces of keycards on their pedestals stay there, so a visitor can never lock the owner out of progress.
fn take(r: *Room, e: *Ent, k: *Ent) void {
    const p = r.playerOf(e).?;
    const i = &k.data.pickup;
    const kind = k.pickupKind().?;
    const left = give(e, p, kind, i.item, .{ .count = i.count, .level = i.level, .condition = i.condition });
    if (left == i.count) {
        if (isUsable(k.kind, k.sub)) r.notify(e, .no_room, kind, i.item, i.level);
        return;
    }
    if (kind == .ability) {
        const idle = Bag.isGear(kind, i.item) and p.bag.worn(kind, i.item) == 0;
        r.notify(e, if (idle) .took_idle_gear else .took_ability, kind, i.item, p.bag.total(kind, i.item));
        r.emit(.pulse, k.pos, .init(60, 0), 2);
    } else if (kind == .part and !p.bag.carries(kind, i.item)) {
        r.notify(e, .took_ability, .ability, Bag.keyOfPart(i.item), 1);
        r.emit(.pulse, k.pos, .init(60, 0), 2);
    } else if (kind == .ingredient or kind == .medkit) {
        r.notify(e, .gained, kind, i.item, i.count - left);
    } else {
        const packed_away = kind == .weapon and p.bag.view()[p.bag.len - 1].place.zone == .pack;
        r.notify(e, if (packed_away) .took_to_pack else .took, kind, i.item, i.level);
    }
    const pedestal = kind == .part and i.floating;
    i.count = if (pedestal) 1 else left;
    k.dead = left == 0 and !pedestal;
}

fn autoPickup(r: *Room, e: *Ent) void {
    for (r.ents()) |*k| {
        if (k.dead or k.data != .pickup or isUsable(k.kind, k.sub) or !(k.age > 0.4)) continue;
        if (k.data.pickup.dropped_by.uid != e.uid and k.overlaps(e.pos, e.half)) r.take(e, k);
    }
}

fn changed(e: *Ent, p: *Player) void {
    refresh(e, p);
    p.bag_changed = true;
}

pub fn run(r: *Room, e: *Ent, c: Command) void {
    if (e.dead) return;
    const bag = &r.playerOf(e).?.bag;
    switch (c) {
        .move => |m| r.moveItem(e, m.item, m.to),
        .use => |id| if (bag.find(id)) |i| r.useItem(e, i.uid),
        .select_layout => |l| r.selectLayout(e, l),
        .scroll_layout => |forward| r.scrollLayout(e, forward),
        .craft => |recipe| _ = r.craft(e, recipe),
        .discard => |id| r.putDown(e, id),
    }
}

pub fn moveItem(r: *Room, e: *Ent, id: u8, to: Bag.Place) void {
    const p = r.playerOf(e).?;
    const i = p.bag.find(id) orelse return;
    _ = p.bag.move(i.uid, to);
    changed(e, p);
}

/// How many of a stack of ingredients are put down at once.
const handful = 5;

pub fn putDown(r: *Room, e: *Ent, id: u8) void {
    const p = r.playerOf(e).?;
    const i = p.bag.find(id) orelse return;
    if (Bag.isBound(i.kind, i.sub)) return;
    const n = if (i.kind == .ingredient) @min(i.count, handful) else i.count;
    const k = r.drop(i.kind, i.sub, e.pos, .{ .count = n, .level = i.level(), .condition = i.condition() });
    k.vel = .init(if (e.left) -90 else 90, -120);
    k.data.pickup.dropped_by = e.ref();
    k.data.pickup.offered = true;
    i.count -= n;
    if (i.count == 0) p.bag.remove(i.uid);
    changed(e, p);
}

/// Debug only: hands over a full stack of anything, or one level of an ability, on the floor if it does not fit.
pub fn conjure(r: *Room, e: *Ent, kind: Bag.PickupKind, sub: u8) void {
    const p = r.playerOf(e).?;
    if (!p.bag.wants(kind, sub)) return;
    const left = give(e, p, kind, sub, .{ .count = if (kind == .ability) 1 else Bag.stack(kind, sub) });
    if (left > 0) _ = r.drop(kind, sub, e.pos, .{ .count = left });
}

/// Debug only: puts a creature a few steps ahead of a player, or as near as it fits.
pub fn hatch(r: *Room, e: *const Ent, s: defs.Species) void {
    const i = s.info();
    const ahead: f32 = if (e.left) -1 else 1;
    const feet = e.pos.add(.init(0, e.half.y));
    const at = for ([_]f32{ 80, 50, -80, -50, 25, -25 }) |x| {
        const spot = feet.add(.init(ahead * x, 0));
        if (!body.overlaps(r.field.view(), spot.sub(.init(0, i.half_h)), .init(i.half_w, i.half_h))) break spot;
    } else feet;
    _ = r.spawnCreature(s, at, false);
    r.flush();
}

pub fn selectLayout(r: *Room, e: *Ent, layout: u8) void {
    const p = r.playerOf(e).?;
    if (layout >= Bag.layouts) return;
    if (layout != p.bag.layout) for (p.bag.items()) |*i| {
        // Or a trigger still held here would count as let go on coming back.
        i.weapon.held = false;
        i.weapon.hold = 0;
    };
    p.bag.layout = layout;
    p.bag_changed = true;
}

pub fn scrollLayout(r: *Room, e: *Ent, forward: bool) void {
    const p = r.playerOf(e).?;
    const next = p.bag.nextLayout(forward);
    if (next == p.bag.layout) r.notify(e, .no_other_layout, .weapon, 0, 0) else r.selectLayout(e, next);
}

pub fn useItem(r: *Room, e: *Ent, uid: u32) void {
    const p = r.playerOf(e).?;
    const i = p.bag.byUid(uid) orelse return;
    if (i.kind == .medkit) {
        if (e.hp >= e.max_hp or !p.bag.spend(.medkit, i.sub, 1)) return;
        e.hp = @min(e.max_hp, e.hp + medkit_heal);
        r.emit(.heal, e.pos, .zero, 0);
    } else _ = p.bag.toggle(uid);
    changed(e, p);
}

pub fn craft(r: *Room, e: *Ent, recipe: u8) bool {
    if (recipe >= defs.recipes.len) return false;
    const p = r.playerOf(e).?;
    const c = defs.recipes[recipe];
    if (!p.bag.canCraft(c)) return false;
    // Found before paying and changed after, since paying can move items in memory.
    const target: ?*Bag.Item = switch (c.out) {
        .repair => p.bag.hand(0),
        .upgrade => |h| p.bag.hand(h),
        else => null,
    };
    const uid = if (target) |t| t.uid else 0;
    for (c.cost) |n| _ = p.bag.spend(.ingredient, @backingInt(n.item), n.count);
    switch (c.out) {
        .repair => {
            const w = &p.bag.byUid(uid).?.weapon;
            w.condition = @min(1, w.condition + 0.6);
        },
        .upgrade => p.bag.byUid(uid).?.weapon.level += 1,
        .heal => if (give(e, p, .medkit, 0, .{}) > 0) {
            _ = r.drop(.medkit, 0, e.pos, .{});
        },
        .module => |m| if (give(e, p, .module, @backingInt(m), .{}) > 0) {
            _ = r.drop(.module, @backingInt(m), e.pos, .{});
        },
    }
    changed(e, p);
    return true;
}

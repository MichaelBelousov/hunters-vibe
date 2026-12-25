//! Where a world's unoxcyte is and what it is up to. Rooms only run while someone is in them, so elsewhere it is kept here
//! and moves over the room graph as fast as it would have flowed. It lives in one patch of joined veins, comes for whoever
//! enters that, and follows them out by at most one door before it has to go back.
const std = @import("std");
const sim = @import("sim");
const Room = sim.Room;
const World = sim.World;
const RoomBuilder = sim.RoomBuilder;
const Trail = sim.Trail;
const Vec2 = sim.Vec2;
const Ent = sim.entity.Ent;
const Node = World.Node;
const Exit = World.Exit;

const Prowler = @This();

const rate = sim.player.ticks_per_second;
const cell_w: f32 = RoomBuilder.cell_w * sim.grid.tile;
const cell_h: f32 = RoomBuilder.cell_h * sim.grid.tile;
/// Rooms from which it notices players in its own patch.
const nose = 4;
/// Seconds it stays outside a vein, and lets people go after coming back.
const outing = 12;
const calm = 20;
/// Seconds after which it seeps away wherever it is stuck.
const patience = 40;
/// Pixels from a door at which it is through.
const at_door = 20;

/// Its body while no room has it.
ent: Ent,
/// Where it is, or is going to be once `due`.
room: u16,
/// The door it comes in by.
via: ?Exit = null,
moving: bool = false,
due: u64 = 0,
/// Names it in its room while that has players.
uid: ?u32 = null,
/// When it has to turn back from a room it does not belong in.
leave: u64 = 0,
/// Goes after nobody until then.
calm_until: u64 = 0,
dead: bool = false,
rng: sim.Rng,

pub fn init(w: *const World) Prowler {
    const info = sim.defs.Species.unoxcyte.info();
    const half: Vec2 = .init(info.half_w, info.half_h);
    var p: Prowler = .{
        .ent = .{
            .kind = .creature,
            .sub = @backingInt(sim.defs.Species.unoxcyte),
            .half = half,
            .hp = info.hp,
            .max_hp = info.hp,
            .data = .{ .creature = .{ .t = 0, .home = .zero, .hidden = false } },
        },
        .room = 0,
        .rng = .init(sim.Rng.hash(w.seed, 0x0C17, 0, 0)),
    };
    if (lair(w)) |id| p.room = id else p.dead = true;
    return p;
}

fn isVein(n: *const Node) bool {
    return n.theme == .unox_vein;
}

/// The vein furthest from the start, up to a point, and with the most others joined to it.
fn lair(w: *const World) ?u16 {
    var best: ?u16 = null;
    var most: i32 = -1;
    for (w.rooms) |*n| {
        if (!isVein(n) or n.kind != .normal) continue;
        var walk: World.Walk = undefined;
        World.route(w.rooms, 0, n.id, &walk);
        var hops: [World.max_draft]u8 = undefined;
        spread(w.rooms, n.id, std.math.maxInt(u8) - 1, veinDoor, &hops);
        var patch: i32 = 0;
        for (hops[0..w.rooms.len]) |h| patch += @intFromBool(h != unreached);
        const score = 20 * @min(walk.hops(), 5) + @min(patch, 19);
        if (score <= most) continue;
        most = score;
        best = n.id;
    }
    return best;
}

const unreached = std.math.maxInt(u8);

fn veinDoor(rooms: []const Node, from: *const Node, e: Exit) bool {
    return passable(rooms, from, e) and isVein(from) and isVein(&rooms[e.neighbor]);
}

/// Locks stop it, and it never strays further from its veins than the next room.
fn passable(rooms: []const Node, from: *const Node, e: Exit) bool {
    return e.gate == .none and !e.secret and (isVein(from) or isVein(&rooms[e.neighbor]));
}

fn anyDoor(_: []const Node, _: *const Node, e: Exit) bool {
    return !e.secret;
}

/// How many doors away every room is, as far as that is at most `reach`.
fn spread(rooms: []const Node, from: u16, reach: u8, comptime opens: fn ([]const Node, *const Node, Exit) bool, hops: *[World.max_draft]u8) void {
    @memset(hops, unreached);
    var queue: [World.max_draft]u16 = undefined;
    queue[0] = from;
    hops[from] = 0;
    var len: usize = 1;
    var head: usize = 0;
    while (head < len) : (head += 1) {
        const n = &rooms[queue[head]];
        if (hops[n.id] == reach) break;
        for (n.exits()) |e| {
            if (hops[e.neighbor] != unreached or !opens(rooms, n, e)) continue;
            hops[e.neighbor] = hops[n.id] + 1;
            queue[len] = e.neighbor;
            len += 1;
        }
    }
}

/// Whether two rooms are at most this many doors apart.
pub fn within(rooms: []const Node, a: u16, b: u16, doors: u8) bool {
    var hops: [World.max_draft]u8 = undefined;
    spread(rooms, a, doors, anyDoor, &hops);
    return hops[b] != unreached;
}

fn seconds(s: f32) u64 {
    return @intFromFloat(@max(0, s) * rate);
}

/// Sets off through a door of the room it is in.
fn go(p: *Prowler, rooms: []const Node, now: u64, e: Exit, after: f32) void {
    const to = &rooms[e.neighbor];
    p.via = for (to.exits()) |back| {
        if (back.neighbor == p.room and back.side == e.side.opposite() and back.cell.eql(e.cell.step(e.side))) break back;
    } else null;
    p.room = to.id;
    p.moving = true;
    p.due = now + seconds(after);
}

/// Out of a room that is no vein, by the door it came through if there is one.
fn wayBack(p: *const Prowler, rooms: []const Node) ?Exit {
    if (p.via) |e| return e;
    const n = &rooms[p.room];
    for (n.exits()) |e| {
        if (passable(rooms, n, e)) return e;
    }
    return null;
}

/// How long it takes to cross a room it has all to itself.
fn crossing(n: *const Node) f32 {
    return (@as(f32, n.cw) * cell_w + @as(f32, n.ch) * cell_h) / 2 / sim.unoxcyte.speed;
}

/// Lets it act in a world where nobody can see it. `peopled` says which rooms have players.
pub fn roam(p: *Prowler, rooms: []const Node, now: u64, peopled: anytype) void {
    if (p.dead or p.uid != null or now < p.due) return;
    p.moving = false;
    const n = &rooms[p.room];
    if (!isVein(n)) {
        p.calm_until = now + seconds(calm);
        return p.go(rooms, now, p.wayBack(rooms) orelse return, 1);
    }
    p.via = null;
    var hops: [World.max_draft]u8 = undefined;
    spread(rooms, p.room, nose, veinDoor, &hops);
    var prey: ?u16 = null;
    for (rooms) |*o| {
        if (hops[o.id] != unreached and peopled.has(o.id) and (prey == null or hops[o.id] < hops[prey.?])) prey = o.id;
    }
    if (prey) |to| {
        spread(rooms, to, nose, veinDoor, &hops);
        for (n.exits()) |e| {
            if (veinDoor(rooms, n, e) and hops[e.neighbor] < hops[p.room]) return p.go(rooms, now, e, crossing(n));
        }
    }
    const pick = p.rng.below(@as(u32, n.exit_len) + 1);
    if (pick < n.exit_len and veinDoor(rooms, n, n.exits()[pick])) return p.go(rooms, now, n.exits()[pick], crossing(n));
    p.due = now + seconds(p.rng.range(5, 15));
}

/// Whether it is to be seen in its room as soon as that has players.
pub fn isThere(p: *const Prowler, now: u64) bool {
    return !p.dead and p.uid == null and (!p.moving or now >= p.due);
}

/// Shows it in its room, at the door it came by or well away from whoever is there.
pub fn enter(p: *Prowler, rooms: []const Node, r: *Room, now: u64) void {
    const n = &rooms[p.room];
    const at = (if (p.via) |e| sim.unoxcyte.placeNear(r, doorAt(n, e)) else sim.unoxcyte.hidingPlace(r)) orelse return p.wait(now);
    p.uid = sim.unoxcyte.arrive(r, p.ent, at) orelse return p.wait(now);
    p.moving = false;
    p.leave = if (isVein(n)) std.math.maxInt(u64) else now + seconds(outing);
}

/// Puts it in a room with players, wherever it was. Only for debugging and tests.
pub fn summon(p: *Prowler, old: ?*Room, r: *Room, room: u16, at: Vec2) bool {
    if (old) |o| {
        p.withdraw(o);
        o.flush();
    }
    if (p.dead) return false;
    p.room = room;
    p.via = null;
    p.moving = false;
    p.leave = std.math.maxInt(u64);
    p.uid = sim.unoxcyte.arrive(r, p.ent, sim.unoxcyte.placeNear(r, at) orelse return false);
    return p.uid != null;
}

fn wait(p: *Prowler, now: u64) void {
    p.due = now + rate;
    p.moving = true;
}

fn doorAt(n: *const Node, e: Exit) Vec2 {
    const door = RoomBuilder.doorTile(n, e);
    return Trail.middle(.{ .x = door.x, .y = door.y - 1 });
}

/// Watches over it in a room with players. Outside its veins it soon turns back.
pub fn watch(p: *Prowler, rooms: []const Node, r: *Room, now: u64) void {
    const e = r.resolve(.{ .uid = p.uid orelse return }) orelse {
        p.dead = true;
        p.uid = null;
        return;
    };
    if (now < p.leave) return;
    const n = &rooms[p.room];
    const back = p.wayBack(rooms) orelse return;
    const c = &e.data.creature;
    const door = doorAt(n, back);
    c.away = door;
    if (c.grip > 0 or (c.home.dist(door) > at_door and now < p.leave + seconds(patience))) return;
    r.emit(.splash, e.pos, .zero, 0);
    p.withdraw(r);
    r.flush();
    p.calm_until = now + seconds(calm);
    p.go(rooms, now, back, 1);
}

/// Takes it out of a room nobody is in any more, or that it is leaving.
pub fn withdraw(p: *Prowler, r: *Room) void {
    const e = r.resolve(.{ .uid = p.uid orelse return });
    p.uid = null;
    if (e == null or e.?.dead) {
        p.dead = true;
        return;
    }
    p.ent = e.?.*;
    p.via = null;
    e.?.dead = true;
}

/// How far it is from a door in the room it shares with players, if it is awake.
pub fn distance(p: *const Prowler, r: *Room, id: u16, door: Vec2) ?f32 {
    if (p.dead or p.room != id) return null;
    const e = r.resolve(.{ .uid = p.uid orelse return null }) orelse return null;
    return if (e.stun > 0) null else e.pos.dist(door);
}

/// Goes after the last player to leave its room.
pub fn pursue(p: *Prowler, rooms: []const Node, now: u64, e: Exit, away: f32) void {
    const n = &rooms[p.room];
    if (p.dead or p.uid != null or !passable(rooms, n, e)) return;
    if (!isVein(n)) return p.roam(rooms, now, nobody);
    if (!isVein(&rooms[e.neighbor]) and now < p.calm_until) return;
    p.go(rooms, now, e, 1 + away / sim.unoxcyte.speed);
}

const nobody: struct {
    fn has(_: @This(), _: u16) bool {
        return false;
    }
} = .{};

/// In cells of the world graph.
pub fn position(p: *const Prowler, rooms: []const Node, r: ?*Room) Vec2 {
    const n = &rooms[p.room];
    if (r) |room| if (p.uid) |uid| if (room.resolve(.{ .uid = uid })) |e| return worldPos(n, e.pos);
    return .init(sim.math.float(n.x) + sim.math.float(n.cw) / 2, sim.math.float(n.y) + sim.math.float(n.ch) / 2);
}

pub fn worldPos(n: *const Node, at: Vec2) Vec2 {
    return .init(sim.math.float(n.x) + at.x / cell_w, sim.math.float(n.y) + at.y / cell_h);
}

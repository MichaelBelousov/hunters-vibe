//! One round between the players of one group. Each owns a world; a room only runs while someone is in it, and each player
//! hears only about the room they are in. Portals are joins between two worlds: each leads to exactly one other portal and
//! back. A world's portals are dead until its generator runs, then each pairs up with a free portal of the same ring in
//! another powered world. A join lasts as long as both worlds do.
const std = @import("std");
const sim = @import("sim");
const protocol = @import("protocol.zig");
const Stream = @import("Stream.zig");
const Prowler = @import("Prowler.zig");
const Room = sim.Room;
const World = sim.World;
const Vec2 = sim.Vec2;
const Ent = sim.entity.Ent;
const RoomBuilder = sim.RoomBuilder;
const Bag = sim.Bag;
const Writer = protocol.Writer;

const Match = @This();

pub const seats = 16;
const rate = sim.player.ticks_per_second;
const max_ents = 256;
/// How often players get updates, and how often when nothing in the room moves by itself.
const lively_hz = 24;
const quiet_hz = 2;
/// Ticks between sending changed tiles, and the most sent at once.
const tile_ticks = 3;
const max_tile_changes = 512;
const max_state_packets = 6;
/// How often a radar sweeps, and how many doors away it finds things.
const radar_hz = 4;
const radar_doors = 2;
/// Ticks without input before a player is simulated as standing still.
const starve_ticks = 12;
/// Steps a player may run in one tick to catch up after a gap.
const max_burst = 3;
const max_credit = 12;
/// How far ahead of the last simulated input a client may be.
const max_lead = 10 * rate;
/// Worlds a player remembers the map of.
const max_atlas = 24;
/// Fits the largest room even if no two neighbouring tiles are alike.
const scratch_size = 48 * 1024;

pub const Config = struct {
    seed: u64 = 1,
    respawn_ticks: u32 = 3 * rate,
    reset_ticks: u32 = 25 * rate,
    /// Lets every client conjure items. Only for debugging and tests.
    cheats: bool = false,
};

/// Memory that matches take turns using.
pub const Tools = struct {
    gpa: std.mem.Allocator,
    builder: *RoomBuilder,
    scratch: *[scratch_size]u8,
    /// Making a world takes a good part of a tick, so only one is made in each. Everyone else waits their turn.
    may_make_world: bool = true,
    log: Log = .{},

    pub fn init(gpa: std.mem.Allocator) !Tools {
        const builder: *RoomBuilder = try .create(gpa);
        errdefer builder.destroy(gpa);
        return .{ .gpa = gpa, .builder = builder, .scratch = try gpa.create([scratch_size]u8) };
    }

    pub fn deinit(t: *Tools) void {
        t.builder.destroy(t.gpa);
        t.gpa.destroy(t.scratch);
    }
};

/// Lines for whoever runs the server. Forgets what does not fit until it is read.
pub const Log = struct {
    buf: [4096]u8 = undefined,
    len: usize = 0,

    fn add(l: *Log, line: []const u8) void {
        if (l.len + line.len + 1 > l.buf.len) return;
        @memcpy(l.buf[l.len..][0..line.len], line);
        l.buf[l.len + line.len] = '\n';
        l.len += line.len + 1;
    }

    /// What was logged since the last time. Valid until the next line.
    pub fn take(l: *Log) []const u8 {
        defer l.len = 0;
        return l.buf[0..l.len];
    }
};

const Door = struct { land: u16, room: u16 };

/// A world somebody owns or owned.
pub const Land = struct {
    id: u16,
    owner: u8,
    world: World,
    rooms: []?*Room,
    /// Where someone appears in each room built so far who did not come through a door.
    hubs: []Vec2,
    /// The portal hall of each ring, what its portal joins, and how often that was used.
    halls: [World.ring_count]u16,
    joins: [World.ring_count]?Door = @splat(null),
    tally: [World.ring_count]u16 = @splat(0),
    powered: bool = false,
    prowler: Prowler,
};

/// A creature on its way through a door behind a player.
const Follower = struct { ent: Ent, land: u16, room: u16, at: Vec2, due: u64 };
const max_followers = 8;
/// How close behind it has to be, and how many come at once.
const follow_distance = 220;
const follow_count = 2;

const RoomSet = std.StaticBitSet(512);
const Page = struct { land: u16, rooms: RoomSet };

pub const Seat = struct {
    live: bool = false,
    name_buf: [protocol.max_name]u8 = undefined,
    name_len: u8 = 0,
    stream: Stream = undefined,

    /// The room this player is in, or null while dead.
    room: ?u16 = null,
    /// The world that room is in. Meaningless while dead, since it may be gone.
    land: *Land = undefined,
    home: u16 = 0,
    /// Names this player within rooms. New with every life.
    life: u32 = 0,
    /// Counts rooms entered, so clients can tell which one an update is about.
    serial: u16 = 0,
    respawn_in: u32 = 0,
    /// Rooms seen this run, by world.
    atlas: [max_atlas]Page = undefined,
    atlas_len: usize = 0,

    ack: u32 = 0,
    starved: u8 = 0,
    /// Earned one per tick and spent one per step, so sending input faster does not move anyone faster.
    credit: u8 = 0,
    /// Indexed by sequence number. Entries at or below `ack` are spent.
    inputs: [protocol.max_inputs]sim.Input = @splat(.{}),
    /// The last command carried out.
    command: u16 = 0,
    /// Updates come at full rate until then.
    lively_until: u64 = 0,
    last_hp: f32 = 0,
    /// What the radar showed last, which is nothing without one.
    blips: [1 + seats * protocol.blip_size]u8 = @splat(0),
    blip_len: usize = 1,

    pub fn name(s: *const Seat) []const u8 {
        return s.name_buf[0..s.name_len];
    }

    pub fn addInput(s: *Seat, input: sim.Input) void {
        if (input.seq <= s.ack or input.seq - s.ack > max_lead) return;
        const slot = &s.inputs[input.seq % protocol.max_inputs];
        if (input.seq > slot.seq) slot.* = input;
    }

    fn nextInput(s: *const Seat) ?sim.Input {
        var best: ?sim.Input = null;
        for (s.inputs) |i| {
            if (i.seq > s.ack and (best == null or i.seq < best.?.seq)) best = i;
        }
        return best;
    }

    fn page(s: *Seat, land: u16) *RoomSet {
        for (s.atlas[0..s.atlas_len]) |*p| {
            if (p.land == land) return &p.rooms;
        }
        if (s.atlas_len == max_atlas) {
            std.mem.copyForwards(Page, s.atlas[0 .. max_atlas - 1], s.atlas[1..]);
            s.atlas_len -= 1;
        }
        s.atlas[s.atlas_len] = .{ .land = land, .rooms = .empty };
        s.atlas_len += 1;
        return &s.atlas[s.atlas_len - 1].rooms;
    }
};

tools: *Tools,
cfg: Config,
seat: [seats]Seat = @splat(.{}),
/// In the order they were made.
lands: std.ArrayList(*Land) = .empty,
next_land: u16 = 1,
lives: u32 = 0,
round: u32 = 0,
now: u64 = 0,
/// Ticks until the next round, once somebody has won this one.
reset_in: ?u32 = null,
followers: [max_followers]Follower = undefined,
follower_len: usize = 0,
roster: [1024]u8 = undefined,
roster_len: usize = 0,
roster_dirty: bool = false,

pub fn init(tools: *Tools, cfg: Config) Match {
    return .{ .tools = tools, .cfg = cfg };
}

pub fn deinit(m: *Match) void {
    for (&m.seat) |*s| {
        if (s.live) m.tools.gpa.destroy(s.stream.buf);
    }
    m.clearLands();
    m.lands.deinit(m.tools.gpa);
}

pub fn online(m: *const Match) usize {
    var n: usize = 0;
    for (&m.seat) |*s| n += @intFromBool(s.live);
    return n;
}

/// What clients know the player by.
pub fn idOf(m: *const Match, s: *const Seat) u8 {
    return @intCast(s - &m.seat[0] + 1);
}

/// `wanted` is whatever the client sent as a name.
pub fn join(m: *Match, i: usize, wanted: []const u8) !void {
    const s = &m.seat[i];
    const buf = try m.tools.gpa.create([Stream.capacity]u8);
    s.* = .{ .live = true, .stream = .{ .buf = buf } };
    for (wanted) |c| {
        if (s.name_len == protocol.max_name) break;
        if (c < ' ' or c > '~' or (c == ' ' and s.name_len == 0)) continue;
        s.name_buf[s.name_len] = std.ascii.toUpper(c);
        s.name_len += 1;
    }
    s.name_len = @intCast(std.mem.trimEnd(u8, s.name(), " ").len);
    if (s.name_len == 0) s.name_len = @intCast((std.fmt.bufPrint(&s.name_buf, "HUNTER {d}", .{i + 1}) catch unreachable).len);
    m.startRun(s) catch |err| {
        s.live = false;
        m.tools.gpa.destroy(buf);
        return err;
    };
    m.shoutAll("{s} OPENED A WORLD", .{s.name()});
    // Everyone else hears once something changes, but a newcomer knows nothing.
    m.roster_len = 0;
}

pub fn drop(m: *Match, i: usize) void {
    const s = &m.seat[i];
    m.vacate(s);
    s.live = false;
    m.tools.gpa.destroy(s.stream.buf);
    m.shoutAll("{s} LEFT", .{s.name()});
    m.prune();
    m.roster_dirty = true;
}

pub fn roomOf(_: *Match, s: *const Seat) ?*Room {
    const id = s.room orelse return null;
    return s.land.rooms[id];
}

pub fn entOf(m: *Match, s: *const Seat) ?*Ent {
    return (m.roomOf(s) orelse return null).playerById(s.life);
}

pub fn landById(m: *Match, id: u16) ?*Land {
    for (m.lands.items) |l| {
        if (l.id == id) return l;
    }
    return null;
}

/// Null once the owner has died and moved on to a new world.
pub fn ownerOf(m: *Match, l: *const Land) ?*Seat {
    const s = &m.seat[l.owner];
    return if (s.live and s.home == l.id) s else null;
}

fn message(m: *Match, kind: protocol.Message) Writer {
    var w: Writer = .{ .buf = m.tools.scratch };
    w.tag(kind);
    return w;
}

fn sendAll(m: *Match, data: []const u8) void {
    for (&m.seat) |*s| {
        if (s.live) s.stream.send(data);
    }
}

fn compose(m: *Match, comptime fmt: []const u8, args: anytype) Writer {
    var w = m.message(.text);
    var buf: [120]u8 = undefined;
    w.text(std.fmt.bufPrint(&buf, fmt, args) catch &buf);
    return w;
}

fn shout(m: *Match, s: *Seat, comptime fmt: []const u8, args: anytype) void {
    s.stream.send(m.compose(fmt, args).written());
}

fn shoutAll(m: *Match, comptime fmt: []const u8, args: anytype) void {
    const w = m.compose(fmt, args);
    m.tools.log.add(w.written()[2..]);
    m.sendAll(w.written());
}

/// Begins a run from nothing: fresh hunter, fresh world, no map knowledge.
fn startRun(m: *Match, s: *Seat) !void {
    m.tools.may_make_world = false;
    const l = try m.addLand(s);
    errdefer {
        _ = m.lands.pop();
        m.destroyLand(l);
    }
    _ = try m.openRoom(l, 0);
    s.atlas_len = 0;
    s.inputs = @splat(.{});
    s.stream.send(m.message(.new_run).written());
    s.home = l.id;
    m.lives = m.lives % std.math.maxInt(u31) + 1;
    s.life = m.lives;
    s.room = null;
    const placed = m.settle(s, .init(s.life, m.idOf(s)), l, 0, null);
    std.debug.assert(placed);
}

fn addLand(m: *Match, s: *Seat) !*Land {
    const gpa = m.tools.gpa;
    const l = try gpa.create(Land);
    errdefer gpa.destroy(l);
    const id = m.next_land;
    var world: World = try .init(gpa, sim.Rng.hash(m.cfg.seed, m.idOf(s), m.round, id));
    errdefer world.deinit(gpa);
    const rooms = try gpa.alloc(?*Room, world.rooms.len);
    errdefer gpa.free(rooms);
    @memset(rooms, null);
    const hubs = try gpa.alloc(Vec2, rooms.len);
    errdefer gpa.free(hubs);
    l.* = .{ .id = id, .owner = m.idOf(s) - 1, .world = world, .rooms = rooms, .hubs = hubs, .halls = undefined, .prowler = .init(&world) };
    for (world.rooms) |*n| {
        if (n.kind == .portal) l.halls[n.ring] = n.id;
    }
    try m.lands.append(gpa, l);
    for (0..std.math.maxInt(u16)) |_| {
        m.next_land = m.next_land % std.math.maxInt(u16) + 1;
        if (m.landById(m.next_land) == null) break;
    }
    return l;
}

fn destroyLand(m: *Match, l: *Land) void {
    const gpa = m.tools.gpa;
    for (l.rooms) |r| if (r) |room| {
        room.deinit(gpa);
        gpa.destroy(room);
    };
    gpa.free(l.rooms);
    gpa.free(l.hubs);
    l.world.deinit(gpa);
    gpa.destroy(l);
}

fn clearLands(m: *Match) void {
    for (m.lands.items) |l| m.destroyLand(l);
    m.lands.clearRetainingCapacity();
    m.follower_len = 0;
}

/// Builds the room if this is the first visit, and gets it ready for players.
fn openRoom(m: *Match, l: *Land, id: u16) !*Room {
    const gpa = m.tools.gpa;
    if (l.rooms[id]) |r| {
        try r.wake(gpa, max_ents);
        return r;
    }
    const node = &l.world.rooms[id];
    const r = try gpa.create(Room);
    errdefer gpa.destroy(r);
    m.tools.builder.build(&l.world, node);
    var o = m.tools.builder.options();
    o.max_ents = max_ents;
    o.max_players = seats;
    r.* = try .init(gpa, o);
    l.rooms[id] = r;
    l.hubs[id] = m.tools.builder.hub;
    showState(l, id);
    if (node.kind == .portal) m.joinPortals();
    return r;
}

/// Moves a player to a room of any world. Without a position they arrive in its middle, briefly safe. Leaves them be and
/// returns false if they cannot be let in.
pub fn place(m: *Match, s: *Seat, l: *Land, id: u16, at: ?Vec2) bool {
    const e = m.entOf(s) orelse return false;
    const to = m.openRoom(l, id) catch return false;
    const from = m.roomOf(s).?;
    if (to != from and !to.hasSpace()) return false;
    const old = .{ .land = s.land, .room = s.room.? };
    const settled = m.settle(s, from.leave(e), l, id, at);
    std.debug.assert(settled);
    m.restIfEmpty(old.land, old.room);
    return true;
}

fn settle(m: *Match, s: *Seat, traveler: Room.Traveler, l: *Land, id: u16, at: ?Vec2) bool {
    const r = l.rooms[id].?;
    var t = traveler;
    const pos = at orelse blk: {
        t.player.move = .{ .face = 1, .prev = t.player.move.prev };
        t.ent.invuln = 2;
        break :blk l.hubs[id].sub(.init(0, sim.player.half.y));
    };
    t.player.at_home = s.home == l.id;
    setPower(&t.ent, &t.player, l.powered);
    if (r.enter(t, pos) == null) return false;
    s.land = l;
    s.room = id;
    s.serial +%= 1;
    s.lively_until = m.now + rate;
    m.sendRoom(s, r);
    m.learn(s, id);
    m.roster_dirty = true;
    return true;
}

/// Takes a player out of the room they are in, if any.
fn vacate(m: *Match, s: *Seat) void {
    const id = s.room orelse return;
    if (m.entOf(s)) |e| _ = m.roomOf(s).?.leave(e);
    s.room = null;
    m.restIfEmpty(s.land, id);
}

fn restIfEmpty(m: *Match, l: *Land, id: u16) void {
    for (&m.seat) |*o| {
        if (o.live and o.room == id and o.land == l) return;
    }
    const r = l.rooms[id].?;
    if (l.prowler.room == id) l.prowler.withdraw(r);
    r.fx.len = 0;
    r.notices.len = 0;
    r.flush();
    r.rest(m.tools.gpa);
}

fn setPower(e: *Ent, p: *sim.entity.Player, on: bool) void {
    if (p.core_power == on) return;
    p.core_power = on;
    Room.refresh(e, p);
    p.bag_changed = true;
}

fn learn(m: *Match, s: *Seat, id: u16) void {
    const known = s.page(s.land.id);
    known.set(id);
    const rooms = s.land.world.rooms;
    var w = m.message(.map);
    w.int(u16, s.land.id);
    const count = w.reserve();
    var told: RoomSet = .empty;
    // Its neighbours again, since a door between two known rooms looks different from both sides.
    for (rooms[id].exits()) |e| {
        if (!known.isSet(e.neighbor) or told.isSet(e.neighbor)) continue;
        told.set(e.neighbor);
        writeNode(&w, &rooms[e.neighbor], known);
        count.* += 1;
    }
    writeNode(&w, &rooms[id], known);
    count.* += 1;
    s.stream.send(w.written());
}

/// Only visited rooms are ever sent. Their doors come with them, except secret ones nobody has used yet.
fn writeNode(w: *Writer, n: *const World.Node, known: *const RoomSet) void {
    w.int(u16, n.id);
    w.place(.{ .x = n.x, .y = n.y });
    for ([_]u8{ n.cw, n.ch, n.ring, @backingInt(n.kind), @backingInt(n.theme) }) |v| w.int(u8, v);
    const doors = w.reserve();
    for (n.exits()) |e| {
        if (e.secret and !known.isSet(e.neighbor)) continue;
        w.tag(e.side);
        w.place(e.cell);
        w.tag(e.gate);
        w.flag(known.isSet(e.neighbor));
        doors.* += 1;
    }
}

fn sendRoom(m: *Match, s: *Seat, r: *Room) void {
    const n = &s.land.world.rooms[s.room.?];
    var w = m.message(.room);
    w.int(u16, s.serial);
    w.int(u16, s.land.id);
    w.int(u16, n.id);
    for ([_]u8{ @backingInt(n.kind), @backingInt(n.theme), n.ring }) |v| w.int(u8, v);
    w.int(u16, r.playerById(s.life).?.id);
    w.int(u16, @intCast(r.field.w));
    w.int(u16, @intCast(r.field.h));
    w.int(u8, @intCast(r.gates.len));
    for (r.gates) |g| {
        w.tag(g.ability);
        for ([_]f32{ g.x0, g.y0, g.x1, g.y1 }) |v| w.float(v);
    }
    w.tiles(r.field.cells);
    s.stream.send(w.written());
}

pub fn tick(m: *Match) void {
    m.now += 1;
    for (&m.seat) |*s| {
        if (!s.live) continue;
        if (s.room == null) {
            s.respawn_in -|= 1;
            if (s.respawn_in > 0 or !m.tools.may_make_world) continue;
            // Without memory for another world, waits a little longer.
            if (m.startRun(s)) m.prune() else |_| {
                s.respawn_in = rate;
            }
        } else m.advance(s);
    }
    m.bringFollowers();
    for (m.lands.items) |l| m.prowl(l);
    for (0..seats) |i| {
        const r = m.firstIn(i) orelse continue;
        r.tick();
    }
    for (0..seats) |i| {
        const r = m.firstIn(i) orelse continue;
        m.handleEvents(r, m.seat[i].land);
    }
    if (m.reset_in) |n| {
        m.reset_in = n -| 1;
        if (n == 0) m.resetRound();
    }
}

/// The room a seat is in, if no earlier seat is in the same one.
fn firstIn(m: *Match, i: usize) ?*Room {
    const s = &m.seat[i];
    if (!s.live) return null;
    const r = m.roomOf(s) orelse return null;
    for (m.seat[0..i]) |*o| {
        if (o.live and m.roomOf(o) == r) return null;
    }
    return r;
}

const Peopled = struct {
    m: *Match,
    l: *Land,

    pub fn has(q: Peopled, id: u16) bool {
        for (&q.m.seat) |*s| {
            if (s.live and s.room == id and s.land == q.l) return true;
        }
        return false;
    }
};

fn prowl(m: *Match, l: *Land) void {
    const p = &l.prowler;
    const rooms = l.world.rooms;
    const peopled: Peopled = .{ .m = m, .l = l };
    if (!peopled.has(p.room)) return p.roam(rooms, m.now, peopled);
    const r = l.rooms[p.room].?;
    if (p.uid != null) p.watch(rooms, r, m.now) else if (p.isThere(m.now)) p.enter(rooms, r, m.now);
}

fn advance(m: *Match, s: *Seat) void {
    s.credit = @min(max_credit, s.credit + 1);
    for (0..@min(max_burst, s.credit)) |_| {
        const input = s.nextInput() orelse {
            s.starved +|= 1;
            if (s.starved >= starve_ticks) m.step(s, .{ .seq = s.ack });
            return;
        };
        s.starved = 0;
        s.ack = input.seq;
        m.step(s, input);
    }
}

fn step(m: *Match, s: *Seat, input: sim.Input) void {
    s.credit -= 1;
    const e = m.entOf(s) orelse return;
    if (e.dead) return;
    if (input.buttons != sim.Buttons{}) s.lively_until = m.now + rate;
    if (m.roomOf(s).?.stepPlayer(e, input)) |used| switch (used) {
        .portal => if (m.usePortal(s)) return,
        .generator => m.powerOn(s.land),
        .terminal => m.readTerminal(s),
        else => {},
    };
    if (!e.dead) m.cross(s, e);
}

fn readTerminal(m: *Match, s: *Seat) void {
    const n = &s.land.world.rooms[s.room.?];
    if (n.ring >= World.ring_count) return;
    const t = &s.land.world.targets[n.ring];
    const here = n.kind == .portal;
    const bag = &m.roomOf(s).?.playerOf(m.entOf(s).?).?.bag;
    // Another terminal, another piece, as long as any are missing.
    const part: ?usize = for (0..Bag.parts_per_key) |i| {
        const k = (n.id + i) % Bag.parts_per_key;
        if (bag.wants(.part, @intCast(n.ring * Bag.parts_per_key + k))) break k;
    } else null;
    var w = m.message(.marker);
    w.int(u16, s.land.id);
    w.int(u8, 1 + @as(u8, @intFromBool(!here)) + @intFromBool(part != null));
    w.tag(World.Kind.vault);
    w.place(t.vault);
    if (!here) {
        w.tag(World.Kind.portal);
        w.place(t.portal);
    }
    if (part) |k| {
        w.tag(World.Kind.security);
        w.place(t.parts[k]);
    }
    s.stream.send(w.written());
    m.shout(s, "SURVEY: VAULT{s}{s} MARKED", .{ if (here) "" else ", PORTAL", if (part == null) "" else ", KEYCARD PIECE" });
}

/// Hands a player to the neighbouring room once their centre passes a doorway.
fn cross(m: *Match, s: *Seat, e: *Ent) void {
    const r = m.roomOf(s).?;
    const at = e.pos;
    const side: World.Side = if (at.x < 0) .left else if (at.x >= r.width()) .right else if (at.y < 0) .up else if (at.y >= r.height()) .down else return;
    const n = &s.land.world.rooms[s.room.?];
    if (exitAt(n, at, side)) |exit| {
        if (m.passDoor(s, n, exit, at)) return;
    }
    const p = r.playerOf(e).?;
    p.move.pos = .init(std.math.clamp(at.x, 12, r.width() - 12), std.math.clamp(at.y, 12, r.height() - 12));
    e.pos = p.move.pos;
}

const cell_px = Vec2.init(RoomBuilder.cell_w * sim.grid.tile, RoomBuilder.cell_h * sim.grid.tile);

fn exitAt(n: *const World.Node, at: Vec2, side: World.Side) ?World.Exit {
    const cx = n.x + std.math.clamp(std.math.lossyCast(i32, at.x / cell_px.x), 0, n.cw - 1);
    const cy = n.y + std.math.clamp(std.math.lossyCast(i32, at.y / cell_px.y), 0, n.ch - 1);
    for (n.exits()) |e| {
        if (e.side == side and e.cell.x == cx and e.cell.y == cy) return e;
    }
    return null;
}

fn passDoor(m: *Match, s: *Seat, n: *const World.Node, exit: World.Exit, at: Vec2) bool {
    const to = &s.land.world.rooms[exit.neighbor];
    const r = m.openRoom(s.land, to.id) catch return false;
    if (exit.secret) for (to.exits()) |back| {
        if (back.neighbor == n.id and back.side == exit.side.opposite()) RoomBuilder.setPlug(&r.field, to, back, .empty);
    };
    if (exit.side == .up) {
        const move = &m.roomOf(s).?.playerOf(m.entOf(s).?).?.move;
        move.vel.y = @min(move.vel.y, -250);
    }
    const left = m.roomOf(s).?;
    const there = at.add(.init(sim.math.float(n.x - to.x) * cell_px.x, sim.math.float(n.y - to.y) * cell_px.y));
    // Entering the next room makes everyone in this one forget the player.
    const behind = m.findFollowers(s, at, exit.side, r, to.id, there);
    const l = s.land;
    const chaser = l.prowler.distance(left, n.id, at);
    if (!m.place(s, l, to.id, there)) return false;
    if (chaser) |away| l.prowler.pursue(l.world.rooms, m.now, exit, away);
    for (m.followers[m.follower_len..][0..behind]) |f| left.resolve(f.ent.ref()).?.dead = true;
    m.follower_len += behind;
    if (behind > 0) left.flush();
    return true;
}

/// Notes down whatever hunts players and is right behind this one. Returns how many there are.
fn findFollowers(m: *Match, s: *Seat, door: Vec2, side: World.Side, to: *Room, id: u16, there: Vec2) usize {
    const prey = m.entOf(s).?.ref();
    var n: usize = 0;
    for (m.roomOf(s).?.ents()) |*e| {
        const species = e.species() orelse continue;
        const away = e.pos.dist(door);
        if (!species.habits().hunts or !e.data.creature.target.eql(prey) or e.dead or e.stun > 0 or away > follow_distance) continue;
        // Only wings help with a door in the ceiling.
        if (side == .up and !species.info().flies) continue;
        if (n == follow_count or m.follower_len + n == max_followers) break;
        const at = to.threshold(there, e.half) orelse continue;
        const seconds = 0.6 + away / species.info().speed;
        m.followers[m.follower_len + n] = .{ .ent = e.*, .land = s.land.id, .room = id, .at = at, .due = m.now + @as(u64, @intFromFloat(seconds * rate)) };
        n += 1;
    }
    return n;
}

fn bringFollowers(m: *Match) void {
    var i = m.follower_len;
    while (i > 0) {
        i -= 1;
        const f = m.followers[i];
        if (m.now < f.due) continue;
        m.follower_len -= 1;
        m.followers[i] = m.followers[m.follower_len];
        const l = m.landById(f.land) orelse continue;
        const r = m.openRoom(l, f.room) catch continue;
        r.receive(f.ent, f.at);
        m.restIfEmpty(l, f.room);
    }
}

pub fn powerOn(m: *Match, l: *Land) void {
    if (l.powered) return;
    l.powered = true;
    for (l.rooms, 0..) |r, id| {
        if (r != null) showState(l, @intCast(id));
    }
    for (&m.seat) |*s| {
        if (!s.live or s.land != l) continue;
        const e = m.entOf(s) orelse continue;
        setPower(e, m.roomOf(s).?.playerOf(e).?, true);
    }
    if (m.ownerOf(l)) |o| m.shout(o, "GENERATOR RUNNING. PORTALS AND CORE DOOR ARE LIVE", .{});
    m.joinPortals();
}

const PortalState = enum(u8) { off, searching, open };

/// Makes the fixtures of a room look the way its world is.
fn showState(l: *Land, id: u16) void {
    const ring = l.world.rooms[id].ring;
    for (l.rooms[id].?.ents()) |*e| switch (e.kind) {
        .generator => e.sub = @intFromBool(l.powered),
        .portal => {
            const state: PortalState = if (l.joins[ring] != null) .open else if (l.powered) .searching else .off;
            e.sub = @backingInt(state);
            e.data = .{ .tally = l.tally[ring] };
        },
        else => {},
    };
}

fn isFree(m: *Match, l: *const Land, ring: usize) bool {
    return l.powered and m.ownerOf(l) != null and l.rooms[l.halls[ring]] != null and l.joins[ring] == null;
}

fn sharedJoins(a: *const Land, b: *const Land) usize {
    var n: usize = 0;
    for (a.joins) |j| n += @intFromBool(j != null and j.?.land == b.id);
    return n;
}

/// Pairs free portals, preferring worlds that share the fewest joins already.
fn joinPortals(m: *Match) void {
    const lands = m.lands.items;
    for (lands, 0..) |a, i| for (0..World.ring_count) |ring| {
        if (!m.isFree(a, ring)) continue;
        var best: ?*Land = null;
        for (lands[i + 1 ..]) |b| {
            if (m.isFree(b, ring) and (best == null or sharedJoins(a, b) < sharedJoins(a, best.?))) best = b;
        }
        const b = best orelse continue;
        a.joins[ring] = .{ .land = b.id, .room = b.halls[ring] };
        b.joins[ring] = .{ .land = a.id, .room = a.halls[ring] };
        for ([_][2]*Land{ .{ a, b }, .{ b, a } }) |pair| {
            showState(pair[0], pair[0].halls[ring]);
            m.shout(m.ownerOf(pair[0]).?, "YOUR RING {d} PORTAL NOW JOINS {s}'S WORLD", .{ ring + 1, m.ownerOf(pair[1]).?.name() });
        }
    };
}

/// Returns whether the player went through.
fn usePortal(m: *Match, s: *Seat) bool {
    const from = s.land;
    const ring = from.world.rooms[s.room.?].ring;
    const to = from.joins[ring] orelse {
        if (from.powered) m.shout(s, "NOTHING ON THE OTHER SIDE YET", .{}) else m.shout(s, "NO POWER. FIND THE GENERATOR ROOM", .{});
        return false;
    };
    const dest = m.landById(to.land).?;
    const before = m.roomOf(s).?;
    const pos = m.entOf(s).?.pos;
    if (!m.place(s, dest, to.room, null)) return false;
    if (before.players.len > 0) before.emit(.teleport, pos, .zero, 0);
    for ([_]*Land{ from, dest }) |l| {
        l.tally[ring] +|= 1;
        showState(l, l.halls[ring]);
    }
    const e = m.entOf(s).?;
    e.invuln = 3;
    m.roomOf(s).?.emit(.teleport, e.pos, .zero, 0);
    if (m.ownerOf(dest)) |o| {
        if (o != s) m.shout(o, "A PORTAL TALLY IN YOUR WORLD JUST CHANGED", .{});
    }
    m.prune();
    return true;
}

/// Drops worlds nobody lives in, except those joined, however indirectly, to a world with a traveller in it: they may be
/// that traveller's way home.
fn prune(m: *Match) void {
    var i = m.lands.items.len;
    while (i > 0) {
        i -= 1;
        const l = m.lands.items[i];
        if (m.ownerOf(l) != null or m.isWayHome(l)) continue;
        for (l.joins, 0..) |join_, ring| {
            const other = m.landById((join_ orelse continue).land) orelse continue;
            other.joins[ring] = null;
            if (other.rooms[other.halls[ring]] != null) showState(other, other.halls[ring]);
            if (m.ownerOf(other)) |o| m.shout(o, "YOUR RING {d} PORTAL LOST ITS OTHER SIDE", .{ring + 1});
        }
        _ = m.lands.orderedRemove(i);
        m.destroyLand(l);
    }
    m.joinPortals();
}

/// Whether some traveller could reach this world through portals.
fn isWayHome(m: *Match, l: *Land) bool {
    // Follows joins outwards. Three portals each cannot make this run long, but nor may it run forever.
    const max_walk = 256;
    var queue: [max_walk]*Land = undefined;
    queue[0] = l;
    var len: usize = 1;
    var head: usize = 0;
    while (head < len) : (head += 1) {
        const at = queue[head];
        for (&m.seat) |*s| {
            if (s.live and s.room != null and s.land == at and s.home != at.id) return true;
        }
        for (at.joins) |j| {
            const next = m.landById((j orelse continue).land) orelse continue;
            // Better to keep a world too long than to lose one someone needs.
            if (len == max_walk) return true;
            if (std.mem.findScalar(*Land, queue[0..len], next) != null) continue;
            queue[len] = next;
            len += 1;
        }
    }
    return false;
}

fn seatOfLife(m: *Match, ref: sim.entity.Ref) ?*Seat {
    if (ref.kind != .player or ref.sub == 0 or ref.sub > seats) return null;
    const s = &m.seat[ref.sub - 1];
    return if (s.live) s else null;
}

fn handleEvents(m: *Match, r: *Room, l: *Land) void {
    for (r.events.slice()) |e| switch (e.kind) {
        .player_died => m.playerDied(m.seatOfLife(e.who) orelse continue, if (e.killer.eql(e.who)) .none else e.killer),
        .boss_died => m.bossDied(l),
        .unoxcyte_died => {
            l.prowler.dead = true;
            if (m.seatOfLife(e.killer)) |s| m.shoutAll("{s} KILLED THE UNOXCYTE", .{s.name()});
        },
    };
    r.events.len = 0;
}

fn playerDied(m: *Match, s: *Seat, killer: sim.entity.Ref) void {
    var w = m.message(.died);
    w.int(u8, m.idOf(s));
    w.text(s.name());
    w.flag(!killer.isNone());
    w.tag(killer.kind);
    w.int(u8, killer.sub);
    w.text(if (m.seatOfLife(killer)) |k| k.name() else "");
    s.stream.send(w.written());
    w.buf[0] = @backingInt(protocol.Message.claimed);
    m.sendAll(w.written());
    var line: [40]u8 = undefined;
    m.tools.log.add(std.fmt.bufPrint(&line, "{s} DIED", .{s.name()}) catch unreachable);
    m.vacate(s);
    s.respawn_in = @max(1, m.cfg.respawn_ticks);
    m.roster_dirty = true;
}

/// The owner of the world the boss died in wins the round.
pub fn bossDied(m: *Match, l: *Land) void {
    const s = m.ownerOf(l) orelse return;
    if (m.reset_in != null) return;
    m.reset_in = m.cfg.reset_ticks;
    var w = m.message(.victory);
    w.int(u8, m.idOf(s));
    w.text(s.name());
    m.sendAll(w.written());
    var line: [40]u8 = undefined;
    m.tools.log.add(std.fmt.bufPrint(&line, "{s} WINS THE ROUND", .{s.name()}) catch unreachable);
}

fn resetRound(m: *Match) void {
    m.reset_in = null;
    m.round += 1;
    m.clearLands();
    for (&m.seat) |*s| {
        s.room = null;
        s.respawn_in = 0;
        // The world they had is gone, and ids are not reused.
        s.home = 0;
    }
    m.shoutAll("NEW ROUND: FIND YOUR CORE", .{});
}

/// Carries out the command after the last one, and says whether that is what it was.
pub fn run(m: *Match, s: *Seat, number: u16, bytes: [sim.Command.size]u8) void {
    if (number != s.command +% 1) return;
    s.command = number;
    s.lively_until = m.now + rate;
    const e = m.entOf(s) orelse return;
    const r = m.roomOf(s).?;
    if (bytes[0] != conjure) {
        if (sim.Command.decode(bytes)) |c| r.run(e, c);
    } else if (!m.cfg.cheats) {
        m.shout(s, "CHEATS ARE OFF ON THIS SERVER", .{});
    } else if (sim.command.isItem(bytes[1], bytes[2]) and !e.dead) {
        r.conjure(e, @fromBackingInt(@intCast(bytes[1])), bytes[2]);
    }
}

/// The command that asks for an item out of nowhere, by kind and sub id.
const conjure = 6;

/// Spreads `hz` updates evenly over each second of ticks.
fn due(now: u64, hz: u64) bool {
    return now * hz / rate != (now -| 1) * hz / rate;
}

/// Tells each player about the room they are in. `address` finds where to.
pub fn broadcast(m: *Match, addresses: *const [seats]std.Io.net.IpAddress, out: anytype) void {
    if (m.roster_dirty or m.now % rate == 0) m.sendRoster();
    for (0..seats) |i| {
        const r = m.firstIn(i) orelse continue;
        m.passNotices(r);
        if (m.now % tile_ticks == 0) m.sendTiles(r);
        if (due(m.now, radar_hz)) for (&m.seat) |*s| {
            if (s.live and m.roomOf(s) == r) m.sweep(s, r);
        };
        if (due(m.now, if (m.isLively(r)) lively_hz else quiet_hz)) {
            for (&m.seat, addresses) |*s, a| {
                if (s.live and m.roomOf(s) == r) m.sendState(r, s, a, out);
            }
            r.fx.len = 0;
        }
        for (&m.seat) |*s| {
            if (!s.live or m.roomOf(s) != r) continue;
            const p = r.playerOf(m.entOf(s) orelse continue).?;
            if (!p.bag_changed) continue;
            p.bag_changed = false;
            var w = m.message(.bag);
            w.bag(p);
            s.stream.send(w.written());
        }
    }
}

/// Tells whoever holds a radar what it finds, if that changed.
fn sweep(m: *Match, s: *Seat, r: *Room) void {
    const e = m.entOf(s) orelse return;
    const l = s.land;
    const rooms = l.world.rooms;
    var w = m.message(.radar);
    const count = w.reserve();
    if (r.playerOf(e).?.bag.holds(.radar)) {
        const p = &l.prowler;
        if (!p.dead and Prowler.within(rooms, s.room.?, p.room, radar_doors)) {
            w.blip(0, p.position(rooms, l.rooms[p.room]));
            count.* += 1;
        }
        for (&m.seat) |*o| {
            if (o == s or !o.live or o.room == null or o.land != l) continue;
            const other = m.entOf(o) orelse continue;
            if (!Prowler.within(rooms, s.room.?, o.room.?, radar_doors)) continue;
            w.blip(m.idOf(o), Prowler.worldPos(&rooms[o.room.?], other.pos));
            count.* += 1;
        }
    }
    const found = w.written()[1..];
    if (std.mem.eql(u8, found, s.blips[0..s.blip_len])) return;
    @memcpy(s.blips[0..found.len], found);
    s.blip_len = found.len;
    s.stream.send(w.written());
}

fn passNotices(m: *Match, r: *Room) void {
    for (r.notices.slice()) |n| for (&m.seat) |*s| {
        if (!s.live or s.life != n.player) continue;
        var w = m.message(.notice);
        for ([_]u8{ @backingInt(n.kind), n.item_kind, n.item, n.level }) |v| w.int(u8, v);
        s.stream.send(w.written());
    };
    r.notices.len = 0;
}

/// Changes beyond the limit stay queued.
fn sendTiles(m: *Match, r: *Room) void {
    const changes = r.field.changed();
    if (changes.len == 0) return;
    const some = changes[0..@min(changes.len, max_tile_changes)];
    for (&m.seat) |*s| {
        if (!s.live or m.roomOf(s) != r) continue;
        var w = m.message(.tiles);
        w.int(u16, s.serial);
        w.int(u16, @intCast(some.len));
        for (some) |i| {
            w.int(u16, i);
            w.tile(r.field.cells[i]);
        }
        s.stream.send(w.written());
    }
    r.field.settle(some.len);
}

fn sendRoster(m: *Match) void {
    m.roster_dirty = false;
    var w = m.message(.roster);
    const count = w.reserve();
    for (&m.seat) |*s| {
        if (!s.live) continue;
        count.* += 1;
        w.int(u8, m.idOf(s));
        w.text(s.name());
        w.int(u16, if (s.room != null) s.land.id else s.home);
        w.int(u16, s.home);
        const p = if (m.entOf(s)) |e| m.roomOf(s).?.playerOf(e) else null;
        w.int(u8, if (s.room) |id| s.land.world.rooms[id].ring else 0);
        w.int(u8, std.math.lossyCast(u8, if (p) |o| o.bounty() else 1));
        w.int(u8, std.math.lossyCast(u8, if (p) |o| o.kills else 0));
    }
    if (std.mem.eql(u8, w.written(), m.roster[0..m.roster_len])) return;
    @memcpy(m.roster[0..w.len], w.written());
    m.roster_len = w.len;
    m.sendAll(w.written());
}

/// Whether anything in the room changes that its players could not work out from their own input.
fn isLively(m: *Match, r: *Room) bool {
    var players: usize = 0;
    for (&m.seat) |*s| {
        if (!s.live or m.roomOf(s) != r) continue;
        players += 1;
        const e = m.entOf(s) orelse continue;
        if (m.now < s.lively_until or e.hp != s.last_hp or r.playerOf(e).?.breath < 1) return true;
    }
    if (players > 1 or r.fx.len > 0) return true;
    for (r.ents()) |*e| switch (e.kind) {
        .creature, .shot, .boss => return true,
        .pickup => if (@abs(e.vel.x) + @abs(e.vel.y) > 1) return true,
        else => {},
    };
    return false;
}

/// Everything in the room, over as many packets as that takes. A client that has them all knows what is gone.
fn sendState(m: *Match, r: *Room, s: *Seat, to: std.Io.net.IpAddress, out: anytype) void {
    const me = m.entOf(s) orelse return;
    const body = r.playerOf(me).?;
    s.last_hp = me.hp;
    var bufs: [max_state_packets][protocol.max_packet]u8 = undefined;
    var lens: [max_state_packets]usize = undefined;
    const ents = r.ents();
    const fx = r.fx.slice();
    var shown: usize = 0;
    var played: usize = 0;
    var n: usize = 0;
    while (n < max_state_packets) : (n += 1) {
        if (n > 0 and shown == ents.len and played == fx.len) break;
        var w: Writer = .{ .buf = &bufs[n] };
        w.tag(protocol.Tell.state);
        w.int(u16, s.serial);
        w.int(u32, @truncate(m.now));
        w.int(u8, @intCast(n));
        w.int(u8, 0);
        if (n == 0) {
            w.int(u32, s.ack);
            w.int(u16, s.command);
            w.moveState(&body.move);
            w.float(me.hp);
            w.float(me.max_hp);
            w.int(u8, protocol.fraction(body.breath));
            w.flag(me.stun > 0);
            w.flag(body.scoped);
            w.hand(body.bag.hand(0));
            w.hand(body.bag.hand(1));
        }
        const count = w.reserve();
        while (shown < ents.len and w.space() > protocol.ent_size) : (shown += 1) {
            w.ent(r, &ents[shown]);
            count.* += 1;
        }
        const effects = w.reserve();
        while (played < fx.len and w.space() >= protocol.fx_size) : (played += 1) {
            w.effect(fx[played]);
            effects.* += 1;
        }
        lens[n] = w.len;
    }
    for (0..n) |i| {
        bufs[i][8] = @intCast(n);
        out.send(to, bufs[i][0..lens[i]]);
    }
}

comptime {
    // The largest room, however busy, fits the packets it may take.
    const first = 9 + 6 + 1 + 4 * 11 + 8 + 8 + 3 + 8 + 2;
    const room = (protocol.max_packet - 11) * max_state_packets - first;
    std.debug.assert(max_ents * protocol.ent_size + sim.Room.max_fx * protocol.fx_size < room);
}

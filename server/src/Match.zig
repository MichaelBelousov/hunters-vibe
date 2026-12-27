//! One round between the players of one group. Each owns a world; a room only runs while someone is in it, and each player
//! hears only about the room they are in. Portals are joins between two worlds: each leads to exactly one other portal and
//! back. They are dead until someone switches one on, which then opens to the world of another player, a few rooms from
//! them. A join lasts as long as both worlds do.
const std = @import("std");
const sim = @import("sim");
const protocol = @import("protocol.zig");
const Stream = @import("Stream.zig");
const Prowler = @import("Prowler.zig");
const Records = @import("Records.zig");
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
/// Between switching a portal on and the earliest it can open, and how long one looks used.
const opening_ticks = 6 * rate;
const used_ticks = 150 * rate;
/// How often portals look for another world.
const seek_ticks = rate / 2;
/// How many doors from their prey hunters arrive, if possible and at the least.
const arrival_doors = 5;
const least_doors = 2;
/// Fits the largest room even if no two neighbouring tiles are alike.
const scratch_size = 48 * 1024;

pub const Config = struct {
    seed: u64 = 1,
    /// Known to every player, see `sim.Room.Options`.
    spray_seed: u32 = 0,
    /// Known to nobody. Decides what happens in rooms, while `seed` only decides what they look like.
    secret: u64 = 0,
    respawn_ticks: u32 = 3 * rate,
    reset_ticks: u32 = 25 * rate,
    /// How long nobody new gets into the world of someone who just started.
    grace_ticks: u32 = 60 * rate,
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
    /// Lifetime scores, if anyone keeps them.
    records: ?Records = null,

    pub fn init(gpa: std.mem.Allocator) !Tools {
        const builder: *RoomBuilder = try .create(gpa);
        errdefer builder.destroy(gpa);
        return .{ .gpa = gpa, .builder = builder, .scratch = try gpa.create([scratch_size]u8) };
    }

    pub fn deinit(t: *Tools) void {
        t.builder.destroy(t.gpa);
        t.gpa.destroy(t.scratch);
        if (t.records) |*r| r.close();
    }
};

/// Lines for whoever runs the server. Forgets what does not fit until it is read.
pub const Log = struct {
    buf: [4096]u8 = undefined,
    len: usize = 0,

    pub fn add(l: *Log, comptime fmt: []const u8, args: anytype) void {
        const line = std.fmt.bufPrint(l.buf[l.len..], fmt ++ "\n", args) catch return;
        l.len += line.len;
    }

    /// What was logged since the last time. Valid until the next line.
    pub fn take(l: *Log) []const u8 {
        defer l.len = 0;
        return l.buf[0..l.len];
    }
};

const Door = struct { land: u16, room: u16 };

pub const Portal = struct {
    room: u16,
    /// The other side.
    to: ?Door = null,
    /// Since someone switched it on, when it may open, and the life of whoever did.
    seeks_from: ?u64 = null,
    by: u32 = 0,
    /// How often someone went through, and until when that shows.
    tally: u16 = 0,
    used_until: u64 = 0,
};

/// A world somebody owns or owned.
pub const Land = struct {
    id: u16,
    owner: u8,
    world: World,
    rooms: []?*Room,
    /// Where someone appears in each room built so far who did not come through a door.
    hubs: []Vec2,
    portal_buf: [World.max_portals]Portal = undefined,
    portal_len: usize = 0,
    /// Nobody new gets in before.
    open_from: u64,
    powered: bool = false,
    prowler: Prowler,

    pub fn portals(l: *Land) []Portal {
        return l.portal_buf[0..l.portal_len];
    }

    pub fn portalIn(l: *Land, room: u16) ?*Portal {
        for (l.portals()) |*p| {
            if (p.room == room) return p;
        }
        return null;
    }

    fn joinsTo(l: *Land, other: u16) usize {
        var n: usize = 0;
        for (l.portals()) |p| n += @intFromBool(p.to != null and p.to.?.land == other);
        return n;
    }
};

/// A creature on its way through a door behind a player.
const Follower = struct { ent: Ent, land: u16, from: u16, room: u16, at: Vec2, due: u64 };
const max_followers = 8;
/// How close behind it has to be, and how many come at once.
const follow_distance = 220;
const follow_count = 2;
/// After how long in an empty room creatures are back where they live.
const regather_ticks = 5 * rate;
/// How long it takes one to come home after whoever it lost.
const return_ticks = rate;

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
    /// Whether they see where the owner of any other world they are in is.
    tracker: bool = false,
    /// What lifetime scores are kept under.
    record: ?Records.Id = null,
    /// Over all their lives on this server, or since joining if it does not know them.
    score: Records.Score = .{},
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
    m.tools.log.add("{s}", .{w.written()[2..]});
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
    s.tracker = false;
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
    l.* = .{ .id = id, .owner = m.idOf(s) - 1, .world = world, .rooms = rooms, .hubs = hubs, .open_from = m.now + m.cfg.grace_ticks, .prowler = .init(&world) };
    for (world.rooms) |*n| {
        if (n.kind != .portal or l.portal_len == l.portal_buf.len) continue;
        l.portal_buf[l.portal_len] = .{ .room = n.id };
        l.portal_len += 1;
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
    o.spray_seed = m.cfg.spray_seed;
    o.seed = sim.Rng.hash(m.cfg.secret, m.idOf(&m.seat[l.owner]), l.id, id);
    o.max_players = seats;
    r.* = try .init(gpa, o);
    l.rooms[id] = r;
    l.hubs[id] = m.tools.builder.hub;
    m.showState(l, id);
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
    if (r.players.len == 0 and r.empty_since > 0 and m.now > r.empty_since + regather_ticks) r.regather();
    if (r.enter(t, pos) == null) return false;
    s.land = l;
    s.room = id;
    m.recall(l, id);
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
    const peopled: Peopled = .{ .m = m, .l = l };
    if (peopled.has(id)) return;
    const r = l.rooms[id].?;
    if (l.prowler.room == id) l.prowler.withdraw(r);
    r.fx.len = 0;
    r.fired.len = 0;
    r.notices.len = 0;
    r.empty_since = m.now;
    m.sendHome(l, id, r);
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
    if (m.now % seek_ticks == 0) m.tendPortals();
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

/// Everyone in a room.
const Guests = struct {
    m: *Match,
    room: *Room,
    i: usize = 0,

    fn next(g: *Guests) ?*Seat {
        while (g.i < seats) {
            const s = &g.m.seat[g.i];
            g.i += 1;
            if (s.live and g.m.roomOf(s) == g.room) return s;
        }
        return null;
    }
};

fn guests(m: *Match, r: *Room) Guests {
    return .{ .m = m, .room = r };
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
    const here = n.kind == .gate;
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
        w.tag(World.Kind.gate);
        w.place(t.gate);
    }
    if (part) |k| {
        w.tag(World.Kind.security);
        w.place(t.parts[k]);
    }
    s.stream.send(w.written());
    m.shout(s, "SURVEY: VAULT{s}{s} MARKED", .{ if (here) "" else ", GATE", if (part == null) "" else ", KEYCARD" });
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
        m.followers[m.follower_len + n] = .{ .ent = e.*, .land = s.land.id, .from = s.room.?, .room = id, .at = at, .due = m.now + @as(u64, @intFromFloat(seconds * rate)) };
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
        const peopled: Peopled = .{ .m = m, .l = l };
        // Whoever it was after may have turned back or gone on.
        const id = if (peopled.has(f.room)) f.room else f.from;
        m.settleBeast(l, f.ent, f.from, id, if (id == f.room) f.at else f.ent.pos);
    }
}

/// Puts a creature that lived in, or was a guest of, one room in this one.
fn settleBeast(m: *Match, l: *Land, beast: Ent, from: u16, id: u16, at: Vec2) void {
    const r = m.openRoom(l, id) catch return;
    var e = beast;
    const c = &e.data.creature;
    const origin = c.origin orelse sim.entity.Origin{ .room = from, .home = c.home };
    c.origin = origin;
    r.receive(e, at, if (origin.room == id) origin.home else null);
    const peopled: Peopled = .{ .m = m, .l = l };
    if (!peopled.has(id)) r.rest(m.tools.gpa);
}

/// Brings back whoever just set off after a player who is here again.
fn recall(m: *Match, l: *Land, id: u16) void {
    var i = m.follower_len;
    while (i > 0) {
        i -= 1;
        const f = m.followers[i];
        if (f.land != l.id or f.from != id or f.room == id) continue;
        m.follower_len -= 1;
        m.followers[i] = m.followers[m.follower_len];
        m.settleBeast(l, f.ent, id, id, f.ent.pos);
    }
}

/// Has a creature come home through the door between two rooms, for someone to see. Returns false if it cannot.
fn sendAfter(m: *Match, l: *Land, from: u16, e: *const Ent, home: u16) bool {
    if (m.follower_len == max_followers) return false;
    const r = l.rooms[home] orelse return false;
    const n = &l.world.rooms[home];
    for (n.exits()) |exit| {
        if (exit.neighbor != from) continue;
        const door = RoomBuilder.doorTile(n, exit);
        const at = r.threshold(.init((sim.math.float(door.x) + 0.5) * sim.grid.tile, sim.math.float(door.y) * sim.grid.tile), e.half) orelse continue;
        m.followers[m.follower_len] = .{ .ent = e.*, .land = l.id, .from = home, .room = home, .at = at, .due = m.now + return_ticks };
        m.follower_len += 1;
        return true;
    }
    return false;
}

/// Sends creatures that followed someone in here home, now that nobody can see it.
fn sendHome(m: *Match, l: *Land, id: u16, r: *Room) void {
    const peopled: Peopled = .{ .m = m, .l = l };
    for (r.ents()) |*e| {
        if (e.kind != .creature or e.dead) continue;
        const origin = e.data.creature.origin orelse continue;
        if (peopled.has(origin.room)) {
            if (!m.sendAfter(l, id, e, origin.room)) continue;
        } else m.settleBeast(l, e.*, origin.room, origin.room, origin.home);
        e.dead = true;
    }
}

pub fn powerOn(m: *Match, l: *Land) void {
    if (l.powered) return;
    l.powered = true;
    for (0..l.rooms.len) |id| m.showState(l, @intCast(id));
    for (&m.seat) |*s| {
        if (!s.live or s.land != l) continue;
        const e = m.entOf(s) orelse continue;
        setPower(e, m.roomOf(s).?.playerOf(e).?, true);
    }
    if (m.ownerOf(l)) |o| m.shout(o, "GENERATOR RUNNING", .{});
}

/// A spent one was used not long ago, but the world on the other side is gone.
const PortalState = enum(u8) { off, searching, open, used, spent };

/// Makes the fixtures of a room look the way its world is.
fn showState(m: *const Match, l: *Land, id: u16) void {
    for ((l.rooms[id] orelse return).ents()) |*e| switch (e.kind) {
        .generator => e.sub = @intFromBool(l.powered),
        .portal => {
            const p = l.portalIn(id) orelse continue;
            const used = m.now < p.used_until;
            const state: PortalState = if (p.to != null) (if (used) .used else .open) else if (p.seeks_from != null) .searching else if (used) .spent else .off;
            e.sub = @backingInt(state);
            e.data = .{ .tally = p.tally };
        },
        else => {},
    };
}

/// Opens portals that were switched on, once there is somewhere for them to lead, and lets used ones cool down.
fn tendPortals(m: *Match) void {
    for (m.lands.items) |l| for (l.portals()) |*p| {
        if (p.used_until != 0 and m.now >= p.used_until) {
            p.used_until = 0;
            m.showState(l, p.room);
        }
        const from = p.seeks_from orelse continue;
        if (m.now < from or p.to != null) continue;
        const way = m.findWay(l, p, false) orelse continue;
        m.link(l, p, way.land, way.portal);
    };
}

const Way = struct { land: *Land, portal: *Portal };

/// A portal in the world of another player who has the fewest hunters after them. Anyone who only just started is left alone,
/// unless `forced`.
fn findWay(m: *Match, from: *Land, p: *const Portal, forced: bool) ?Way {
    const by = m.seatOfId(p.by);
    const keys = if (by) |s| if (m.entOf(s)) |e| m.roomOf(s).?.playerOf(e).?.abilities else 0 else 0;
    var best: ?Way = null;
    var least: usize = std.math.maxInt(usize);
    for (m.lands.items) |l| {
        const o = m.ownerOf(l) orelse continue;
        if (l == from or o == by or o.room == null or (!forced and m.now < l.open_from)) continue;
        const strain = 100 * m.huntersIn(l) + 10 * from.joinsTo(l.id) + 5 * @as(usize, @intFromBool(o.land != l));
        // Of equals, not always the first.
        const cost = strain * 1024 + @as(usize, @intCast(sim.Rng.hash(m.cfg.secret, @intCast(m.now), l.id, 0) % 1024));
        if (cost >= least) continue;
        const portal = arrival(l, if (o.land == l) o.room.? else 0, keys) orelse continue;
        least = cost;
        best = .{ .land = l, .portal = portal };
    }
    return best;
}

/// The free portal nearest to the right distance from someone's room, from which there is a way to them.
fn arrival(l: *Land, prey: u16, keys: u32) ?*Portal {
    var away: [World.max_draft]u16 = undefined;
    World.hops(l.world.rooms, prey, keys, &away);
    var best: ?*Portal = null;
    var least: u16 = std.math.maxInt(u16);
    for (l.portals()) |*p| {
        const n = away[p.room];
        if (p.to != null or n == World.unreached or n < least_doors) continue;
        const off = @max(n, arrival_doors) - @min(n, arrival_doors);
        if (off >= least) continue;
        least = off;
        best = p;
    }
    return best;
}

/// How many players are in a world that is not theirs.
fn huntersIn(m: *const Match, l: *const Land) usize {
    var n: usize = 0;
    for (&m.seat) |*s| n += @intFromBool(s.live and s.room != null and s.land == l and s.home != l.id);
    return n;
}

fn seatOfId(m: *Match, life: u32) ?*Seat {
    for (&m.seat) |*s| {
        if (s.live and s.room != null and s.life == life) return s;
    }
    return null;
}

fn link(m: *Match, a: *Land, pa: *Portal, b: *Land, pb: *Portal) void {
    pa.to = .{ .land = b.id, .room = pb.room };
    pb.to = .{ .land = a.id, .room = pa.room };
    for ([_]*Land{ a, b }, [_]*Portal{ pa, pb }) |l, p| {
        if (p.seeks_from != null) if (m.seatOfId(p.by)) |s| {
            if (!s.tracker) m.shout(s, "TRACKER ONLINE", .{});
            s.tracker = true;
        };
        p.seeks_from = null;
        m.showState(l, p.room);
    }
}

/// Opens the portal in a player's room at once, to another player's world or else to a new one that nobody owns.
/// Returns false if there is no portal here. Only for debugging and tests.
pub fn forcePortal(m: *Match, s: *Seat) !bool {
    const l = s.land;
    const p = l.portalIn(s.room orelse return false) orelse return false;
    if (p.to != null) return true;
    p.by = s.life;
    p.seeks_from = m.now;
    const way: Way = m.findWay(l, p, true) orelse way: {
        const new = try m.addLand(s);
        break :way .{ .land = new, .portal = &new.portals()[0] };
    };
    m.link(l, p, way.land, way.portal);
    return true;
}

/// Switches the portal in a player's room on, or takes them through. Returns whether they went through.
fn usePortal(m: *Match, s: *Seat) bool {
    const from = s.land;
    const p = from.portalIn(s.room.?) orelse return false;
    const to = p.to orelse {
        if (p.seeks_from != null) return false;
        p.seeks_from = m.now + opening_ticks;
        p.by = s.life;
        m.showState(from, p.room);
        return false;
    };
    const dest = m.landById(to.land).?;
    const before = m.roomOf(s).?;
    const pos = m.entOf(s).?.pos;
    if (!m.place(s, dest, to.room, null)) return false;
    if (before.players.len > 0) before.emit(.teleport, pos, .zero, 0);
    for ([_]*Land{ from, dest }, [_]*Portal{ p, dest.portalIn(to.room).? }) |l, side| {
        side.tally +|= 1;
        side.used_until = m.now + used_ticks;
        m.showState(l, side.room);
    }
    const e = m.entOf(s).?;
    e.invuln = 3;
    m.roomOf(s).?.emit(.teleport, e.pos, .zero, 0);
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
        for (l.portals()) |p| {
            const to = p.to orelse continue;
            const other = m.landById(to.land) orelse continue;
            other.portalIn(to.room).?.to = null;
            m.showState(other, to.room);
        }
        _ = m.lands.orderedRemove(i);
        m.destroyLand(l);
    }
}

/// Whether some traveller could reach this world through portals.
fn isWayHome(m: *Match, l: *Land) bool {
    const max_walk = 64;
    var queue: [max_walk]*Land = undefined;
    queue[0] = l;
    var len: usize = 1;
    var head: usize = 0;
    while (head < len) : (head += 1) {
        const at = queue[head];
        for (&m.seat) |*s| {
            if (s.live and s.room != null and s.land == at and s.home != at.id) return true;
        }
        for (at.portals()) |p| {
            const next = m.landById((p.to orelse continue).land) orelse continue;
            if (std.mem.findScalar(*Land, queue[0..len], next) != null) continue;
            // Better to keep a world too long than to lose one someone needs.
            if (len == max_walk) return true;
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
        .unoxcyte_died => l.prowler.dead = true,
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
    m.tools.log.add("{s} DIED", .{s.name()});
    m.score(s, .{ .deaths = 1 });
    if (m.seatOfLife(killer)) |k| if (k != s) m.score(k, .{ .kills = 1 });
    m.vacate(s);
    s.respawn_in = @max(1, m.cfg.respawn_ticks);
    m.roster_dirty = true;
}

fn score(m: *Match, s: *Seat, what: Records.Score) void {
    s.score.kills += what.kills;
    s.score.deaths += what.deaths;
    const r = if (m.tools.records) |*r| r else return;
    r.add(&(s.record orelse return), s.name(), what) catch m.tools.log.add("CANNOT KEEP SCORES: {s}", .{r.failure()});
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
    m.tools.log.add("{s} WINS THE ROUND", .{s.name()});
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
    if (bytes[0] != conjure and bytes[0] != hatch) {
        if (sim.Command.decode(bytes)) |c| r.run(e, c);
    } else if (!m.cfg.cheats) {
        m.shout(s, "CHEATS ARE OFF ON THIS SERVER", .{});
    } else if (bytes[0] == hatch) {
        if (bytes[1] >= sim.defs.count(sim.defs.Species) or e.dead) return;
        const species: sim.defs.Species = @fromBackingInt(@intCast(bytes[1]));
        if (species != .unoxcyte) return r.hatch(e, species);
        // A world only has the one.
        const p = &s.land.prowler;
        if (!p.summon(s.land.rooms[p.room], r, s.room.?, e.pos)) m.shout(s, "NO ROOM FOR IT HERE, OR IT IS DEAD IN THIS WORLD", .{});
    } else if (sim.command.isItem(bytes[1], bytes[2]) and !e.dead) {
        r.conjure(e, @fromBackingInt(@intCast(bytes[1])), bytes[2]);
    }
}

/// The command that asks for an item out of nowhere, by kind and sub id.
const conjure = 6;
const hatch = 7;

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
        if (due(m.now, radar_hz)) {
            var all = m.guests(r);
            while (all.next()) |s| m.sweep(s, r);
        }
        if (due(m.now, if (m.isLively(r)) lively_hz else quiet_hz)) {
            var all = m.guests(r);
            while (all.next()) |s| m.sendState(r, s, addresses[m.idOf(s) - 1], out);
            r.fx.len = 0;
            r.fired.len = 0;
            r.volley = @truncate(m.now);
        }
        var all = m.guests(r);
        while (all.next()) |s| {
            const p = r.playerOf(m.entOf(s) orelse continue).?;
            if (!p.bag_changed) continue;
            p.bag_changed = false;
            var w = m.message(.bag);
            w.bag(p);
            s.stream.send(w.written());
        }
    }
}

/// Where a player is in a world, or the portal by which they must have left it.
fn whereabouts(m: *Match, l: *Land, s: *Seat) ?Vec2 {
    const e = m.entOf(s) orelse return null;
    const rooms = l.world.rooms;
    if (s.land == l) return Prowler.worldPos(&rooms[s.room.?], e.pos);
    for (l.portals()) |p| {
        if (p.to != null and p.to.?.land == s.land.id) return .init(sim.math.float(rooms[p.room].x) + 0.5, sim.math.float(rooms[p.room].y) + 0.5);
    }
    return null;
}

/// Tells whoever hunts or holds a radar what it finds, if that changed.
fn sweep(m: *Match, s: *Seat, r: *Room) void {
    const e = m.entOf(s) orelse return;
    const l = s.land;
    const rooms = l.world.rooms;
    var w = m.message(.radar);
    const count = w.reserve();
    const prey = if (s.tracker and l.id != s.home) m.ownerOf(l) else null;
    if (prey) |o| if (m.whereabouts(l, o)) |at| {
        w.blip(m.idOf(o), at);
        count.* += 1;
    };
    if (r.playerOf(e).?.bag.holds(.radar)) {
        const p = &l.prowler;
        if (!p.dead and Prowler.within(rooms, s.room.?, p.room, radar_doors)) {
            w.blip(0, p.position(rooms, l.rooms[p.room]));
            count.* += 1;
        }
        for (&m.seat) |*o| {
            if (o == s or o == prey or !o.live or o.room == null or o.land != l) continue;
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
    var all = m.guests(r);
    while (all.next()) |s| {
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
        w.int(u32, std.math.lossyCast(u32, s.score.kills));
        w.int(u32, std.math.lossyCast(u32, s.score.deaths));
    }
    if (std.mem.eql(u8, w.written(), m.roster[0..m.roster_len])) return;
    @memcpy(m.roster[0..w.len], w.written());
    m.roster_len = w.len;
    m.sendAll(w.written());
}

/// Whether anything in the room changes that its players could not work out from their own input.
fn isLively(m: *Match, r: *Room) bool {
    var players: usize = 0;
    var all = m.guests(r);
    while (all.next()) |s| {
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

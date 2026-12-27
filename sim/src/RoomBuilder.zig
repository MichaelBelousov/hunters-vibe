//! Fills in a room's tiles. Every cell gets a main floor joining its side doors and storeys above it: decks in bases,
//! rock shelves or a mound in caves. Hills or ladders, depending on the biome, join each storey to the one below, and
//! ladders run through every hatch. The result is checked with reach.zig, retrying with fewer hazards when a door gets cut
//! off. One builder holds all the memory this takes and can be used for any number of rooms, one after the other.
const std = @import("std");
const grid = @import("grid.zig");
const math = @import("math.zig");
const noise = @import("noise.zig");
const Noise = noise.Noise;
const defs = @import("defs.zig");
const reach = @import("reach.zig");
const World = @import("World.zig");
const Field = @import("Field.zig");
const CellSim = @import("CellSim.zig");
const Trail = @import("Trail.zig");
const Room = @import("Room.zig");
const Rng = @import("Rng.zig");
const Bag = @import("Bag.zig");
const Gate = @import("body.zig").Gate;
const Ability = @import("body.zig").Ability;
const Vec2 = @import("Vec2.zig").Vec2;
const Mat = grid.Mat;
const Fluid = grid.Fluid;
const Node = World.Node;
const Exit = World.Exit;

const RoomBuilder = @This();

pub const cell_w = 64;
pub const cell_h = 36;
pub const door_h = 5;
pub const max_tiles = World.max_cells * cell_w * cell_h;
const floor_row = 27;
const shaft_l = 29;
const shaft_r = 34;
const hub_x = 32;
const attempts = 12;
/// How many of them get any pits, pools or lava, fewer each time.
const risky = 5;
/// Clear of the shaft in the middle.
const portal_x = 17;
/// Surface row of a storey for each column of a cell, or -1 where it is missing.
const Storey = [cell_w]i32;
const missing: Storey = @splat(-1);
const Ladder = struct { x: i32, y0: i32, y1: i32 };
const Spot = struct { x: i32, y: i32 };
const max_ends = 24;
const Hill = struct { x0: i32, x1: i32 };

fn List(comptime T: type, comptime capacity: usize) type {
    return struct {
        buf: [capacity]T = undefined,
        len: usize = 0,

        fn add(l: *@This(), v: T) void {
            l.buf[l.len] = v;
            l.len += 1;
        }

        fn slice(l: *const @This()) []const T {
            return l.buf[0..l.len];
        }
    };
}

world: *const World,
node: *const Node,
rng: Rng,
/// Its slices are the parts of `whole` that the room at hand needs.
f: Field,
whole: Field,
hazard: f32,
hub: Vec2,
/// Whether predators here have not eaten.
hungry: bool,
path: std.StaticBitSet(max_tiles),
hits: std.StaticBitSet(max_tiles),
/// One for solid and zero for open, before and after a round of smoothing.
solid: [2][max_tiles]u8,
ladders: List(Ladder, 64),
landings: List(Spot, 16),
hills: List(Hill, 16),
spawns: List(Room.Spawn, 192),
gates: List(Gate, 3 * World.max_exits),
locks: List(Vec2, Room.max_locks),
ground: List(Spot, max_tiles),
air: List(Spot, max_tiles),
water: List(Spot, max_tiles),
flood: reach.Flood(max_tiles),
steps: [max_tiles]u16,
queue: [max_tiles]u16,
/// Ends of long ways that lead nowhere, longest first.
ends: List(Spot, max_ends),
/// On top of the cliff, if there is one.
perch: ?Spot,

pub fn create(gpa: std.mem.Allocator) !*RoomBuilder {
    const b = try gpa.create(RoomBuilder);
    errdefer gpa.destroy(b);
    const empty = try gpa.alloc(grid.Cell, max_tiles);
    defer gpa.free(empty);
    @memset(empty, .{});
    b.whole = try .init(gpa, max_tiles / cell_h, cell_h, empty);
    return b;
}

pub fn destroy(b: *RoomBuilder, gpa: std.mem.Allocator) void {
    b.whole.deinit(gpa);
    gpa.destroy(b);
}

/// What it takes to make the room. Borrows from the builder until the next build.
pub fn options(b: *const RoomBuilder) Room.Options {
    return .{
        .w = @intCast(b.f.w),
        .h = @intCast(b.f.h),
        .cells = b.f.cells,
        .gates = b.gates.slice(),
        .spawns = b.spawns.slice(),
        .locks = b.locks.slice(),
        .ring = b.node.ring,
        .hungry = b.hungry,
        .living = b.alive(),
        .seed = Rng.hash(b.world.seed, b.node.id, 77, 0),
    };
}

pub fn build(b: *RoomBuilder, world: *const World, node: *const Node) void {
    b.world = world;
    b.node = node;
    b.hungry = false;
    for (0..attempts) |i| {
        b.start(i);
        b.run();
        if (i == attempts - 1 or (b.doorsConnected() and (!b.alive() or b.oozeConnected()))) break;
    }
    b.blend();
    b.populate();
    for (node.exits()) |e| {
        if (e.secret) setPlug(&b.f, node, e, .dirt);
    }
    b.f.settle(b.f.changed().len);
}

fn start(b: *RoomBuilder, attempt: usize) void {
    const w: u16 = @as(u16, b.node.cw) * cell_w;
    const h: u16 = @as(u16, b.node.ch) * cell_h;
    const n = @as(usize, w) * h;
    b.f = .{ .w = w, .h = h, .cells = b.whole.cells[0..n], .wear = b.whole.wear[0..n], .dirty = b.whole.dirty[0..n], .is_dirty = b.whole.is_dirty[0..n] };
    @memset(b.f.cells, .{});
    @memset(b.f.wear, 0);
    @memset(b.f.is_dirty, false);
    b.rng = .init(Rng.hash(b.world.seed, b.node.x, b.node.y, @intCast(attempt)));
    b.hazard = 1 - math.float(@min(attempt, risky)) / risky;
    b.hub = tilePos(hub_x, floor_row - 1);
    b.path = .empty;
    b.ladders.len = 0;
    b.landings.len = 0;
    b.hills.len = 0;
    b.spawns.len = 0;
    b.gates.len = 0;
    b.locks.len = 0;
    b.ends.len = 0;
    b.perch = null;
}

/// Where the feet of something standing on a tile go.
fn tilePos(x: i32, y: i32) Vec2 {
    return .init((math.float(x) + 0.5) * grid.tile, math.float(y + 1) * grid.tile);
}

const Tile = struct { x: i32, y: i32 };

/// Tile just inside the room where a body stands when using this exit.
pub fn doorTile(node: *const Node, e: Exit) Tile {
    const ox = (e.cell.x - node.x) * cell_w;
    const oy = (e.cell.y - node.y) * cell_h;
    return switch (e.side) {
        .left => .{ .x = ox + 1, .y = oy + floor_row - 1 },
        .right => .{ .x = ox + cell_w - 3, .y = oy + floor_row - 1 },
        .up => .{ .x = ox + shaft_l + 1, .y = oy + 2 },
        .down => .{ .x = ox + shaft_l + 1, .y = oy + cell_h - 2 },
    };
}

/// Fills or clears the breakable wall that hides a secret side door.
pub fn setPlug(f: *Field, node: *const Node, e: Exit, m: Mat) void {
    const door = doorTile(node, e);
    var y = door.y - door_h + 1;
    while (y <= door.y) : (y += 1) for ([_]i32{ 0, 1 }) |x| {
        f.setMat(if (e.side == .left) x else f.w - 1 - x, y, m);
    };
}

/// Whether something oozing gets from any door to any other.
fn oozeConnected(b: *RoomBuilder) bool {
    var trail: Trail = .{ .dist = b.steps[0..b.f.cells.len] };
    for (b.node.exits(), 0..) |e, i| {
        const door = doorTile(b.node, e);
        const at = Trail.nearestRoomy(&b.f, Trail.middle(.{ .x = door.x, .y = door.y - 1 }), 3) orelse return false;
        if (i == 0) trail.update(&b.f, .ooze, 1, Trail.middle(at), 0) else if (trail.distance(&b.f, at) == null) return false;
    }
    return true;
}

/// Whether every door can be walked to from every other, by way of the hub.
pub fn doorsConnected(b: *RoomBuilder) bool {
    b.flood.survey(b.f.view());
    var goals: [World.max_exits + 1]u16 = undefined;
    const exits = b.node.exits();
    goals[0] = b.f.index(grid.truncTile(b.hub.x), grid.truncTile(b.hub.y) - 1);
    for (exits, goals[1..][0..exits.len]) |e, *g| {
        const t = doorTile(b.node, e);
        g.* = b.f.index(t.x, t.y);
    }
    for (exits, 0..) |from, i| {
        const s = doorTile(b.node, from);
        // From the first door on, everything else is known to be within reach.
        if (!b.flood.connects(s.x, s.y, if (i == 0) goals[0 .. exits.len + 1] else goals[1..2])) return false;
    }
    return true;
}

fn built(b: *const RoomBuilder) bool {
    return b.node.theme == .base;
}

fn alive(b: *const RoomBuilder) bool {
    return b.node.theme == .unox_vein;
}

/// Biomes whose shelves are reached over hills instead of by ladder.
fn hilly(b: *const RoomBuilder) bool {
    return switch (b.node.theme) {
        .cavern, .fungal, .ice, .unox_vein => true,
        else => false,
    };
}

fn run(b: *RoomBuilder) void {
    if (b.built()) b.carveBase() else if (b.alive()) b.carveVeins() else b.carveCavern();
    b.border();
    for (0..b.node.ch) |cy| for (0..b.node.cw) |cx| {
        if (b.node.cliff != .none and cy == 0 and cx == b.node.cliff_x) b.cliff(@intCast(cx)) else b.storeys(@intCast(cx), @intCast(cy));
    };
    if (b.node.kind != .normal) b.chamber() else b.decorate();
    b.stampLadders();
    b.settleFluids();
    b.placeGates();
}

fn joined(b: *const RoomBuilder, cx: i32, cy: i32, s: World.Side) bool {
    const n = (World.Pos{ .x = cx, .y = cy }).step(s);
    if (n.x >= 0 and n.y >= 0 and n.x < b.node.cw and n.y < b.node.ch) return true;
    for (b.node.exits()) |e| {
        if (e.side == s and e.cell.x - b.node.x == cx and e.cell.y - b.node.y == cy) return true;
    }
    return false;
}

fn fill(b: *RoomBuilder, x0: i32, y0: i32, x1: i32, y1: i32, m: Mat) void {
    var y = y0;
    while (y <= y1) : (y += 1) {
        var x = x0;
        while (x <= x1) : (x += 1) {
            b.f.setMat(x, y, m);
            if (m == .empty) b.f.setFluid(x, y, .none, 0);
        }
    }
}

/// Keeps pits and tanks out of the way of whoever walks here.
fn keepClear(b: *RoomBuilder, x: i32, y: i32) void {
    const i = y * b.f.w + x;
    if (i >= 0 and i < b.f.cells.len) b.path.set(@intCast(i));
}

fn isPath(b: *const RoomBuilder, x: i32, y: i32) bool {
    const i = y * b.f.w + x;
    return i >= 0 and i < b.f.cells.len and b.path.isSet(@intCast(i));
}

fn border(b: *RoomBuilder) void {
    b.fill(0, 0, b.f.w - 1, 0, .bedrock);
    b.fill(0, b.f.h - 1, b.f.w - 1, b.f.h - 1, .bedrock);
    b.fill(0, 0, 0, b.f.h - 1, .bedrock);
    b.fill(b.f.w - 1, 0, b.f.w - 1, b.f.h - 1, .bedrock);
}

fn onRim(b: *const RoomBuilder, x: usize, y: usize) bool {
    return x < 3 or y < 3 or x >= b.f.w - 3 or y >= b.f.h - 4;
}

fn carveCavern(b: *RoomBuilder) void {
    const w: usize = @intCast(b.f.w);
    const h: usize = @intCast(b.f.h);
    var rough: noise.Fractal(3) = .init(b.rng.next());
    var now = &b.solid[0];
    var next = &b.solid[1];
    for (0..h) |y| for (0..w) |x| {
        const rock = b.onRim(x, y) or rough.at(math.float(x) / 11, math.float(y) / 7) > 0.5 + 0.06 * (b.rng.float() - 0.5);
        now[y * w + x] = @intFromBool(rock);
    };
    for (0..3) |_| {
        @memcpy(next[0 .. w * h], now[0 .. w * h]);
        for (1..h - 1) |y| {
            var x: usize = 1;
            while (x + batch < w) : (x += batch) next[y * w + x ..][0..batch].* = smooth(batch, now, y * w + x, w);
            while (x < w - 1) : (x += 1) next[y * w + x ..][0..1].* = smooth(1, now, y * w + x, w);
        }
        std.mem.swap(*[max_tiles]u8, &now, &next);
    }
    for (b.f.cells, now[0 .. w * h]) |*c, rock| c.mat = if (rock != 0) .rock else .empty;
}

const batch = 32;

/// A tile sides with most of its eight neighbours, and stays as it is when they are split.
fn smooth(comptime n: usize, tiles: *const [max_tiles]u8, i: usize, w: usize) [n]u8 {
    const V = @Vector(n, u8);
    var sum: V = @splat(0);
    for ([_]usize{ i - w - 1, i - w, i - w + 1, i - 1, i + 1, i + w - 1, i + w, i + w + 1 }) |k| sum += @as(V, tiles[k..][0..n].*);
    const here: V = tiles[i..][0..n].*;
    // Doubling leaves room for the tile's own say to break a tie.
    return @intFromBool(sum + sum + here > @as(V, @splat(8)));
}

/// Winding tubes of even width, following the contour lines of a noise field.
fn carveVeins(b: *RoomBuilder) void {
    const seed = b.rng.next();
    var here: Noise = .init(seed);
    var right: Noise = .init(seed);
    var below: Noise = .init(seed);
    var width: Noise = .init(seed +% 1);
    const w: usize = @intCast(b.f.w);
    for (b.f.cells, 0..) |*c, i| {
        const x = math.float(i % w);
        const y = math.float(i / w);
        const a = here.at(x / 15, y / 10);
        const dx = right.at((x + 1) / 15, y / 10) - a;
        const dy = below.at(x / 15, (y + 1) / 10) - a;
        const wide = 2.3 + 1.4 * width.at(x / 9, y / 9);
        const tube = @abs(a - 0.5) < wide * @max(0.012, @sqrt(dx * dx + dy * dy));
        c.mat = if (b.onRim(i % w, i / w) or !tube) .rock else .empty;
    }
}

fn carveBase(b: *RoomBuilder) void {
    b.fill(0, 0, b.f.w - 1, b.f.h - 1, .hull);
    for (0..b.node.ch) |cy| for (0..b.node.cw) |cx| {
        const ox = @as(i32, @intCast(cx)) * cell_w;
        const oy = @as(i32, @intCast(cy)) * cell_h;
        b.fill(ox + 2, oy + 4, ox + cell_w - 3, oy + floor_row - 1, .empty);
        if (cx + 1 < b.node.cw and b.rng.chance(0.65)) b.fill(ox + cell_w - 2, oy + 4, ox + cell_w + 1, oy + floor_row - 1, .empty);
    };
}

/// The storeys of a cell from the top down. The main floor comes last.
const Levels = struct {
    decks: [2]Storey = undefined,
    len: usize = 0,
    floor: Storey = missing,

    fn at(l: *Levels, i: usize) *Storey {
        return if (i < l.len) &l.decks[i] else &l.floor;
    }

    fn add(l: *Levels, s: Storey) void {
        l.decks[l.len] = s;
        l.len += 1;
    }

    /// The first storey from `i` on that a ladder at `x` can stand on.
    fn under(l: *Levels, i: usize, x: usize) ?*Storey {
        for (i..l.len + 1) |k| {
            if (l.at(k)[x] >= 0 and l.at(k)[x + 1] >= 0) return l.at(k);
        }
        return null;
    }
};

fn storeys(b: *RoomBuilder, cx: i32, cy: i32) void {
    const ox = cx * cell_w;
    const oy = cy * cell_h;
    const left = b.joined(cx, cy, .left);
    const right = b.joined(cx, cy, .right);
    const up = b.joined(cx, cy, .up);
    const down = b.joined(cx, cy, .down);
    const normal = b.node.kind == .normal;
    const mounded = normal and !b.built() and up and b.rng.chance(0.25);
    const decks: usize = if (!normal or mounded)
        0
    else if (!b.built() and b.rng.chance(if (up) 0.15 else 0.4))
        0
    else
        @intCast(b.rng.between(1, 3));

    var l: Levels = .{};
    const floor = &l.floor;
    if (mounded) {
        b.mound(ox, oy, if (left) 0 else 12, if (right) cell_w - 1 else cell_w - 13, floor);
    } else {
        if (left or decks > 0) b.corridor(ox, oy, if (left) 0 else 10, hub_x, floor, decks > 0, false);
        if (right or decks > 0) b.corridor(ox, oy, hub_x, if (right) cell_w - 1 else cell_w - 11, floor, decks > 0, false);
        b.corridor(ox, oy, hub_x - 6, hub_x + 6, floor, false, true);
        if (b.built()) @memset(floor[2 .. cell_w - 2], floor_row);
    }

    if (b.hilly() and decks > 0) b.terraces(ox, oy, &l, decks, up) else for (0..decks) |i| {
        const row: i32 = if (decks == 1) (if (b.built()) 15 else 13) else @as(i32, if (b.built()) 11 else 8) + 8 * @as(i32, @intCast(i));
        l.add(b.deck(ox, oy, row));
    }

    if (cx == 0 and cy == 0) b.hub = tilePos(hub_x, @min(floor[hub_x], floor[hub_x + 1]) - 1);
    var from: i32 = hub_x - 1;
    if (!b.hilly()) for (0..decks) |i| {
        from = b.descend(ox, oy, &l, i, from);
        if (b.built() and b.rng.chance(0.4)) _ = b.descend(ox, oy, &l, i, from);
    };
    if (up) {
        const under = l.under(0, hub_x - 1).?;
        const land = @min(under[hub_x - 1], under[hub_x]);
        b.shaft(ox, oy, 0, land - 1);
        b.ladders.add(.{ .x = ox + hub_x - 1, .y0 = oy, .y1 = oy + land - 1 });
    }
    if (down) {
        b.hatch(ox, oy, @min(floor[hub_x - 1], floor[hub_x]));
        if (cy + 1 < b.node.ch and normal and !mounded and b.rng.chance(0.7)) b.atrium(ox, oy, floor);
    }
    if (b.built() and normal) b.partitions(ox, oy, &l);
}

/// Rows of the main floor's level that a player gets up with one means of getting about, and with a jetpack only.
const leap_rows = 10;
const flight_rows = 19;

/// A hall with a cliff on one side that leans out over whoever stands below. What lies on top is in sight from there.
fn cliff(b: *RoomBuilder, cx: i32) void {
    const ox = cx * cell_w;
    const flip = b.rng.chance(0.5);
    const top: i32 = floor_row - @as(i32, if (b.node.cliff == .flight) flight_rows else leap_rows);
    const roof = @max(3, top - 7);
    const rock: Mat = if (b.built()) .hull else .rock;
    b.fill(ox, 2, ox + cell_w - 1, floor_row + 1, rock);
    var rough: Noise = .init(b.rng.next());
    const lip = b.rng.between(41, 45);
    var x: i32 = 4;
    while (x <= cell_w - 5) : (x += 1) {
        const under = if (b.built()) roof else roof + math.int(rough.at(math.float(x) / 6, 0) * 3);
        b.fill(ox + mirror(x, flip), under, ox + mirror(x, flip), if (x < lip) floor_row - 1 else top - 1, .empty);
    }
    // No row sticks out further than the one above, so there is nothing to stand on.
    var face = lip;
    var y = top + 2;
    while (y < floor_row) : (y += 1) {
        if (face < lip + 6 and b.rng.chance(0.45)) face += 1;
        b.fill(ox + @min(mirror(lip, flip), mirror(face, flip)), y, ox + @max(mirror(lip, flip), mirror(face, flip)), y, .empty);
    }
    for ([_]World.Side{ .left, .right }) |s| {
        const beyond = (s == .right) != flip;
        if (!b.joined(cx, 0, s)) continue;
        const from: i32 = if (beyond) lip else 0;
        const to: i32 = if (beyond) cell_w - 1 else 4;
        b.fill(ox + @min(mirror(from, flip), mirror(to, flip)), floor_row - door_h, ox + @max(mirror(from, flip), mirror(to, flip)), floor_row - 1, .empty);
        const edge: i32 = if (s == .left) 0 else cell_w - 1;
        b.f.setMat(ox + edge, floor_row, .bedrock);
    }
    y = 2;
    while (y <= floor_row) : (y += 1) {
        x = 0;
        while (x < cell_w) : (x += 1) b.keepClear(ox + x, y);
    }
    if (cx == 0) b.hub = tilePos(hub_x, floor_row - 1);
    if (b.joined(cx, 0, .down)) b.hatch(ox, 0, floor_row);
    b.perch = .{ .x = ox + mirror(54, flip), .y = top - 1 };
}

/// Opens the slab between two stacked cells, leaving the upper floor as a bridge.
fn atrium(b: *RoomBuilder, ox: i32, oy: i32, floor: *const Storey) void {
    const from = b.rng.between(6, 14);
    const to = cell_w - 1 - b.rng.between(6, 14);
    var edge: Noise = .init(b.rng.next());
    var x = from;
    while (x <= to) : (x += 1) {
        const rough = if (b.built()) 0 else math.int(edge.at(math.float(x) / 5, 0) * 3);
        const row = floor[@intCast(x)];
        b.fill(ox + x, oy + (if (row < 0) floor_row else row) + 2 + rough, ox + x, oy + cell_h + 5 - rough, .empty);
    }
}

/// Joins storey i to whatever lies under it, as far as possible from where the player came down.
fn descend(b: *RoomBuilder, ox: i32, oy: i32, l: *Levels, i: usize, from: i32) i32 {
    const Landing = struct { x: i32, y: i32 };
    const level = l.at(i);
    var spots: List(Landing, cell_w) = .{};
    var distant: List(Landing, cell_w) = .{};
    var furthest: ?Landing = null;
    for (4..cell_w - 6) |c| {
        const x: i32 = @intCast(c);
        if (@abs(x - hub_x + 1) < 6 or std.mem.min(i32, level[c - 1 ..][0..4]) < 0) continue;
        const next = l.under(i + 1, c) orelse continue;
        const spot: Landing = .{ .x = x, .y = @max(next[c], next[c + 1]) };
        spots.add(spot);
        if (@abs(x - from) >= 14) distant.add(spot);
        if (furthest == null or @abs(x - from) > @abs(furthest.?.x - from)) furthest = spot;
    }
    const at = if (distant.len > 0) b.rng.pick(Landing, distant.slice()) else furthest orelse return from;
    const top = @min(level[@intCast(at.x)], level[@intCast(at.x + 1)]);
    var y = top;
    while (y < at.y) : (y += 1) {
        var x = at.x - 1;
        while (x <= at.x + 2) : (x += 1) {
            if (y > top + 2) b.fill(ox + x, oy + y, ox + x, oy + y, .empty);
            b.keepClear(ox + x, oy + y);
        }
    }
    b.ladders.add(.{ .x = ox + at.x, .y0 = oy + top, .y1 = oy + at.y - 1 });
    return at.x;
}

/// A storey over all or one side of the cell. It either carries the whole upper door or stays clear of it.
fn deck(b: *RoomBuilder, ox: i32, oy: i32, row: i32) Storey {
    var from: i32 = if (ox > 0 and b.f.open(ox, oy + row - 2)) 0 else 2;
    var to: i32 = if (ox + cell_w < b.f.w and b.f.open(ox + cell_w - 1, oy + row - 2)) cell_w - 1 else cell_w - 3;
    if (!b.built()) {
        from = @max(from, 4);
        to = @min(to, cell_w - 5);
    }
    switch (b.rng.between(0, 5)) {
        1, 2 => to = if (b.rng.chance(0.5)) b.rng.between(16, 26) else b.rng.between(38, 50),
        3, 4 => from = if (b.rng.chance(0.5)) b.rng.between(37, 47) else b.rng.between(13, 25),
        else => {},
    }
    return b.shelf(ox, oy, row, from, to);
}

fn shelf(b: *RoomBuilder, ox: i32, oy: i32, row: i32, from: i32, to: i32) Storey {
    var rows = missing;
    const seed = b.rng.next();
    var top: Noise = .init(seed);
    var bottom: Noise = .init(seed);
    var x = from;
    while (x <= to) : (x += 1) {
        const y = if (b.built()) row else row + math.round((top.at(math.float(x) / 9, 0) - 0.5) * 2);
        const thick = if (b.built()) 2 else 2 + math.int(bottom.at(math.float(x) / 4, 9) * 2);
        rows[@intCast(x)] = y;
        b.fill(ox + x, oy + @max(3, y - 5), ox + x, oy + y - 1, .empty);
        b.fill(ox + x, oy + y, ox + x, oy + y + thick - 1, if (b.built()) .hull else .rock);
        for (0..4) |k| b.keepClear(ox + x, oy + y - @as(i32, @intCast(k)));
    }
    return rows;
}

/// Shelves growing from alternate sides, each reached by a jump from a hill that rises just past its open edge.
fn terraces(b: *RoomBuilder, ox: i32, oy: i32, l: *Levels, decks: usize, up: bool) void {
    const flip = b.rng.chance(0.5);
    const edge = if (decks == 1 and !up) b.rng.between(20, 44) else b.rng.between(36, if (decks == 1) 44 else 41);
    l.add(b.grow(ox, oy, if (decks == 1) 13 else 8, mirror(4, flip), mirror(edge, flip)));
    if (decks == 1) return b.hill(ox, oy, &l.decks[0], &l.floor, mirror(edge, flip), mirror(edge + 4, flip));
    const inner = b.rng.between(15, 23);
    l.add(b.grow(ox, oy, 16, mirror(inner, flip), mirror(cell_w - 5, flip)));
    b.hill(ox, oy, &l.decks[0], &l.decks[1], mirror(edge, flip), mirror(edge + 4, flip));
    b.hill(ox, oy, &l.decks[1], &l.floor, mirror(inner, flip), mirror(inner - 4, flip));
}

fn mirror(x: i32, flip: bool) i32 {
    return if (flip) cell_w - 1 - x else x;
}

fn grow(b: *RoomBuilder, ox: i32, oy: i32, row: i32, x0: i32, x1: i32) Storey {
    return b.shelf(ox, oy, row, @min(x0, x1), @max(x0, x1));
}

/// Raises the lower storey at the peak to one jump beneath the upper one and slopes it down both ways.
fn hill(b: *RoomBuilder, ox: i32, oy: i32, upper: *Storey, lower: *Storey, edge: i32, peak: i32) void {
    const top = upper[@intCast(edge)];
    b.hills.add(.{ .x0 = ox + peak - 14, .x1 = ox + peak + 14 });
    var n: i32 = 0;
    while (n < 9) : (n += 1) {
        const x = edge + n * std.math.sign(edge - peak);
        upper[@intCast(x)] = top;
        b.fill(ox + x, oy + top - 5, ox + x, oy + top - 1, .empty);
        b.fill(ox + x, oy + top, ox + x, oy + top + 1, .rock);
    }
    for ([2]i32{ -1, 1 }) |dir| {
        var d: i32 = if (dir < 0) 0 else 1;
        while (d < 24) : (d += 1) {
            const x = peak + dir * d;
            const y = top + 4 + @max(0, d - 1);
            if (x < 4 or x > cell_w - 5) break;
            const c: usize = @intCast(x);
            if (lower[c] < 0 or y >= lower[c]) break;
            const clear = if (upper[c] >= 0) upper[c] + 2 else @max(3, if (d <= 4) top - 5 else y - 6);
            b.fill(ox + x, oy + clear, ox + x, oy + y - 1, .empty);
            b.fill(ox + x, oy + y, ox + x, oy + lower[c] + 1, .rock);
            var k = clear;
            while (k <= y) : (k += 1) b.keepClear(ox + x, oy + k);
            lower[c] = y;
        }
    }
}

/// A stepped hill that carries the main floor up to a short ladder under the upper door.
fn mound(b: *RoomBuilder, ox: i32, oy: i32, x0: i32, x1: i32, floor: *Storey) void {
    const height = b.rng.between(10, 15);
    const slope = b.rng.range(0.7, 1);
    var x = x0;
    while (x <= x1) : (x += 1) {
        const rise = math.float(height) - (@abs(math.float(x - hub_x) + 0.5) - 4) * slope;
        const y = floor_row - math.int(std.math.clamp(rise, 0, math.float(height)));
        floor[@intCast(x)] = y;
        const head: i32 = if (x < 3 or x > cell_w - 4) door_h else door_h + 2;
        b.fill(ox + x, oy + y - head, ox + x, oy + y - 1, .empty);
        b.fill(ox + x, oy + y, ox + x, oy + floor_row + 1, if (x == 0 or x == cell_w - 1) .bedrock else .rock);
        var k = y - head;
        while (k <= y) : (k += 1) b.keepClear(ox + x, oy + k);
    }
}

/// Hanging walls that split decks into rooms, some of them glazed. Doorways of different heights stay open below.
fn partitions(b: *RoomBuilder, ox: i32, oy: i32, l: *Levels) void {
    for (0..4) |_| {
        const level = l.at(b.rng.below(@intCast(l.len + 1)));
        const x = b.rng.between(6, cell_w - 8);
        const row = level[@intCast(x)];
        if (row < 0 or @abs(x - hub_x) < 6 or b.nearLadder(ox + x)) continue;
        const lintel = oy + row - b.rng.between(4, 8);
        var top = lintel;
        for (0..14) |_| {
            if (b.f.solid(ox + x, top - 1) or b.f.solid(ox + x + 1, top - 1)) break;
            top -= 1;
        }
        b.fill(ox + x, top, ox + x + 1, lintel, if (b.rng.chance(0.4)) .glass else .hull);
    }
}

fn nearLadder(b: *const RoomBuilder, x: i32) bool {
    for (b.ladders.slice()) |l| {
        if (@abs(l.x - x) < 4) return true;
    }
    return false;
}

fn hatch(b: *RoomBuilder, ox: i32, oy: i32, surface: i32) void {
    b.shaft(ox, oy, floor_row + 2, cell_h - 1);
    b.ladders.add(.{ .x = ox + hub_x - 1, .y0 = oy + surface, .y1 = oy + cell_h - 1 });
    b.landings.add(.{ .x = ox + hub_x - 1, .y = oy + surface - 1 });
}

fn shaft(b: *RoomBuilder, ox: i32, oy: i32, y0: i32, y1: i32) void {
    b.fill(ox + shaft_l, oy + y0, ox + shaft_r, oy + y1, .empty);
    var y = y0;
    while (y <= y1) : (y += 1) {
        var x: i32 = shaft_l;
        while (x <= shaft_r) : (x += 1) b.keepClear(ox + x, oy + y);
    }
}

fn stampLadders(b: *RoomBuilder) void {
    for (b.ladders.slice()) |l| {
        b.fill(l.x, l.y0, l.x + 1, l.y1, .ladder);
        var y = l.y1 + 1;
        while (y < @min(b.f.h, l.y1 + 8) and b.f.at(l.x, y).mat == .empty and b.f.at(l.x + 1, y).mat == .empty) : (y += 1) {
            b.fill(l.x, y, l.x + 1, y, .ladder);
        }
    }
    // A missing rung above each hatch leaves its top free to stand on when another ladder comes down there.
    for (b.landings.slice()) |s| b.fill(s.x, s.y, s.x + 1, s.y, .empty);
}

fn corridor(b: *RoomBuilder, ox: i32, oy: i32, x0: i32, x1: i32, floor: *Storey, low: bool, flat: bool) void {
    const amp = if (flat or b.built()) 0 else if (low) b.rng.between(0, 4) else b.rng.between(-5, 6);
    var ceiling: Noise = .init(b.rng.next());
    var x = x0;
    while (x <= x1) : (x += 1) {
        const t = math.float(x - x0) / math.float(x1 - x0);
        const swell = math.sin(@min(1, @max(0, (t - 0.2) / 0.55)) * std.math.pi);
        const row = floor_row + math.round(math.float(amp) * swell);
        const extra = if (b.built() or x < 3 or x > cell_w - 4) 0 else math.int(ceiling.at(math.float(x) / 6, 0) * 7) - 1;
        const head = door_h + extra;
        floor[@intCast(x)] = row;
        b.fill(ox + x, oy + row - head, ox + x, oy + row - 1, .empty);
        for ([_]i32{ row, row + 1 }) |y| {
            if (!b.f.solid(ox + x, oy + y)) b.f.setMat(ox + x, oy + y, if (b.built() or flat) .hull else .rock);
        }
        if (x == 0 or x == cell_w - 1) b.f.setMat(ox + x, oy + row, .bedrock);
        var y = row - head;
        while (y <= row) : (y += 1) b.keepClear(ox + x, oy + y);
    }
    if (!flat and !b.built() and !b.alive() and b.node.kind == .normal and b.rng.chance(pinch_chance)) b.pinch(ox, oy, x0, x1, floor);
}

/// How many corridors have a spot that only something as small as a player gets through.
const pinch_chance = 0.15;

fn pinch(b: *RoomBuilder, ox: i32, oy: i32, x0: i32, x1: i32, floor: *const Storey) void {
    const from = b.rng.between(@max(x0, 12), @min(x1, cell_w - 12) - 11);
    const to = from + b.rng.between(3, 6);
    const lowest = std.mem.min(i32, floor[@intCast(from)..@intCast(to + 1)]) - 4;
    b.fill(ox + from, oy + lowest - 4, ox + to, oy + lowest, .rock);
}

fn chamber(b: *RoomBuilder) void {
    const core = b.node.kind == .core;
    b.fill(8, if (core) 4 else 11, cell_w - 9, floor_row - 1, .empty);
    b.fill(8, floor_row, cell_w - 9, floor_row, .hull);
    for ([2]bool{ true, false }) |left| {
        const x: i32 = if (left) 11 else cell_w - 18;
        if (left and b.node.kind == .portal) {
            b.portalStand();
            continue;
        }
        if (!core) {
            b.fill(x, 20, x + 6, 20, .hull);
            b.ladders.add(.{ .x = if (left) x + 5 else x, .y0 = 20, .y1 = floor_row - 1 });
            continue;
        }
        const wall: i32 = if (left) 8 else cell_w - 9;
        const inward: i32 = if (left) 1 else -1;
        for ([_][2]i32{ .{ 22, 14 }, .{ 15, 9 } }) |ledge| {
            const end = wall + inward * ledge[1];
            b.fill(@min(wall, end), ledge[0], @max(wall, end), ledge[0], .platform);
        }
        b.ladders.add(.{ .x = if (left) 11 else cell_w - 13, .y0 = 15, .y1 = floor_row - 1 });
        const tank: i32 = if (left) 20 else cell_w - 26;
        b.fill(tank, 4, tank + 5, 8, .glass);
        b.pool(tank + 1, 4, tank + 4, 7, .water);
    }
}

fn pool(b: *RoomBuilder, x0: i32, y0: i32, x1: i32, y1: i32, fluid: Fluid) void {
    var y = y0;
    while (y <= y1) : (y += 1) {
        var x = x0;
        while (x <= x1) : (x += 1) {
            b.f.setMat(x, y, .empty);
            b.f.setFluid(x, y, fluid, Field.max_level);
        }
    }
}

/// A dais at the foot of the portal, on the side of the chamber that has no ledge.
fn portalStand(b: *RoomBuilder) void {
    b.fill(portal_x - 5, floor_row, portal_x + 5, floor_row, .hull);
    b.hub = tilePos(portal_x + 1, floor_row - 1);
}

/// What it takes to go through a door, as a barrier across it.
fn barrier(b: *const RoomBuilder, e: Exit, ability: Ability) Gate {
    const t = grid.tile;
    const door = doorTile(b.node, e);
    const wall = e.side.isWall();
    const x0 = if (e.side == .left) 0 else if (wall) (door.x + 1) * t else (door.x - 1) * t;
    const y0 = if (e.side == .up) 0 else if (wall) (door.y - door_h + 1) * t else (door.y - 1) * t;
    const w: i32 = if (wall) 2 * t else (shaft_r - shaft_l + 1) * t;
    const h: i32 = if (wall) door_h * t else 2 * t;
    return .{ .ability = ability, .x0 = math.float(x0), .y0 = math.float(y0), .x1 = math.float(x0 + w), .y1 = math.float(y0 + h) };
}

fn placeGates(b: *RoomBuilder) void {
    for (b.node.exits()) |e| {
        if (e.gate == .none) continue;
        b.gates.add(b.barrier(e, e.gate));
        if (!e.side.isWall() or (b.node.kind != .core and e.cell.step(e.side).ring() != World.ring_count)) continue;
        b.gates.add(b.barrier(e, .core_power));
    }
}

const lockdown_chance = 0.35;
/// Tiles between any two security terminals.
const lock_spacing = 14;

/// Sets a trap for whoever goes in: terminals near opposite corners that hold every door shut.
fn rigLockdown(b: *RoomBuilder) void {
    for (b.node.exits()) |e| {
        if (e.secret) return;
    }
    const flip = b.rng.chance(0.5);
    const wanted: usize = @intCast(b.rng.between(2, Room.max_locks + 1));
    const corners = [4][2]bool{ .{ false, false }, .{ true, true }, .{ true, false }, .{ false, true } };
    var taken: List(Spot, Room.max_locks) = .{};
    for (corners) |c| {
        if (taken.len == wanted) break;
        const corner: Spot = .{ .x = if (c[0] != flip) b.f.w else 0, .y = if (c[1]) b.f.h else 0 };
        var best: ?Spot = null;
        for (b.ground.slice()) |s| {
            const crowded = for (taken.slice()) |o| {
                if (tilesApart(s, o) < lock_spacing) break true;
            } else false;
            if (!crowded and (best == null or tilesApart(s, corner) < tilesApart(best.?, corner))) best = s;
        }
        taken.add(best orelse continue);
    }
    if (taken.len < 2) return;
    // Between the two columns that are known to be free there.
    for (taken.slice()) |s| b.locks.add(tilePos(s.x, s.y).add(.init(grid.tile / 2, 0)));
    for (b.node.exits()) |e| b.gates.add(b.barrier(e, .clearance));
}

fn tilesApart(a: Spot, b: Spot) i32 {
    return @intCast(@abs(a.x - b.x) + @abs(a.y - b.y));
}

fn decorate(b: *RoomBuilder) void {
    const area = @as(i32, b.node.cw) * b.node.ch;
    switch (b.node.theme) {
        .cavern => {
            b.blobs(.dirt, 9 * area, 3);
            b.blobs(.crystal, 2 * area, 2);
            b.pits(area, if (b.rng.chance(0.5)) .water else .none);
        },
        .fungal => {
            b.blobs(.dirt, 12 * area, 3);
            b.skin(.moss, 0.75);
            b.pour(.water, 60 * area);
        },
        .flooded => {
            b.blobs(.dirt, 6 * area, 3);
            b.skin(.moss, 0.2);
            b.pits(2 * area, .water);
            b.pour(.water, 420 * area);
        },
        .ice => {
            b.skin(.ice, 0.8);
            b.blobs(.ice, 10 * area, 3);
            b.blobs(.crystal, 5 * area, 2);
            b.pits(area, .water);
        },
        .magma => {
            b.blobs(.obsidian, 8 * area, 3);
            b.pits(2 * area, .lava);
            b.pour(.lava, 120 * area);
        },
        .unox_vein => {
            b.pits(area, .water);
            b.pour(.water, 50 * area);
            for (b.f.cells) |*c| {
                if (c.mat == .rock or c.mat == .hull) c.mat = .flesh;
            }
        },
        .base => {
            b.tanks(area);
            b.blobs(.dirt, 2 * area, 2);
            b.pits(area, if (b.node.ring == 2) .lava else .water);
        },
    }
}

const max_settling = 4000;

/// Lets everything run to where it stays, so nothing moves when someone first walks in.
fn settleFluids(b: *RoomBuilder) void {
    var cells: CellSim = .{ .lava_every = 1 };
    for (0..max_settling) |_| {
        const drained = b.drain();
        if (cells.step(&b.f, &b.rng) == 0 and !drained and !b.dryFilms()) break;
    }
}

/// Removes lava too shallow to make a pool, which would otherwise coat whole floors. Returns whether there was any.
fn dryFilms(b: *RoomBuilder) bool {
    var any = false;
    for (b.f.cells, 0..) |c, i| {
        if (c.fluid != .lava or c.level > 2) continue;
        b.f.setFluid(@intCast(i % @as(usize, @intCast(b.f.w))), @intCast(i / @as(usize, @intCast(b.f.w))), .none, 0);
        any = true;
    }
    return any;
}

/// Tiles inside a door that stay dry.
const apron = 6;

/// Takes away what stands in the doors, except water between rooms that both have it. Returns whether there was any.
fn drain(b: *RoomBuilder) bool {
    var any = false;
    for (b.node.exits()) |e| {
        if (e.secret or e.side == .up) continue;
        const here = b.node.theme;
        const there = b.world.rooms[e.neighbor].theme;
        const shared = if (e.side.isWall()) here.hasPuddles() and there.hasPuddles() else here == .flooded and there == .flooded;
        const door = doorTile(b.node, e);
        const x0, const x1, const y0, const y1 = switch (e.side) {
            .left => .{ 0, apron - 1, door.y - door_h, door.y },
            .right => .{ b.f.w - apron, b.f.w - 1, door.y - door_h, door.y },
            .up, .down => .{ door.x - 2, door.x + 3, b.f.h - 3, b.f.h - 1 },
        };
        var y = y0;
        while (y <= y1) : (y += 1) {
            var x = x0;
            while (x <= x1) : (x += 1) {
                const fluid = b.f.at(x, y).fluid;
                if (fluid == .none or (fluid == .water and shared)) continue;
                b.f.setFluid(x, y, .none, 0);
                any = true;
            }
        }
    }
    return any;
}

/// How far into a room its neighbour shows.
const blend_reach = 18;

/// Mixes what a neighbouring room is made of into the walls around the door to it: half and half in the doorway, and less
/// further in.
fn blend(b: *RoomBuilder) void {
    for (b.node.exits()) |e| {
        const there = b.world.rooms[e.neighbor].theme;
        if (e.secret or there == b.node.theme) continue;
        const door = doorTile(b.node, e);
        const cx, const cy = switch (e.side) {
            .left => .{ 0, door.y - 2 },
            .right => .{ b.f.w - 1, door.y - 2 },
            .up => .{ door.x, 0 },
            .down => .{ door.x, b.f.h - 1 },
        };
        var patches: Noise = .init(b.rng.next());
        var y = cy - blend_reach;
        while (y <= cy + blend_reach) : (y += 1) {
            var x = cx - blend_reach;
            while (x <= cx + blend_reach) : (x += 1) {
                if (b.onEdge(x, y)) continue;
                switch (b.f.at(x, y).mat) {
                    .rock, .dirt, .hull, .ice, .obsidian, .moss, .flesh => {},
                    else => continue,
                }
                const away = Vec2.init(math.float(x - cx), math.float(y - cy)).len() / blend_reach;
                if (patches.at(math.float(x) / 3, math.float(y) / 3) >= 0.55 * (1 - away) or b.holdsLava(x, y)) continue;
                b.f.setMat(x, y, switch (there) {
                    .cavern => .rock,
                    .fungal, .flooded => if (b.isExposed(x, y)) .moss else .dirt,
                    .ice => .ice,
                    .magma => .obsidian,
                    .base => .hull,
                    .unox_vein => .flesh,
                });
            }
        }
    }
}

/// Moss or ice there would give way.
fn holdsLava(b: *const RoomBuilder, x: i32, y: i32) bool {
    for ([_][2]i32{ .{ 0, -1 }, .{ -1, 0 }, .{ 1, 0 }, .{ 0, 1 } }) |d| {
        if (b.f.at(x + d[0], y + d[1]).fluid == .lava) return true;
    }
    return false;
}

fn isExposed(b: *const RoomBuilder, x: i32, y: i32) bool {
    return !b.f.solid(x, y - 1) or !b.f.solid(x, y + 1) or !b.f.solid(x - 1, y) or !b.f.solid(x + 1, y);
}

fn blobs(b: *RoomBuilder, m: Mat, n: i32, radius: i32) void {
    for (0..@intCast(n)) |_| {
        const bx = b.rng.between(3, b.f.w - 3);
        const by = b.rng.between(3, b.f.h - 3);
        const r = b.rng.between(1, radius + 1);
        var y = -r;
        while (y <= r) : (y += 1) {
            var x = -r;
            while (x <= r) : (x += 1) {
                if (x * x + y * y > r * r + 1) continue;
                const was = b.f.at(bx + x, by + y).mat;
                if ((was == .rock or was == .hull) and !b.onEdge(bx + x, by + y)) b.f.setMat(bx + x, by + y, m);
            }
        }
    }
}

fn onEdge(b: *const RoomBuilder, x: i32, y: i32) bool {
    return x < 1 or y < 1 or x >= b.f.w - 1 or y >= b.f.h - 1;
}

/// Grows something over exposed rock and dirt.
fn skin(b: *RoomBuilder, m: Mat, density: f32) void {
    var patches: Noise = .init(b.rng.next());
    b.hits = .empty;
    var y: i32 = 1;
    while (y < b.f.h - 1) : (y += 1) {
        var x: i32 = 1;
        while (x < b.f.w - 1) : (x += 1) {
            const was = b.f.at(x, y).mat;
            if (was != .rock and was != .dirt) continue;
            if (b.isExposed(x, y) and patches.at(math.float(x) / 6, math.float(y) / 6) < density) b.hits.set(b.f.index(x, y));
        }
    }
    var hits = b.hits.iterator(.{});
    while (hits.next()) |i| b.f.setMat(@intCast(i % @as(usize, @intCast(b.f.w))), @intCast(i / @as(usize, @intCast(b.f.w))), m);
}

fn pits(b: *RoomBuilder, n: i32, fluid: Fluid) void {
    for (0..@intCast(math.round(math.float(n) * b.hazard))) |_| {
        const cx = b.rng.between(0, b.node.cw) * cell_w;
        const cy = b.rng.between(0, b.node.ch) * cell_h;
        const x = cx + if (b.rng.chance(0.5)) b.rng.between(9, 20) else b.rng.between(41, 52);
        if (b.pitBlocked(x)) continue;
        const w = b.rng.between(3, 5);
        const depth = b.rng.between(3, 6);
        var floor: i32 = -1;
        var y = cy + floor_row - 7;
        while (y < cy + floor_row + 7) : (y += 1) {
            if (!b.f.solid(x, y) and b.f.solid(x, y + 1) and b.isPath(x, y)) floor = y + 1;
        }
        if (floor < 0 or floor + depth >= b.f.h - 2) continue;
        y = floor;
        while (y <= floor + depth) : (y += 1) {
            var at = x - 1;
            while (at <= x + w) : (at += 1) {
                if (at < x or at >= x + w or y == floor + depth) {
                    if (!b.f.solid(at, y)) b.f.setMat(at, y, if (b.built()) .hull else .rock);
                    continue;
                }
                b.fill(at, y, at, y, .empty);
                if (fluid != .none and y > floor) b.f.setFluid(at, y, fluid, Field.max_level);
            }
        }
    }
}

fn pitBlocked(b: *const RoomBuilder, x: i32) bool {
    for (b.ladders.slice()) |l| {
        if (l.x >= x - 2 and l.x <= x + 5) return true;
    }
    for (b.hills.slice()) |h| {
        if (x + 5 > h.x0 and x < h.x1) return true;
    }
    return false;
}

fn pour(b: *RoomBuilder, fluid: Fluid, cells: i32) void {
    for (0..@intCast(math.int(math.float(cells) * b.hazard))) |_| {
        const x = b.rng.between(3, b.f.w - 3);
        const y = b.rng.between(3, b.f.h - 3);
        if (b.f.solid(x, y) or b.f.at(x, y).fluid != .none) continue;
        if (fluid == .lava and @abs(@mod(x, cell_w) - hub_x) < 12) continue;
        b.f.setFluid(x, y, fluid, Field.max_level);
    }
}

fn tanks(b: *RoomBuilder, n: i32) void {
    for (0..@intCast(n)) |_| {
        const x = b.rng.between(0, b.node.cw) * cell_w + if (b.rng.chance(0.5)) b.rng.between(4, 20) else b.rng.between(40, 52);
        var y = b.rng.between(0, b.node.ch) * cell_h + 12;
        for (0..6) |_| {
            if (b.solidIn(x, y + 7) > 0) break;
            y += 1;
        }
        if (b.solidIn(x, y + 7) < 8 or !b.isFree(x, y, 8, 7)) continue;
        const fluid: Fluid = if (b.rng.chance(0.3 + 0.2 * math.float(b.node.ring))) .lava else .water;
        b.fill(x, y + 1, x + 7, y + 6, .glass);
        b.pool(x + 1, y + 2, x + 6, y + 5, fluid);
    }
}

/// How many of eight tiles in a row are solid.
fn solidIn(b: *const RoomBuilder, x: i32, y: i32) u32 {
    var n: u32 = 0;
    for (0..8) |i| n += @intFromBool(b.f.solid(x + @as(i32, @intCast(i)), y));
    return n;
}

fn isFree(b: *const RoomBuilder, x0: i32, y0: i32, w: i32, h: i32) bool {
    var y = y0;
    while (y < y0 + h) : (y += 1) {
        var x = x0;
        while (x < x0 + w) : (x += 1) {
            if (b.f.at(x, y).mat != .empty or b.isPath(x, y)) return false;
        }
    }
    return true;
}

fn put(b: *RoomBuilder, kind: Room.SpawnKind, sub: u8, x: i32, y: i32) void {
    b.spawns.add(.{ .kind = kind, .sub = sub, .pos = tilePos(x, y) });
}

fn putBeast(b: *RoomBuilder, s: defs.Species, x: i32, y: i32, elite: bool) void {
    b.spawns.add(.{ .kind = .creature, .sub = @backingInt(s), .elite = elite, .pos = tilePos(x, y) });
}

fn putWeapon(b: *RoomBuilder, t: defs.WeaponType, x: i32, y: i32) void {
    b.put(.weapon, @backingInt(t), x, y);
}

fn putPrize(b: *RoomBuilder, x: i32, y: i32) void {
    if (b.node.prize != .none) b.put(.ability, @backingInt(b.node.prize), x, y);
}

fn putPart(b: *RoomBuilder, x: i32, y: i32) void {
    if (b.node.part) |i| b.put(.part, b.node.ring * Bag.parts_per_key + i, x, y);
}

fn putModule(b: *RoomBuilder, x: i32, y: i32) void {
    b.put(.module, @intCast(b.rng.below(defs.count(defs.Module))), x, y);
}

fn putLamps(b: *RoomBuilder, xs: []const i32) void {
    for (xs) |x| b.put(.lamp, 0, x, 12);
}

fn populate(b: *RoomBuilder) void {
    const ring = b.node.ring;
    const low = floor_row - 1;
    switch (b.node.kind) {
        .portal => {
            b.put(.portal, 0, portal_x, low);
            b.put(.crate, 0, 49, 19);
            b.putLamps(&.{42});
        },
        .gate => {
            b.put(.terminal, 0, 44, low);
            b.putLamps(&.{ 14, 32, 49 });
            if (b.node.id != 0) return;
            b.putWeapon(defs.loot.starter(&b.rng), 14, 19);
            b.putWeapon(.scanner, 21, low);
            b.put(.crate, 0, 49, 19);
            b.put(.crate, 0, 51, low);
        },
        .vault => {
            b.putPrize(14, 19);
            b.putWeapon(defs.loot.roll(&b.rng, ring), 49, 19);
            b.putLamps(&.{ 14, 32, 49 });
            b.putBeast(switch (ring) {
                0 => .bulwark,
                1 => .stalker,
                else => .sentry,
            }, 20, low, true);
        },
        .security => {
            b.putPart(49, 19);
            b.putWeapon(.radar, 14, 19);
            b.put(.crate, 0, 30, low);
            b.put(.terminal, 0, 21, low);
            b.putLamps(&.{ 14, 49 });
            for (0..2 + @as(usize, ring)) |i| b.putBeast(.sentry, 40 + 5 * @as(i32, @intCast(i)), low, false);
        },
        .cache => {
            if (b.node.armed) b.putWeapon(defs.loot.roll(&b.rng, 2), 14, 19) else b.putPrize(14, 19);
            b.putModule(49, 19);
            b.putModule(24, low);
            b.putLamps(&.{32});
        },
        .generator => {
            b.put(.generator, 0, 21, low);
            b.putModule(49, 19);
            b.put(.crate, 0, 14, 19);
            b.putBeast(.sentry, 46, low, false);
            b.putLamps(&.{ 32, 49 });
        },
        .core => b.put(.boss, 0, hub_x, low),
        .normal => b.populateNormal(),
    }
}

const Odds = struct { s: defs.Species, weight: f32 };

/// Who lives here, and how common they are.
fn wildlife(b: *const RoomBuilder) [5]Odds {
    return switch (b.node.theme) {
        .cavern => .{ .{ .s = .skitter, .weight = 4 }, .{ .s = .bulwark, .weight = 1.5 }, .{ .s = .burrower, .weight = 2 }, .{ .s = .mosshorn, .weight = 2 }, .{ .s = .shardback, .weight = 1.8 } },
        .fungal => .{ .{ .s = .mosshorn, .weight = 4 }, .{ .s = .skitter, .weight = 3 }, .{ .s = .volt_jelly, .weight = 2 }, .{ .s = .burrower, .weight = 1 }, nobody },
        .flooded => .{ .{ .s = .volt_jelly, .weight = 4 }, .{ .s = .skitter, .weight = 2 }, .{ .s = .bulwark, .weight = 2 }, nobody, nobody },
        .ice => .{ .{ .s = .rimewing, .weight = 4 }, .{ .s = .bulwark, .weight = 1.5 }, .{ .s = .stalker, .weight = 1.5 }, .{ .s = .mosshorn, .weight = 1 }, .{ .s = .shardback, .weight = 2 } },
        .magma => .{ .{ .s = .emberback, .weight = 4 }, .{ .s = .burrower, .weight = 2 }, .{ .s = .stalker, .weight = 2 }, nobody, nobody },
        .unox_vein => .{ .{ .s = .phage, .weight = 5 }, .{ .s = .burrower, .weight = 2 }, .{ .s = .skitter, .weight = 1.5 }, nobody, nobody },
        .base => .{ .{ .s = .sentry, .weight = 5 }, .{ .s = .skitter, .weight = 1 }, .{ .s = .stalker, .weight = 0.4 + math.float(b.node.ring) }, nobody, nobody },
    };
}

/// How many rooms are home to creatures that attack each other. In half of them they are hungry enough to.
const feud_chance = 0.12;
const species_tries = 20;

/// Whether a species can move in without a fight, even with its own kind.
fn getAlong(here: std.EnumSet(defs.Species), s: defs.Species) bool {
    const h = s.habits();
    if (h.rival and here.contains(s)) return false;
    var it = here.iterator();
    while (it.next()) |o| {
        if (h.prey.contains(o) or o.habits().prey.contains(s)) return false;
    }
    return true;
}

const nobody: Odds = .{ .s = .skitter, .weight = 0 };

fn pickSpecies(b: *RoomBuilder, table: [5]Odds) defs.Species {
    var total: f64 = 0;
    for (table) |o| total += o.weight;
    var r = b.rng.range(0, @floatCast(total));
    var last = table[0].s;
    for (table) |o| {
        if (o.weight == 0) break;
        if (r < o.weight) return o.s;
        r -= o.weight;
        last = o.s;
    }
    return last;
}

/// Somewhere with room for its whole body and to turn around, if there is any.
fn lair(b: *RoomBuilder, s: defs.Species, spots: []const Spot) Spot {
    const i = s.info();
    const wide: i32 = @intFromFloat(@ceil(i.half_w / grid.tile + 0.5));
    const high: i32 = @intFromFloat(@ceil(2 * i.half_h / grid.tile));
    for (0..lair_tries) |_| {
        const p = b.rng.pick(Spot, spots);
        if (b.solidTiles(p.x - wide, p.y - high + 1, p.x + wide, p.y) > 0) continue;
        if (!i.flies and b.solidTiles(p.x - wide, p.y + 1, p.x + wide, p.y + 1) <= wide) continue;
        return p;
    }
    return b.rng.pick(Spot, spots);
}

const lair_tries = 30;

fn solidTiles(b: *const RoomBuilder, x0: i32, y0: i32, x1: i32, y1: i32) i32 {
    var n: i32 = 0;
    var y = y0;
    while (y <= y1) : (y += 1) {
        var x = x0;
        while (x <= x1) : (x += 1) n += @intFromBool(b.f.solid(x, y));
    }
    return n;
}

/// How many tiles off the ways between doors a place has to be to count as a dead end, and how far apart two are.
const end_length = 13;
const end_spacing = 16;

/// Finds where the ways through a room lead nowhere. Goes over what the flood has reached.
fn findEnds(b: *RoomBuilder) void {
    const exits = b.node.exits();
    const first = doorTile(b.node, exits[0]);
    b.hits = .empty;
    b.hits.set(b.f.index(first.x, first.y));
    b.measure();
    const hub: Tile = .{ .x = grid.truncTile(b.hub.x), .y = grid.truncTile(b.hub.y) - 1 };
    var goals: List(Tile, World.max_exits + 1) = .{};
    if (exits.len == 1) goals.add(hub);
    for (exits[1..]) |e| goals.add(doorTile(b.node, e));
    b.hits = .empty;
    b.hits.set(b.f.index(first.x, first.y));
    for (goals.slice()) |g| {
        var at = g;
        for (0..max_tiles) |_| {
            const i = b.f.index(at.x, at.y);
            if (b.steps[i] == far) break;
            b.hits.set(i);
            if (b.steps[i] == 0) break;
            at = for (around) |d| {
                const n: Tile = .{ .x = at.x + d[0], .y = at.y + d[1] };
                if (b.f.contains(n.x, n.y) and b.steps[b.f.index(n.x, n.y)] < b.steps[i]) break n;
            } else break;
        }
    }
    b.measure();
    for (0..max_ends) |_| {
        var best: ?Spot = null;
        var most: u16 = end_length;
        for (b.ground.slice()) |s| {
            const d = b.steps[b.f.index(s.x, s.y)];
            if (d == far or d <= most) continue;
            const taken = for (b.ends.slice()) |o| {
                if (@abs(s.x - o.x) + 2 * @abs(s.y - o.y) < end_spacing) break true;
            } else false;
            if (taken) continue;
            most = d;
            best = s;
        }
        b.ends.add(best orelse break);
    }
}

const far = std.math.maxInt(u16);
const around = [8][2]i32{ .{ 0, 1 }, .{ -1, 0 }, .{ 1, 0 }, .{ 0, -1 }, .{ -1, 1 }, .{ 1, 1 }, .{ -1, -1 }, .{ 1, -1 } };

/// Counts the steps from the tiles in `hits` to everything that was reached.
fn measure(b: *RoomBuilder) void {
    @memset(b.steps[0..b.f.cells.len], far);
    var tail: usize = 0;
    var from = b.hits.iterator(.{});
    while (from.next()) |i| {
        b.steps[i] = 0;
        b.queue[tail] = @intCast(i);
        tail += 1;
    }
    var head: usize = 0;
    while (head < tail) : (head += 1) {
        const i: i32 = b.queue[head];
        const x = @mod(i, b.f.w);
        const y = @divTrunc(i, b.f.w);
        for (around) |d| {
            if (!b.f.contains(x + d[0], y + d[1]) or !b.flood.reaches(x + d[0], y + d[1])) continue;
            const n = b.f.index(x + d[0], y + d[1]);
            if (b.steps[n] != far) continue;
            b.steps[n] = b.steps[@intCast(i)] + 1;
            b.queue[tail] = n;
            tail += 1;
        }
    }
}

/// The next dead end that has nothing yet, or anywhere at all once they all have something.
fn nextEnd(b: *RoomBuilder, used: *usize) Spot {
    if (used.* >= b.ends.len) return b.rng.pick(Spot, b.ground.slice());
    defer used.* += 1;
    return b.ends.buf[used.*];
}

/// Tiles of loose dirt in front of a hiding place, and of room behind that.
const nook_door = 2;
const nook_room = 4;

/// Hollows out the wall next to a place, behind something that breaks. Returns false if there is no wall thick enough.
fn hideNook(b: *RoomBuilder, at: Spot) bool {
    for ([_]i32{ -1, 1 }) |dir| {
        const reach_ = for (0..6) |k| {
            const x = at.x + dir * @as(i32, @intCast(k));
            if (b.f.solid(x, at.y) and b.f.solid(x, at.y - 1) and b.f.solid(x, at.y - 2)) break x;
        } else continue;
        const end = reach_ + dir * (nook_door + nook_room);
        if (@min(reach_, end) < 2 or @max(reach_, end) > b.f.w - 3 or at.y - 3 < 1 or at.y + 1 > b.f.h - 2) continue;
        if (b.solidTiles(@min(reach_, end), at.y - 3, @max(reach_, end), at.y + 1) < 5 * (nook_door + nook_room + 1)) continue;
        const inner = reach_ + dir * nook_door;
        b.fill(@min(reach_, inner), at.y - 2, @max(reach_, inner), at.y, .dirt);
        b.fill(@min(inner, end - dir), at.y - 2, @max(inner, end - dir), at.y, .empty);
        b.put(.crate, 0, inner + dir, at.y);
        if (b.rng.chance(0.5)) b.put(.medkit, 0, inner + 2 * dir, at.y) else b.putModule(inner + 2 * dir, at.y);
        return true;
    }
    return false;
}

/// Puts something at the end of every way that would otherwise lead nowhere.
fn rewardEnds(b: *RoomBuilder, used: usize, here: *std.EnumSet(defs.Species)) void {
    for (b.ends.buf[@min(used, b.ends.len)..b.ends.len]) |p| {
        const roll = b.rng.float();
        if (roll < 0.3 and b.hideNook(p)) continue;
        if (roll < 0.6) {
            const s = b.pickSpecies(b.wildlife());
            if (!s.info().flies and getAlong(here.*, s)) {
                here.insert(s);
                const near = b.nearby(p);
                const den = b.lair(s, near);
                b.putBeast(s, den.x, den.y, b.rng.chance(0.2));
                // Whoever lives there has been collecting.
                b.put(.crate, 0, p.x, p.y);
                continue;
            }
        }
        if (roll > 0.92) b.putModule(p.x, p.y) else if (roll > 0.84) b.put(.medkit, 0, p.x, p.y) else b.put(.crate, 0, p.x, p.y);
    }
}

/// The run of ground that a place is part of, as listed.
fn nearby(b: *RoomBuilder, p: Spot) []const Spot {
    const all = b.ground.slice();
    const at = for (all, 0..) |s, i| {
        if (s.x == p.x and s.y == p.y) break i;
    } else return all;
    var from = at;
    while (from > 0 and at - from < 8 and all[from - 1].y == p.y) from -= 1;
    var to = at + 1;
    while (to < all.len and to - at < 8 and all[to].y == p.y) to += 1;
    return all[from..to];
}

fn populateNormal(b: *RoomBuilder) void {
    const area = @as(i32, b.node.cw) * b.node.ch;
    const ring = b.node.ring;
    b.findSpots();
    b.findEnds();
    var used: usize = 0;
    const ground = b.ground.slice();
    const air = if (b.air.len > 0) b.air.slice() else ground;

    const feud = b.rng.chance(feud_chance);
    b.hungry = feud and b.rng.chance(0.5);
    const eels = b.water.len > 40 and (feud or b.rng.chance(0.6));
    var here: std.EnumSet(defs.Species) = .empty;
    if (eels) here.insert(.eel);

    const table = b.wildlife();
    const groups = area + 1 + b.rng.between(0, 2);
    for (0..@intCast(groups)) |_| {
        const s = for (0..species_tries) |_| {
            const s = b.pickSpecies(table);
            if (feud or getAlong(here, s)) break s;
        } else continue;
        here.insert(s);
        const spot = b.lair(s, if (s.info().flies) air else ground);
        const pack = s.pack();
        for (0..@intCast(b.rng.between(pack[0], pack[1] + 1))) |_| b.putBeast(s, spot.x, spot.y, b.rng.chance(0.04 * math.float(ring)));
    }
    if (eels) for (0..@intCast(area + 1)) |_| {
        const spot = b.rng.pick(Spot, b.water.slice());
        b.putBeast(.eel, spot.x, spot.y, false);
    };

    const native: defs.Flora = switch (b.node.theme) {
        .ice => .frost_lily,
        .magma => .fire_bulb,
        .base => .shard_bloom,
        .unox_vein => .bladder,
        else => .glow_cap,
    };
    for (0..@intCast(@as(i32, if (b.built()) 2 else 7) * area)) |_| {
        const p = b.rng.pick(Spot, ground);
        const flora = if (b.rng.chance(0.72)) @backingInt(native) else b.rng.below(defs.count(defs.Flora));
        b.put(.flora, @intCast(flora), p.x, p.y);
    }
    if (b.perch) |p| {
        b.putPart(p.x, p.y);
        b.put(.lamp, 0, p.x, p.y - 2);
    } else if (b.node.prize != .none or b.node.part != null) {
        const p = b.nextEnd(&used);
        b.putPrize(p.x, p.y);
        b.putPart(p.x, p.y);
    }
    if (b.node.armed) {
        const p = b.nextEnd(&used);
        b.putWeapon(defs.loot.roll(&b.rng, ring), p.x, p.y);
    }
    if (b.rng.chance(0.3)) {
        const p = b.nextEnd(&used);
        b.putModule(p.x, p.y);
    }
    for (0..@intCast(@as(i32, if (b.built()) 3 else 1) * area)) |_| {
        const p = b.nextEnd(&used);
        b.put(.crate, 0, p.x, p.y);
    }
    for (0..@intCast(@as(i32, if (b.built()) 5 else 1) * area)) |_| {
        var p = b.rng.pick(Spot, air);
        for (0..40) |_| {
            if (!b.f.open(p.x, p.y - 1)) break;
            p.y -= 1;
        }
        b.put(.lamp, 0, p.x, p.y);
    }
    if (b.built() and b.rng.chance(0.6)) {
        const p = b.rng.pick(Spot, ground);
        b.put(.terminal, 0, p.x, p.y);
    }
    b.rewardEnds(used, &here);
    if (b.built() and b.rng.chance(lockdown_chance)) b.rigLockdown();
}

/// Lists the reachable places away from doors where something could stand, hover or swim.
fn findSpots(b: *RoomBuilder) void {
    const g = b.f.view();
    const door = doorTile(b.node, b.node.exits()[0]);
    b.flood.run(g, door.x, door.y);
    b.ground.len = 0;
    b.air.len = 0;
    b.water.len = 0;
    var y: i32 = 4;
    while (y < g.h - 2) : (y += 1) {
        var x: i32 = 3;
        while (x < g.w - 4) : (x += 1) {
            if (!b.flood.reaches(x, y) or b.nearDoor(x, y)) continue;
            const c = g.at(x, y);
            if (c.fluid == .water and c.level > 5 and g.at(x, y - 1).fluid == .water) {
                b.water.add(.{ .x = x, .y = y });
            } else if (c.fluid != .none) {
                continue;
            } else if (reach.standable(g, x, y) and b.f.solid(x, y + 1)) {
                b.ground.add(.{ .x = x, .y = y });
            } else if (reach.fits(g, x, y + 1)) b.air.add(.{ .x = x, .y = y });
        }
    }
    if (b.ground.len == 0) b.ground.add(.{ .x = grid.truncTile(b.hub.x), .y = grid.truncTile(b.hub.y) - 1 });
}

fn nearDoor(b: *const RoomBuilder, x: i32, y: i32) bool {
    for (b.node.exits()) |e| {
        const door = doorTile(b.node, e);
        if (@abs(door.x - x) < 11 and @abs(door.y - y) < 9) return true;
    }
    return false;
}

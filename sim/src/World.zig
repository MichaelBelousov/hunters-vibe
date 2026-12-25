//! The room graph of a world: concentric rings around the core at cell (0,0). Each ring holds the three pieces of its
//! keycard, one of them in a security room. The card opens the ring's vault and the inward gate of its portal hall, so
//! progress always routes back through a portal. Abilities and weapons are spread over the rooms and never open anything. The first ring also holds the generator that powers the world's portals and the door to the core.
//! Graphs are redrawn until the core and the generator are both a long walk from the start and lie in different
//! directions. Only the graph is settled up front; RoomBuilder fills in a room when somebody first enters it.
const std = @import("std");
const math = @import("math.zig");
const Noise = @import("noise.zig").Noise;
const Rng = @import("Rng.zig");
const Ability = @import("body.zig").Ability;
const parts_per_key = @import("Bag.zig").parts_per_key;

const World = @This();

pub const ring_count = 3;
pub const min_route = 12;
pub const max_route = 15;
pub const min_rooms = 90;
pub const max_rooms = 115;
pub const max_shared = 3;
pub const min_loops = 8;
/// Cosine of the narrowest angle allowed between the headings of the core and the generator.
pub const max_heading: f32 = 0.35;
pub const portal_w = 3;
pub const portal_h = 2;
/// A portal hall has the longest wall.
pub const max_exits = 2 * (portal_w + portal_h);
const max_drafts = 400;
/// More than any draft can hold: every room beyond the paths comes out of the extras budget.
pub const max_draft = 512;
const lo = [ring_count]i32{ 11, 6, 1 };
const hi = [ring_count]i32{ 17, 10, 5 };
const extra_budget = [ring_count]i32{ 38, 22, 10 };
const Size = struct { w: i32, h: i32, weight: f32 };
const sizes = [_]Size{
    .{ .w = 1, .h = 1, .weight = 4 },
    .{ .w = 2, .h = 1, .weight = 3 },
    .{ .w = 1, .h = 2, .weight = 2 },
    .{ .w = 2, .h = 2, .weight = 1.5 },
    .{ .w = 3, .h = 1, .weight = 1.5 },
};

pub const Kind = enum(u8) { normal, portal, vault, cache, core, generator, security };
pub const Theme = enum(u8) { cavern, fungal, flooded, ice, magma, base, unox_vein };

pub const Side = enum(u8) {
    left,
    right,
    up,
    down,

    pub fn opposite(s: Side) Side {
        return @fromBackingInt(@intCast(@backingInt(s) ^ 1));
    }

    pub fn isWall(s: Side) bool {
        return s == .left or s == .right;
    }
};
const sides = [_]Side{ .left, .right, .up, .down };

pub const Pos = struct {
    x: i32,
    y: i32,

    pub fn step(p: Pos, s: Side) Pos {
        return switch (s) {
            .left => .{ .x = p.x - 1, .y = p.y },
            .right => .{ .x = p.x + 1, .y = p.y },
            .up => .{ .x = p.x, .y = p.y - 1 },
            .down => .{ .x = p.x, .y = p.y + 1 },
        };
    }

    pub fn eql(a: Pos, b: Pos) bool {
        return a.x == b.x and a.y == b.y;
    }

    /// Which ring a cell belongs to, `ring_count` for the core, null outside the world.
    pub fn ring(p: Pos) ?u8 {
        const d = @max(@abs(p.x), @abs(p.y));
        if (d == 0) return ring_count;
        for (lo, hi, 0..) |a, b, r| {
            if (d >= a and d <= b) return @intCast(r);
        }
        return null;
    }
};

pub const Exit = struct {
    side: Side,
    cell: Pos,
    neighbor: u16,
    gate: Ability,
    /// Hidden behind a breakable wall and left off the map until someone has been through.
    secret: bool,
};

pub const Node = struct {
    id: u16,
    x: i32,
    y: i32,
    cw: u8,
    ch: u8,
    ring: u8,
    kind: Kind,
    theme: Theme,
    /// An ability to be found here.
    prize: Ability = .none,
    /// Whether there is a weapon to be found here.
    armed: bool = false,
    /// Which piece of its ring's keycard is here.
    part: ?u8 = null,
    settled: bool = false,
    exit_buf: [max_exits]Exit = undefined,
    exit_len: u8 = 0,

    pub fn exits(n: *const Node) []const Exit {
        return n.exit_buf[0..n.exit_len];
    }

    /// Its cells, row by row.
    fn cell(n: *const Node, i: usize) ?Pos {
        if (i >= @as(usize, n.cw) * n.ch) return null;
        const k: i32 = @intCast(i);
        return .{ .x = n.x + @mod(k, n.cw), .y = n.y + @divTrunc(k, n.cw) };
    }
};

pub const Targets = struct { portal: Pos, vault: Pos, parts: [parts_per_key]Pos };

seed: u64,
/// The first one is where the run starts.
rooms: []Node,
targets: [ring_count]Targets,
drafts: u32,

pub fn init(gpa: std.mem.Allocator, seed: u64) !World {
    const d = try gpa.create(Draft);
    defer gpa.destroy(d);
    var best = std.math.floatMax(f32);
    var pick: u64 = 0;
    var drafts: u32 = 0;
    while (drafts < max_drafts and best > 0) : (drafts += 1) {
        const attempt = Rng.hash(seed, drafts, 0xD4AF, 0);
        d.draw(seed, attempt);
        const flaws = d.flaws();
        if (flaws < best) {
            best = flaws;
            pick = attempt;
        }
    }
    if (best > 0) d.draw(seed, pick);
    var w: World = .{ .seed = seed, .rooms = try gpa.dupe(Node, d.rooms()), .targets = undefined, .drafts = drafts };
    for (&w.targets, &d.plans) |*t, *p| t.* = .{ .portal = p.portal, .vault = p.vault, .parts = @splat(p.key) };
    w.hideParts();
    w.furnish();
    return w;
}

pub fn deinit(w: *World, gpa: std.mem.Allocator) void {
    gpa.free(w.rooms);
}

pub fn find(w: *const World, kind: Kind) *const Node {
    return first(w.rooms, kind);
}

fn first(rooms: []const Node, kind: Kind) *const Node {
    for (rooms) |*r| {
        if (r.kind == kind) return r;
    }
    unreachable; // Every graph has at least one room of each kind this is asked for.
}

pub fn keyOf(ring: u8) Ability {
    return @fromBackingInt(@intCast(@backingInt(Ability.red_key) + ring));
}

/// How many places are drawn at random before the most remote of them gets a piece.
const hiding_tries = 6;

/// One piece of each keycard is in the security room, the others in rooms that can be reached without that card.
fn hideParts(w: *World) void {
    var rng: Rng = .init(Rng.hash(w.seed, 0x9A27, 0, 0));
    for (0..ring_count) |ring| {
        var open: std.StaticBitSet(max_draft) = .empty;
        open.set(0);
        for (0..w.rooms.len) |_| {
            const before = open.count();
            for (w.rooms) |*n| {
                if (open.isSet(n.id)) for (n.exits()) |e| {
                    const locked = e.gate != .none and @backingInt(e.gate) >= @backingInt(keyOf(@intCast(ring)));
                    if (!locked and !e.secret) open.set(e.neighbor);
                };
            }
            if (open.count() == before) break;
        }
        var spots: [max_draft]u16 = undefined;
        var len: usize = 0;
        for (w.rooms) |*n| {
            if (n.ring != ring) continue;
            if (n.kind == .security) n.part = 0;
            if (n.kind != .normal or !open.isSet(n.id)) continue;
            spots[len] = n.id;
            len += 1;
        }
        for (1..parts_per_key) |part| {
            var best: ?u16 = null;
            var most: i32 = -1;
            for (0..hiding_tries) |_| {
                const id = rng.pick(u16, spots[0..len]);
                if (w.rooms[id].part != null) continue;
                var nearest: i32 = far;
                for (w.rooms) |*n| {
                    if (n.ring != ring or (n.part == null and n.kind != .portal)) continue;
                    var walk: Walk = undefined;
                    route(w.rooms, id, n.id, &walk);
                    nearest = @min(nearest, walk.hops());
                }
                if (nearest <= most) continue;
                most = nearest;
                best = id;
            }
            const id = best orelse for (spots[0..len]) |id| {
                if (w.rooms[id].part == null) break id;
            } else unreachable; // The way to the security room alone passes several.
            w.rooms[id].part = @intCast(part);
            w.targets[ring].parts[part] = .{ .x = w.rooms[id].x, .y = w.rooms[id].y };
        }
    }
}

/// Every how many ordinary rooms there is something to find.
const prize_spacing = 5;

/// Abilities in the order they will be come across: each kind once, then upgrades, as many as are of use.
const Deck = struct {
    cards: [13]Ability = undefined,
    next: usize = 0,

    fn init(rng: *Rng) Deck {
        var d: Deck = .{};
        for ([_]usize{ 0, 5, 9 }, [_]usize{ 5, 9, 13 }) |from, to| {
            for (d.cards[from..to], @backingInt(Ability.phase_dash)..) |*c, a| c.* = @fromBackingInt(@intCast(a));
            rng.shuffle(Ability, d.cards[from..to]);
        }
        return d;
    }

    fn draw(d: *Deck) Ability {
        defer d.next += 1;
        return d.cards[d.next];
    }
};

/// Spreads abilities and weapons over the rooms, evenly along the walk outwards from the start.
fn furnish(w: *World) void {
    var walk: [max_draft]u16 = undefined;
    var seen: std.StaticBitSet(max_draft) = .empty;
    walk[0] = 0;
    seen.set(0);
    var len: usize = 1;
    var plain: usize = 0;
    var places: usize = 0;
    for (0..w.rooms.len) |i| {
        const n = &w.rooms[walk[i]];
        for (n.exits()) |e| {
            if (seen.isSet(e.neighbor)) continue;
            seen.set(e.neighbor);
            walk[len] = e.neighbor;
            len += 1;
        }
        plain += @intFromBool(n.kind == .normal and n.part == null);
        n.armed = n.kind == .vault or n.kind == .cache or (n.kind == .normal and n.part == null and plain % prize_spacing == 0);
        places += @intFromBool(n.armed and n.kind != .vault);
    }
    var rng: Rng = .init(Rng.hash(w.seed, 0x7EA5, 0, 0));
    var deck: Deck = .init(&rng);
    const loose = @min(deck.cards.len - ring_count, places);
    var k: usize = 0;
    for (walk[0..w.rooms.len]) |id| {
        const n = &w.rooms[id];
        if (n.kind == .vault) n.prize = deck.draw();
        if (!n.armed or n.kind == .vault) continue;
        if ((k + 1) * loose / places > k * loose / places) {
            n.prize = deck.draw();
            n.armed = false;
        }
        k += 1;
    }
}

/// Everything within a cell of the outer ring, addressed by position.
const reach = hi[0] + 1;
const span = 2 * reach + 1;
const cell_count = span * span;
const Set = std.StaticBitSet(cell_count);

fn indexOf(p: Pos) usize {
    return @intCast((p.y + reach) * span + p.x + reach);
}

fn has(s: *const Set, p: Pos) bool {
    return s.isSet(indexOf(p));
}

const Plan = struct {
    planned: bool = false,
    portal: Pos = .{ .x = 0, .y = 0 },
    vault: Pos = .{ .x = 0, .y = 0 },
    key: Pos = .{ .x = 0, .y = 0 },
    hall: Set = .empty,
    /// Steps on a planned path, by the cell above or left of the step.
    rightward: Set = .empty,
    downward: Set = .empty,
    on_path: Set = .empty,
    extras: i32 = 0,

    fn addPath(p: *Plan, path: *const Path) void {
        for (path.slice(), 0..) |c, i| {
            p.on_path.set(indexOf(c));
            if (i == 0) continue;
            const o = path.buf[i - 1];
            const from: Pos = .{ .x = @min(c.x, o.x), .y = @min(c.y, o.y) };
            if (c.x != o.x) p.rightward.set(indexOf(from)) else p.downward.set(indexOf(from));
        }
    }

    fn joins(p: *const Plan, c: Pos, s: Side) bool {
        return switch (s) {
            .left => has(&p.rightward, c.step(.left)),
            .right => has(&p.rightward, c),
            .up => has(&p.downward, c.step(.up)),
            .down => has(&p.downward, c),
        };
    }

    /// The portal stands in the middle of its hall, so nothing opens above or below it.
    fn walled(p: *const Plan, c: Pos, s: Side) bool {
        if (s.isWall()) return false;
        return c.x == p.portal.x + std.math.sign(p.portal.x) and has(&p.hall, c) != has(&p.hall, c.step(s));
    }
};

/// Cells the hall of a portal covers.
fn footprint(anchor: Pos) Set {
    var s: Set = .empty;
    for (0..portal_h) |y| for (0..portal_w) |x| {
        s.set(indexOf(.{ .x = anchor.x + @as(i32, @intCast(x)) * std.math.sign(anchor.x), .y = anchor.y - @as(i32, @intCast(y)) }));
    };
    return s;
}

const Pool = struct {
    buf: [cell_count]Pos = undefined,
    len: usize = 0,

    fn add(p: *Pool, c: Pos) void {
        p.buf[p.len] = c;
        p.len += 1;
    }

    fn slice(p: *Pool) []Pos {
        return p.buf[0..p.len];
    }

    fn remove(p: *Pool, c: Pos) void {
        for (p.slice(), 0..) |o, i| {
            if (!o.eql(c)) continue;
            std.mem.copyForwards(Pos, p.buf[i .. p.len - 1], p.buf[i + 1 .. p.len]);
            p.len -= 1;
            return;
        }
    }
};

const Path = struct {
    buf: [cell_count]Pos = undefined,
    len: usize = 0,

    fn slice(p: *const Path) []const Pos {
        return p.buf[0..p.len];
    }
};

const far = std.math.maxInt(i32);
const Distances = [cell_count]i32;

fn distances(plan: *const Plan, ring: u8, from: Pos, avoid: *const Set) Distances {
    var dist: Distances = @splat(far);
    var queue: [cell_count]Pos = undefined;
    queue[0] = from;
    dist[indexOf(from)] = 0;
    var head: usize = 0;
    var tail: usize = 1;
    while (head < tail) : (head += 1) {
        const c = queue[head];
        for (sides) |s| {
            const n = c.step(s);
            if (n.ring() != ring or has(avoid, n) or plan.walled(c, s) or dist[indexOf(n)] != far) continue;
            dist[indexOf(n)] = dist[indexOf(c)] + 1;
            queue[tail] = n;
            tail += 1;
        }
    }
    return dist;
}

/// Four-way heap. Which of two equally cheap cells comes out first is part of what a seed means.
const Frontier = struct {
    const Item = struct { at: Pos, cost: f32 };
    /// A cell is queued again only when a cheaper way to it turns up, at most once per neighbour.
    buf: [cell_count * 4]Item = undefined,
    len: usize = 0,

    fn push(f: *Frontier, item: Item) void {
        var i = f.len;
        f.len += 1;
        while (i > 0) {
            const parent = (i - 1) / 4;
            if (!(item.cost < f.buf[parent].cost)) break;
            f.buf[i] = f.buf[parent];
            i = parent;
        }
        f.buf[i] = item;
    }

    fn pop(f: *Frontier) ?Item {
        if (f.len == 0) return null;
        const top = f.buf[0];
        f.len -= 1;
        const last = f.buf[f.len];
        var i: usize = 0;
        while (4 * i + 1 < f.len) {
            var least = 4 * i + 1;
            for (least + 1..@min(4 * i + 5, f.len)) |k| {
                if (f.buf[k].cost < f.buf[least].cost) least = k;
            }
            if (last.cost <= f.buf[least].cost) break;
            f.buf[i] = f.buf[least];
            i = least;
        }
        f.buf[i] = last;
        return top;
    }
};

const Draft = struct {
    seed: u64,
    rng: Rng,
    room_buf: [max_draft]Node,
    room_len: usize,
    /// Which room holds each cell.
    cells: [cell_count]?u16,
    open: [max_draft]u16,
    open_len: usize,
    plans: [ring_count]Plan,
    generator: Pos,

    fn rooms(d: *Draft) []Node {
        return d.room_buf[0..d.room_len];
    }

    fn draw(d: *Draft, seed: u64, attempt: u64) void {
        d.seed = seed;
        d.rng = .init(attempt);
        d.room_len = 0;
        d.open_len = 0;
        d.cells = @splat(null);
        d.plans = @splat(.{});
        const x = d.rng.sign() * lo[0];
        const start: Pos = .{ .x = x, .y = d.rng.between(-4, 5) };
        d.planRing(0, start, start);
        _ = d.create(start, 0, .normal);
        // Each room is opened once.
        for (0..max_draft) |_| {
            if (d.open_len == 0) break;
            const k = d.rng.below(@intCast(d.open_len));
            const id = d.open[k];
            std.mem.copyForwards(u16, d.open[k .. d.open_len - 1], d.open[k + 1 .. d.open_len]);
            d.open_len -= 1;
            d.settle(id);
        }
    }

    fn flaws(d: *Draft) f32 {
        const core = first(d.rooms(), .core);
        const gen = first(d.rooms(), .generator);
        var a: Walk = undefined;
        var b: Walk = undefined;
        route(d.rooms(), 0, core.id, &a);
        route(d.rooms(), 0, gen.id, &b);
        var shared: i32 = 0;
        for (a.slice()) |r| shared += @intFromBool(std.mem.findScalar(u16, b.slice(), r) != null);
        const detour = 10 * (off(a.hops(), min_route, max_route) + off(b.hops(), min_route, max_route));
        return math.float(detour) + math.float(off(@intCast(d.room_len), min_rooms, max_rooms)) * 0.5 +
            math.float(@max(0, min_loops - loops(d.rooms()))) + math.float(5 * @max(0, shared - max_shared)) +
            20 * @max(0, heading(d.rooms()) - max_heading);
    }

    fn off(v: i32, least: i32, most: i32) i32 {
        return @max(0, @max(least - v, v - most));
    }

    fn planRing(d: *Draft, ring: u8, entry: Pos, portal: ?Pos) void {
        const p = &d.plans[ring];
        p.* = .{ .planned = true, .extras = extra_budget[ring] };
        const none: Set = .empty;
        if (portal) |at| p.portal = at else {
            var anchors: Pool = .{};
            var y = -lo[ring] + 1;
            while (y < lo[ring]) : (y += 1) for ([2]i32{ lo[ring], -lo[ring] }) |x| {
                const covers = footprint(.{ .x = x, .y = y });
                if (!has(&covers, entry)) anchors.add(.{ .x = x, .y = y });
            };
            const dist = distances(p, ring, entry, &none);
            p.portal = d.pick(&dist, anchors.slice(), 5, 8);
        }
        p.hall = footprint(p.portal);

        var free: Pool = .{};
        var y = -hi[ring];
        while (y <= hi[ring]) : (y += 1) {
            var x = -hi[ring];
            while (x <= hi[ring]) : (x += 1) {
                const c: Pos = .{ .x = x, .y = y };
                if (c.ring() == ring and !c.eql(entry) and !has(&p.hall, c)) free.add(c);
            }
        }
        if (ring == 0) {
            const away = d.rng.sign();
            var there: Pool = .{};
            var kept: usize = 0;
            for (free.slice()) |c| {
                const up = (c.y - entry.y) * away;
                if (up > 6 and c.x * std.math.sign(entry.x) > 6) there.add(c);
                if (up > 1) continue;
                free.buf[kept] = c;
                kept += 1;
            }
            free.len = kept;
            const dist = distances(p, ring, entry, &none);
            d.generator = d.pick(&dist, there.slice(), 15, 20);
        }

        const avoid_portal = if (portal == null) &p.hall else &none;
        const to_vault = distances(p, ring, entry, avoid_portal);
        p.vault = d.pick(&to_vault, free.slice(), 7, 10);
        free.remove(p.vault);
        d.join(p, ring, entry, p.vault, avoid_portal);
        d.join(p, ring, p.vault, p.portal, &none);

        var sealed: Set = .empty;
        sealed.set(indexOf(p.vault));
        const to_key = distances(p, ring, entry, &sealed);
        p.key = d.pick(&to_key, free.slice(), 5, 8);
        d.join(p, ring, entry, p.key, &sealed);
        if (ring == 0) d.join(p, ring, entry, d.generator, &sealed);
    }

    /// The cell whose distance lies closest to a range. Shuffles the pool.
    fn pick(d: *Draft, dist: *const Distances, pool: []Pos, least: i32, most: i32) Pos {
        d.rng.shuffle(Pos, pool);
        var best = pool[0];
        var err: i32 = far;
        for (pool) |c| {
            const v = dist[indexOf(c)];
            const e = if (v == far) 10_000 else off(v, least, most);
            if (e >= err) continue;
            err = e;
            best = c;
        }
        return best;
    }

    /// Plans a winding path between two cells of a ring.
    fn join(d: *Draft, plan: *Plan, ring: u8, from: Pos, to: Pos, avoid: *const Set) void {
        var cost: [cell_count]f32 = @splat(std.math.inf(f32));
        var prev: [cell_count]Pos = undefined;
        var frontier: Frontier = .{};
        cost[indexOf(from)] = 0;
        frontier.push(.{ .at = from, .cost = 0 });
        for (0..frontier.buf.len) |_| {
            const item = frontier.pop() orelse break;
            const c = item.at;
            if (c.eql(to)) break;
            if (item.cost > cost[indexOf(c)]) continue;
            for (sides) |s| {
                const n = c.step(s);
                if (n.ring() != ring or has(avoid, n) or plan.walled(c, s)) continue;
                const reached = item.cost + d.rng.range(0.6, 1.6);
                if (cost[indexOf(n)] <= reached) continue;
                cost[indexOf(n)] = reached;
                prev[indexOf(n)] = c;
                frontier.push(.{ .at = n, .cost = reached });
            }
        }
        var path: Path = .{};
        var c = to;
        for (0..cell_count) |_| {
            path.buf[path.len] = c;
            path.len += 1;
            if (c.eql(from)) break;
            c = prev[indexOf(c)];
        }
        plan.addPath(&path);
    }

    fn reserved(d: *const Draft, p: *const Plan, c: Pos) bool {
        return has(&p.hall, c) or c.eql(p.vault) or c.eql(p.key) or c.eql(d.generator);
    }

    fn create(d: *Draft, c: Pos, ring: u8, wanted: Kind) u16 {
        var kind = wanted;
        var x = c.x;
        var y = c.y;
        var cw: i32 = 1;
        var ch: i32 = 1;
        if (ring == ring_count) kind = .core else {
            const p = &d.plans[ring];
            if (has(&p.hall, c)) kind = .portal else if (c.eql(p.vault)) kind = .vault else if (c.eql(p.key)) kind = .security else if (c.eql(d.generator)) kind = .generator;
            if (kind == .portal) {
                x = if (p.portal.x < 0) p.portal.x - portal_w + 1 else p.portal.x;
                y = p.portal.y - portal_h + 1;
                cw = portal_w;
                ch = portal_h;
            } else if (kind == .normal) {
                const size = d.pickSize();
                const ox = c.x - d.rng.between(0, size.w);
                const oy = c.y - d.rng.between(0, size.h);
                if (d.fits(p, ring, ox, oy, size)) {
                    x = ox;
                    y = oy;
                    cw = size.w;
                    ch = size.h;
                }
            }
        }
        const id: u16 = @intCast(d.room_len);
        d.room_len += 1;
        d.room_buf[id] = .{
            .id = id,
            .x = x,
            .y = y,
            .cw = @intCast(cw),
            .ch = @intCast(ch),
            .ring = ring,
            .kind = kind,
            .theme = d.pickTheme(x, y, kind),
        };
        d.open[d.open_len] = id;
        d.open_len += 1;
        for (0..max_exits) |i| d.cells[indexOf(d.room_buf[id].cell(i) orelse break)] = id;
        return id;
    }

    fn pickSize(d: *Draft) Size {
        const total = comptime blk: {
            var t: f32 = 0;
            for (sizes) |s| t += s.weight;
            break :blk t;
        };
        var r = d.rng.range(0, total);
        for (sizes) |s| {
            if (r < s.weight) return s;
            r -= s.weight;
        }
        return sizes[0];
    }

    fn fits(d: *const Draft, p: *const Plan, ring: u8, ox: i32, oy: i32, size: Size) bool {
        var y = oy;
        while (y < oy + size.h) : (y += 1) {
            var x = ox;
            while (x < ox + size.w) : (x += 1) {
                const o: Pos = .{ .x = x, .y = y };
                if (o.ring() != ring or d.cells[indexOf(o)] != null or d.reserved(p, o)) return false;
            }
        }
        return true;
    }

    fn pickTheme(d: *Draft, x: i32, y: i32, kind: Kind) Theme {
        switch (kind) {
            .normal, .cache, .portal => {},
            else => return .base,
        }
        if (sample(d.seed ^ 0xBA5E, math.float(x) / 2.2, math.float(y) / 2.2) > 0.7) return .base;
        if (sample(d.seed ^ 0x7E1A, math.float(x) / 2.6, math.float(y) / 2.6) > 0.7) return .unox_vein;
        const weights = [_]f32{ 28, 22, 18, 18, 14 };
        var r = d.rng.range(0, 100);
        for (weights, [_]Theme{ .cavern, .fungal, .flooded, .ice, .magma }) |w, t| {
            if (r < w) return t;
            r -= w;
        }
        return .cavern;
    }

    fn sample(seed: u64, x: f32, y: f32) f32 {
        var n: Noise = .init(seed);
        return n.at(x, y);
    }

    /// Settles a room's doors and creates its neighbours. Doors never change afterwards.
    fn settle(d: *Draft, id: u16) void {
        const room = &d.room_buf[id];
        if (room.ring < ring_count) {
            const p = &d.plans[room.ring];
            for (0..max_exits) |i| {
                const c = room.cell(i) orelse break;
                for (sides) |s| {
                    if (!p.joins(c, s)) continue;
                    const locked = c.eql(p.vault) or c.step(s).eql(p.vault);
                    d.connect(id, c, s, .normal, if (locked) keyOf(room.ring) else .none, false);
                }
            }
            if (room.kind == .portal) d.connect(id, p.portal, if (room.x > 0) .left else .right, .normal, keyOf(room.ring), false);
            if (room.kind == .normal or room.kind == .portal) d.addExtras(id, p);
        }
        room.settled = true;
    }

    fn addExtras(d: *Draft, id: u16, p: *Plan) void {
        const room = &d.room_buf[id];
        for (0..max_exits) |i| {
            const c = room.cell(i) orelse break;
            for (sides) |s| {
                const o = c.step(s);
                if (o.ring() != room.ring or d.reserved(p, o) or p.walled(c, s)) continue;
                if (d.cells[indexOf(o)]) |other| {
                    const n = &d.room_buf[other];
                    if (other != id and !n.settled and n.kind == .normal and d.rng.chance(0.45)) d.connect(id, c, s, .normal, .none, false);
                    continue;
                }
                if (p.extras <= 0 or !d.rng.chance(0.3)) continue;
                p.extras -= 1;
                if (!(s.isWall() and !has(&p.on_path, o) and d.rng.chance(0.5))) {
                    d.connect(id, c, s, .normal, .none, false);
                    continue;
                }
                const r = d.rng.float();
                if (r < 0.35) {
                    d.connect(id, c, s, .cache, .none, true);
                } else {
                    d.connect(id, c, s, .cache, keyOf(@intCast(d.rng.between(room.ring, ring_count))), false);
                }
            }
        }
    }

    fn connect(d: *Draft, id: u16, c: Pos, s: Side, kind: Kind, gate: Ability, secret: bool) void {
        const room = &d.room_buf[id];
        for (room.exits()) |e| {
            if (e.side == s and e.cell.eql(c)) return;
        }
        const o = c.step(s);
        const there = d.cells[indexOf(o)];
        if (there == id) return;
        const ring = o.ring().?;
        if (ring < ring_count and !d.plans[ring].planned) d.planRing(ring, o, null);
        const other = there orelse d.create(o, ring, kind);
        const n = &d.room_buf[other];
        if (n.settled) return;
        for ([_]*Node{ room, n }, [_]Exit{
            .{ .side = s, .cell = c, .neighbor = other, .gate = gate, .secret = secret },
            .{ .side = s.opposite(), .cell = o, .neighbor = id, .gate = gate, .secret = secret },
        }) |r, e| {
            r.exit_buf[r.exit_len] = e;
            r.exit_len += 1;
        }
    }
};

/// Rooms passed on a walk, both ends included.
pub const Walk = struct {
    buf: [max_draft]u16,
    len: usize,

    pub fn slice(w: *const Walk) []const u16 {
        return w.buf[0..w.len];
    }

    pub fn hops(w: *const Walk) i32 {
        return @as(i32, @intCast(w.len)) - 1;
    }
};

/// The shortest walk between two rooms, counting every door as open. It runs from `to` back to `from`.
pub fn route(rooms: []const Node, from: u16, to: u16, out: *Walk) void {
    var prev: [max_draft]?u16 = @splat(null);
    var queue: [max_draft]u16 = undefined;
    prev[from] = from;
    queue[0] = from;
    var head: usize = 0;
    var tail: usize = 1;
    while (head < tail and queue[head] != to) : (head += 1) {
        for (rooms[queue[head]].exits()) |e| {
            if (prev[e.neighbor] != null) continue;
            prev[e.neighbor] = queue[head];
            queue[tail] = e.neighbor;
            tail += 1;
        }
    }
    out.len = 0;
    var c = to;
    for (0..rooms.len) |_| {
        out.buf[out.len] = c;
        out.len += 1;
        if (c == from) return;
        c = prev[c].?;
    }
}

pub fn loops(rooms: []const Node) i32 {
    var doors: i32 = 0;
    for (rooms) |*r| doors += r.exit_len;
    return @divTrunc(doors, 2) - @as(i32, @intCast(rooms.len)) + 1;
}

/// How alike the straight-line headings of the core and the generator are, as a cosine.
pub fn heading(rooms: []const Node) f32 {
    const core = first(rooms, .core);
    const gen = first(rooms, .generator);
    const ax = math.float(core.x - rooms[0].x);
    const ay = math.float(core.y - rooms[0].y);
    const bx = math.float(gen.x - rooms[0].x);
    const by = math.float(gen.y - rooms[0].y);
    return (ax * bx + ay * by) / @sqrt((ax * ax + ay * ay) * (bx * bx + by * by));
}

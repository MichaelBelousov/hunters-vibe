//! A trial format for rooms with very many players. Everyone is sent the same picture: a few bits for each player, in
//! the order they joined, so nobody needs an id. A shot is only which gun fired and an angle, listed with whoever fired
//! it since the last picture. Which guns there are is news, so a picture only has to number them. The angle is where a
//! single bullet really goes, or the middle of a spray, whose pattern follows from the seed that everyone has. Clients
//! fly bullets themselves from where that player is. They also work out health and animation, and are put right about each
//! player once a second. What they cannot work out follows as events: explosions, lightning, blades, dashes, shots that
//! nobody aimed, and who starts or stops burning. Deaths and changed tiles, fire among them, are news as well, which is
//! sent again to whoever missed it.
const std = @import("std");
const protocol = @import("udp").protocol;
const sim = @import("sim");
const WeaponType = sim.defs.WeaponType;

const Swarm = @This();

/// The aim of those who are not shooting, just to hold their weapons right.
const idle_bits = 3;
const health_bits = 7;
/// Picture numbers start over here. Divides by every possible number of pictures a second.
const wrap = 65_520;
const anim_bits = 3;
const status_bits = @bitSizeOf(Status);
const beat_size = health_bits + anim_bits + status_bits;
/// The reach of an explosion or a pulse, in pixels.
const radius_bits = 8;
/// Kind, picture, part, number of parts, first player, number of players, number of events, number of guns.
const header = 1 + 2 + 1 + 1 + 2 + 2 + 2 + 1;
/// Kind, picture, part, number of deaths, number of tiles, number of guns.
const news_header = 1 + 2 + 1 + 2 + 2 + 1;
/// What only the receiver needs, to predict its own movement. In the first part.
pub const own_size = size: {
    var buf: [256]u8 = undefined;
    break :size writeOwn(&buf, 0, &.{}, 0, 0);
};
pub const max_parts = 64;
pub const max_news_parts = 16;
const angle_bits = sim.combat.angle_bits;
const speed_bits = 10;

pub const Status = packed struct(u4) { burning: bool = false, wet: bool = false, stunned: bool = false, frozen: bool = false };
pub const Circle = struct { at: sim.Vec2, radius: f32 };
pub const Line = struct { from: sim.Vec2, to: sim.Vec2 };

/// Something that happened since the last picture. A client that misses it only misses the sight of it.
pub const Event = union(enum) {
    explosion: Circle,
    fireball: Circle,
    pulse: Circle,
    tracer: Line,
    arc: Line,
    beam: Line,
    frost: Line,
    slash: Line,
    teleport: sim.Vec2,
    /// Goes wherever chance had it, which nobody could work out.
    shot: struct { at: sim.Vec2, kind: sim.entity.ShotKind, angle: f32, speed: f32 },
    /// In one of eight directions. Nothing hurts them until it is over.
    dash: struct { who: u16, way: u3 },
    status: struct { who: u16, now: Status },

    const shot_kind_bits = bitsFor(@typeInfo(sim.entity.ShotKind).@"enum".field_names.len);
    const Kind = std.meta.Tag(Event);
    const kind_bits = bitsFor(@typeInfo(Event).@"union".field_names.len);

    fn size(e: *const Event, s: Shape) usize {
        const place = @as(usize, s.x_bits) + s.y_bits;
        return kind_bits + switch (e.*) {
            .explosion, .fireball, .pulse => place + radius_bits,
            .tracer, .arc, .beam, .frost, .slash => 2 * place,
            .teleport => place,
            .shot => place + shot_kind_bits + angle_bits + speed_bits,
            .dash => @as(usize, s.who_bits) + 3,
            .status => @as(usize, s.who_bits) + status_bits,
        };
    }
};

pub const Tile = struct { at: u16, cell: u16 };

pub const Shot = struct {
    player: u16,
    weapon: WeaponType,
    angle: f32,

    pub fn before(_: void, a: Shot, b: Shot) bool {
        return a.player < b.player;
    }
};

/// The kinds of guns fired in a room so far. Only grows, so a number keeps its meaning.
pub const Guns = struct {
    buf: [sim.defs.count(WeaponType)]WeaponType = undefined,
    len: u8 = 0,

    pub fn slice(g: *const Guns) []const WeaponType {
        return g.buf[0..g.len];
    }

    /// Returns whether it is new.
    pub fn add(g: *Guns, w: WeaponType) bool {
        if (std.mem.findScalar(WeaponType, g.slice(), w) != null) return false;
        g.buf[g.len] = w;
        g.len += 1;
        return true;
    }
};

pub const Body = struct {
    pos: sim.Vec2,
    /// That of the last shot, if there was one.
    aim: f32,
    health: f32,
    anim: u8,
    status: Status = .{},
};

/// Widths that depend on the room, which both sides know.
pub const Shape = struct {
    x_bits: u5,
    y_bits: u5,
    who_bits: u5,
    tile_bits: u5,
    /// In how many pictures everyone's health comes round.
    beat: usize,

    /// Positions to the nearest pixel.
    pub fn init(w: f32, h: f32, players: usize, beat: usize) Shape {
        return .{
            .x_bits = bitsFor(@intFromFloat(w)),
            .y_bits = bitsFor(@intFromFloat(h)),
            .who_bits = bitsFor(players),
            .tile_bits = bitsFor(@intFromFloat(w * h / (sim.grid.tile * sim.grid.tile))),
            .beat = beat,
        };
    }

    fn size(s: Shape, shots: usize, gun_bits: usize, beat: bool) usize {
        const aim: usize = if (shots == 0) idle_bits else shots * (1 + gun_bits + angle_bits);
        return @as(usize, s.x_bits) + s.y_bits + aim + 1 + if (beat) @as(usize, beat_size) else 0;
    }

    fn isBeat(s: Shape, picture: u32, player: usize) bool {
        return player % s.beat == picture % wrap % s.beat;
    }
};

/// Enough for every value below `n`.
fn bitsFor(n: usize) u5 {
    return @intCast(std.math.log2_int_ceil(usize, @max(1, n)));
}

pub const Bits = struct {
    buf: []u8,
    at: usize = 0,

    pub fn put(b: *Bits, value: u32, width: u5) void {
        for (0..width) |i| {
            const bit: u8 = @truncate(value >> @intCast(i) & 1);
            const byte = &b.buf[b.at / 8];
            if (b.at % 8 == 0) byte.* = 0;
            byte.* |= bit << @intCast(b.at % 8);
            b.at += 1;
        }
    }

    pub fn take(b: *Bits, width: u5) error{Truncated}!u32 {
        if (b.left() < width) return error.Truncated;
        var value: u32 = 0;
        for (0..width) |i| {
            value |= @as(u32, b.buf[b.at / 8] >> @intCast(b.at % 8) & 1) << @intCast(i);
            b.at += 1;
        }
        return value;
    }

    fn left(b: *const Bits) usize {
        return b.buf.len * 8 - b.at;
    }

    fn stepOf(angle: f32, width: u5) u32 {
        const steps: f32 = @floatFromInt(@as(u32, 1) << width);
        const step: u32 = @intFromFloat(@round(@mod(angle / std.math.tau, 1) * steps));
        return step & ((@as(u32, 1) << width) - 1);
    }

    fn angleOf(step: u32, width: u5) f32 {
        return @as(f32, @floatFromInt(step)) / @as(f32, @floatFromInt(@as(u32, 1) << width)) * std.math.tau;
    }

    fn putPlace(b: *Bits, s: Shape, p: sim.Vec2) void {
        for ([_]f32{ p.x, p.y }, [_]u5{ s.x_bits, s.y_bits }) |v, width| {
            const top: f32 = @floatFromInt((@as(u32, 1) << width) - 1);
            b.put(@intFromFloat(std.math.clamp(@round(v), 0, top)), width);
        }
    }

    fn takePlace(b: *Bits, s: Shape) error{Truncated}!sim.Vec2 {
        const x: f32 = @floatFromInt(try b.take(s.x_bits));
        return .init(x, @floatFromInt(try b.take(s.y_bits)));
    }

    fn putEvent(b: *Bits, s: Shape, e: *const Event) void {
        b.put(@backingInt(std.meta.activeTag(e.*)), Event.kind_bits);
        switch (e.*) {
            .explosion, .fireball, .pulse => |c| {
                b.putPlace(s, c.at);
                b.put(@intFromFloat(std.math.clamp(@round(c.radius), 0, (1 << radius_bits) - 1)), radius_bits);
            },
            .tracer, .arc, .beam, .frost, .slash => |l| {
                b.putPlace(s, l.from);
                b.putPlace(s, l.to);
            },
            .teleport => |at| b.putPlace(s, at),
            .shot => |o| {
                b.putPlace(s, o.at);
                b.put(@backingInt(o.kind), Event.shot_kind_bits);
                b.put(stepOf(o.angle, angle_bits), angle_bits);
                b.put(@intFromFloat(std.math.clamp(@round(o.speed), 0, (1 << speed_bits) - 1)), speed_bits);
            },
            .dash => |d| {
                b.put(d.who, s.who_bits);
                b.put(d.way, 3);
            },
            .status => |c| {
                b.put(c.who, s.who_bits);
                b.put(@as(u4, @bitCast(c.now)), status_bits);
            },
        }
    }

    fn takeEvent(b: *Bits, s: Shape) error{ Truncated, Nonsense }!Event {
        const kind = std.enums.fromInt(Event.Kind, try b.take(Event.kind_bits)) orelse return error.Nonsense;
        switch (kind) {
            inline .explosion, .fireball, .pulse => |k| {
                const at = try b.takePlace(s);
                return @unionInit(Event, @tagName(k), .{ .at = at, .radius = @floatFromInt(try b.take(radius_bits)) });
            },
            inline .tracer, .arc, .beam, .frost, .slash => |k| {
                const from = try b.takePlace(s);
                return @unionInit(Event, @tagName(k), .{ .from = from, .to = try b.takePlace(s) });
            },
            .teleport => return .{ .teleport = try b.takePlace(s) },
            .shot => {
                const at = try b.takePlace(s);
                const what = std.enums.fromInt(sim.entity.ShotKind, try b.take(Event.shot_kind_bits)) orelse return error.Nonsense;
                const angle = angleOf(try b.take(angle_bits), angle_bits);
                return .{ .shot = .{ .at = at, .kind = what, .angle = angle, .speed = @floatFromInt(try b.take(speed_bits)) } };
            },
            .dash => {
                const who: u16 = @intCast(try b.take(s.who_bits));
                return .{ .dash = .{ .who = who, .way = @intCast(try b.take(3)) } };
            },
            .status => {
                const who: u16 = @intCast(try b.take(s.who_bits));
                return .{ .status = .{ .who = who, .now = @bitCast(@as(u4, @intCast(try b.take(status_bits)))) } };
            },
        }
    }
};

parts: [max_parts][protocol.max_packet]u8 = undefined,
lens: [max_parts]usize = undefined,
len: usize = 0,
/// How much of the last picture was for bullets, for putting health and animation right, and for events.
bullet_bits: u64 = 0,
beat_bits: u64 = 0,
event_bits: u64 = 0,
bits: u64 = 0,

news: [max_news_parts][protocol.max_packet]u8 = undefined,
news_lens: [max_news_parts]usize = undefined,

/// Draws the picture that everyone gets. Fails if it takes more than `max_parts` packets.
/// `shots` are in the order of the players.
pub fn write(s: *Swarm, shape: Shape, picture: u32, bodies: []const Body, shots: []const Shot, guns: *const Guns, events: []const Event) error{TooLarge}!void {
    const gun_bits = bitsFor(guns.len);
    var fired: usize = 0;
    var next: usize = 0;
    var told: usize = 0;
    s.len = 0;
    s.bits = 0;
    s.bullet_bits = 0;
    s.beat_bits = 0;
    s.event_bits = 0;
    while (next < bodies.len or told < events.len) : (s.len += 1) {
        if (s.len == max_parts) return error.TooLarge;
        const at: usize = header + if (s.len == 0) @as(usize, own_size) else 0;
        var b: Bits = .{ .buf = s.parts[s.len][at..] };
        const first = next;
        while (next < bodies.len) : (next += 1) {
            const p = &bodies[next];
            const from = fired;
            while (fired < shots.len and shots[fired].player == next) fired += 1;
            const mine = shots[from..fired];
            if (b.left() < shape.size(mine.len, gun_bits, shape.isBeat(picture, next))) {
                fired = from;
                break;
            }
            b.putPlace(shape, p.pos);
            const placed = b.at;
            for (mine) |shot| {
                b.put(1, 1);
                b.put(@intCast(std.mem.findScalar(WeaponType, guns.slice(), shot.weapon).?), gun_bits);
                b.put(Bits.stepOf(shot.angle, angle_bits), angle_bits);
            }
            b.put(0, 1);
            s.bullet_bits += b.at - placed;
            if (mine.len == 0) b.put(Bits.stepOf(p.aim, idle_bits), idle_bits);
            if (!shape.isBeat(picture, next)) continue;
            // Only the dead have none.
            b.put(@intFromFloat(@ceil(std.math.clamp(p.health, 0, 1) * ((1 << health_bits) - 1))), health_bits);
            b.put(p.anim, anim_bits);
            b.put(@as(u4, @bitCast(p.status)), status_bits);
            s.beat_bits += beat_size;
        }
        const first_event = told;
        const events_at = b.at;
        while (next == bodies.len and told < events.len and b.left() >= events[told].size(shape)) : (told += 1) b.putEvent(shape, &events[told]);
        s.event_bits += b.at - events_at;
        var w: protocol.Writer = .{ .buf = &s.parts[s.len] };
        w.tag(protocol.Tell.state);
        w.int(u16, @intCast(picture % wrap));
        w.int(u8, @intCast(s.len));
        w.int(u8, 0);
        w.int(u16, @intCast(first));
        w.int(u16, @intCast(next - first));
        w.int(u16, @intCast(told - first_event));
        w.int(u8, guns.len);
        s.lens[s.len] = at + (std.math.divCeil(usize, b.at, 8) catch unreachable);
        s.bits += b.at;
    }
    for (s.parts[0..s.len]) |*p| p[4] = @intCast(s.len);
}

/// Writes what must not be missed since the last picture, and returns how many packets that takes. `guns` are all there
/// are if that changed, and otherwise none.
pub fn writeNews(s: *Swarm, shape: Shape, picture: u32, guns: []const WeaponType, deaths: []const u16, tiles: []const Tile) error{TooLarge}!usize {
    var dead: usize = 0;
    var changed: usize = 0;
    var n: usize = 0;
    while (dead < deaths.len or changed < tiles.len or (n == 0 and guns.len > 0)) : (n += 1) {
        if (n == max_news_parts) return error.TooLarge;
        var b: Bits = .{ .buf = s.news[n][news_header..] };
        const some = if (n == 0) guns else &.{};
        for (some) |g| b.put(@backingInt(g), 8);
        const first_dead = dead;
        while (dead < deaths.len and b.left() >= shape.who_bits) : (dead += 1) b.put(deaths[dead], shape.who_bits);
        const first_tile = changed;
        while (dead == deaths.len and changed < tiles.len and b.left() >= @as(usize, shape.tile_bits) + 16) : (changed += 1) {
            b.put(tiles[changed].at, shape.tile_bits);
            b.put(tiles[changed].cell, 16);
        }
        var w: protocol.Writer = .{ .buf = &s.news[n] };
        w.tag(protocol.Tell.stream);
        w.int(u16, @intCast(picture % wrap));
        w.int(u8, @intCast(n));
        w.int(u16, @intCast(dead - first_dead));
        w.int(u16, @intCast(changed - first_tile));
        w.int(u8, @intCast(some.len));
        s.news_lens[n] = news_header + (std.math.divCeil(usize, b.at, 8) catch unreachable);
    }
    return n;
}

/// `sink` needs `guns(Guns)`, `died(who)` and `tile(Tile)`.
pub fn readNews(shape: Shape, data: []const u8, sink: anytype) !void {
    var r: protocol.Reader = .{ .data = data };
    _ = try r.bytes(1 + 2 + 1);
    const deaths = try r.int(u16);
    const tiles = try r.int(u16);
    const count = try r.int(u8);
    var b: Bits = .{ .buf = @constCast(r.data) };
    var guns: Guns = .{};
    for (0..count) |_| {
        const g = std.enums.fromInt(WeaponType, try b.take(8)) orelse return error.Nonsense;
        if (!guns.add(g)) return error.Nonsense;
    }
    if (count > 0) try sink.guns(guns);
    for (0..deaths) |_| try sink.died(@intCast(try b.take(shape.who_bits)));
    for (0..tiles) |_| {
        const at: u16 = @intCast(try b.take(shape.tile_bits));
        try sink.tile(.{ .at = at, .cell = @intCast(try b.take(16)) });
    }
}

/// Reads one part of a picture into `bodies`, and hands every shot and event to `sink.shot` and `sink.event`. Health and
/// animation are left alone unless it was that player's turn, which `sink.beat` hears about. Leaves out shots from guns
/// that `guns` does not have yet.
pub fn read(shape: Shape, data: []const u8, bodies: []Body, guns: *const Guns, sink: anytype) !void {
    var r: protocol.Reader = .{ .data = data };
    _ = try r.int(u8);
    const picture = try r.int(u16);
    const index = try r.int(u8);
    _ = try r.int(u8);
    const first = try r.int(u16);
    const count = try r.int(u16);
    const events = try r.int(u16);
    const gun_bits = bitsFor(try r.int(u8));
    if (index == 0) _ = try r.bytes(own_size);
    if (@as(usize, first) + count > bodies.len) return error.Nonsense;
    var b: Bits = .{ .buf = @constCast(r.data) };
    for (bodies[first..][0..count], first..) |*p, i| {
        p.pos = try b.takePlace(shape);
        var shots: usize = 0;
        while (try b.take(1) == 1) : (shots += 1) {
            const gun = try b.take(gun_bits);
            p.aim = Bits.angleOf(try b.take(angle_bits), angle_bits);
            if (gun < guns.len) try sink.shot(.{ .player = @intCast(i), .weapon = guns.buf[gun], .angle = p.aim });
        }
        if (shots == 0) p.aim = Bits.angleOf(try b.take(idle_bits), idle_bits);
        if (!shape.isBeat(picture, i)) continue;
        p.health = @as(f32, @floatFromInt(try b.take(health_bits))) / ((1 << health_bits) - 1);
        p.anim = @intCast(try b.take(anim_bits));
        p.status = @bitCast(@as(u4, @intCast(try b.take(status_bits))));
        try sink.beat(@intCast(i));
    }
    for (0..events) |_| {
        const e = try b.takeEvent(shape);
        switch (e) {
            inline .dash, .status => |o| if (o.who >= bodies.len) return error.Nonsense,
            else => {},
        }
        try sink.event(e);
    }
}

/// Fills in what only one receiver gets, over what the one before got.
pub fn address(s: *Swarm, ack: u32, move: *const sim.MoveState, hp: f32, max_hp: f32) void {
    _ = writeOwn(s.parts[0][header..][0..own_size], ack, move, hp, max_hp);
}

fn writeOwn(buf: []u8, ack: u32, move: *const sim.MoveState, hp: f32, max_hp: f32) usize {
    var w: protocol.Writer = .{ .buf = buf };
    w.int(u32, ack);
    w.moveState(move);
    w.float(hp);
    w.float(max_hp);
    return w.len;
}

pub fn part(s: *const Swarm, i: usize) []const u8 {
    return s.parts[i][0..s.lens[i]];
}

pub fn newsPart(s: *const Swarm, i: usize) []const u8 {
    return s.news[i][0..s.news_lens[i]];
}

test "pictures over several packets come back the way they were" {
    const shape: Shape = .init(2048, 576, 1500, 20);
    var prng: std.Random.DefaultPrng = .init(3);
    const random = prng.random();
    var bodies: [1500]Body = undefined;
    for (&bodies) |*b| b.* = .{
        .pos = .init(random.float(f32) * 2047, random.float(f32) * 575),
        .aim = random.float(f32) * std.math.tau,
        .anim = random.uintLessThan(u8, 6),
        .health = random.float(f32),
        .status = @bitCast(random.int(u4)),
    };
    var guns: Guns = .{};
    for ([_]WeaponType{ .smg, .torch, .sawn_off }) |g| try std.testing.expect(guns.add(g));
    try std.testing.expect(!guns.add(.torch));
    var shots: std.ArrayList(Shot) = .empty;
    defer shots.deinit(std.testing.allocator);
    for (0..bodies.len) |i| for (0..random.uintAtMost(usize, 2)) |_| {
        try shots.append(std.testing.allocator, .{ .player = @intCast(i), .weapon = guns.buf[random.uintLessThan(usize, 3)], .angle = random.float(f32) * std.math.tau });
    };
    const at: sim.Vec2 = .init(100, 50);
    const every = [_]Event{
        .{ .explosion = .{ .at = at, .radius = 48 } },
        .{ .fireball = .{ .at = at, .radius = 62 } },
        .{ .pulse = .{ .at = at, .radius = 24 } },
        .{ .tracer = .{ .from = at, .to = .init(900, 300) } },
        .{ .arc = .{ .from = at, .to = .init(150, 60) } },
        .{ .beam = .{ .from = at, .to = .init(400, 50) } },
        .{ .frost = .{ .from = at, .to = .init(200, 50) } },
        .{ .slash = .{ .from = at, .to = .init(134, 50) } },
        .{ .teleport = at },
        .{ .shot = .{ .at = at, .kind = .ice_shard, .angle = std.math.tau / 4.0, .speed = 200 } },
        .{ .dash = .{ .who = 1499, .way = 7 } },
        .{ .status = .{ .who = 3, .now = .{ .burning = true, .frozen = true } } },
    };
    comptime std.debug.assert(every.len == @typeInfo(Event).@"union".field_names.len);
    var events: [every.len * 60]Event = undefined;
    for (&events, 0..) |*e, i| e.* = every[i % every.len];
    const Heard = struct {
        events: []const Event,
        shots: []const Shot,
        n: usize = 0,
        fired: usize = 0,

        pub fn shot(h: *@This(), s: Shot) !void {
            const want = h.shots[h.fired];
            try std.testing.expectEqual(want.player, s.player);
            try std.testing.expectEqual(want.weapon, s.weapon);
            try expectTurn(want.angle, s.angle, angle_bits);
            h.fired += 1;
        }

        pub fn beat(_: *@This(), _: u16) !void {}
        pub fn event(h: *@This(), e: Event) !void {
            try std.testing.expectEqual(h.events[h.n], e);
            h.n += 1;
        }
    };
    var got: [1500]Body = @splat(.{ .pos = .zero, .aim = 0, .health = -1, .anim = 7 });
    var s: Swarm = .{};
    // A second of them, after which everyone's health is known. The number wraps on the way.
    for (65_520..65_540) |picture| {
        try s.write(shape, @intCast(picture), &bodies, shots.items, &guns, &events);
        var heard: Heard = .{ .events = &events, .shots = shots.items };
        try std.testing.expect(s.len > 3);
        const move: sim.MoveState = .{};
        s.address(9, &move, 100, 100);
        for (0..s.len) |i| {
            try std.testing.expect(s.part(i).len <= protocol.max_packet);
            try read(shape, s.part(i), &got, &guns, &heard);
        }
        try std.testing.expectEqual(events.len, heard.n);
        try std.testing.expectEqual(shots.items.len, heard.fired);
        var next: usize = 0;
        for (&bodies, &got, 0..) |*want, *g, i| {
            try expectNear(want.pos, g.pos);
            const from = next;
            while (next < shots.items.len and shots.items[next].player == i) next += 1;
            if (from == next) try expectTurn(want.aim, g.aim, idle_bits) else try expectTurn(shots.items[next - 1].angle, g.aim, angle_bits);
        }
    }
    for (&bodies, &got) |*want, *g| {
        try std.testing.expectEqual(want.anim, g.anim);
        try std.testing.expectEqual(want.status, g.status);
        try std.testing.expectApproxEqAbs(want.health, g.health, 0.008);
    }
    const Deaf = struct {
        pub fn shot(_: @This(), _: Shot) !void {}
        pub fn beat(_: @This(), _: u16) !void {}
        pub fn event(_: @This(), _: Event) !void {}
    };
    for (0..s.part(1).len) |n| try std.testing.expectError(error.Truncated, read(shape, s.part(1)[0..n], &got, &guns, Deaf{}));
}

test "news over several packets comes back the way it was" {
    const shape: Shape = .init(2048, 576, 1500, 20);
    var deaths: [1200]u16 = undefined;
    for (&deaths, 0..) |*d, i| d.* = @intCast(i);
    var tiles: [900]Tile = undefined;
    for (&tiles, 0..) |*t, i| t.* = .{ .at = @intCast(i * 20), .cell = @intCast(i * 70) };
    const Heard = struct {
        tiles: []const Tile,
        dead: usize = 0,
        changed: usize = 0,
        known: Guns = .{},

        pub fn guns(h: *@This(), g: Guns) !void {
            h.known = g;
        }
        pub fn died(h: *@This(), who: u16) !void {
            try std.testing.expectEqual(h.dead, who);
            h.dead += 1;
        }
        pub fn tile(h: *@This(), t: Tile) !void {
            try std.testing.expectEqual(h.tiles[h.changed], t);
            h.changed += 1;
        }
    };
    var heard: Heard = .{ .tiles = &tiles };
    var s: Swarm = .{};
    const n = try s.writeNews(shape, 5, &.{ .smg, .torch }, &deaths, &tiles);
    try std.testing.expect(n > 2);
    for (0..n) |i| try readNews(shape, s.newsPart(i), &heard);
    try std.testing.expectEqualSlices(WeaponType, &.{ .smg, .torch }, heard.known.slice());
    try std.testing.expectEqual(deaths.len, heard.dead);
    try std.testing.expectEqual(tiles.len, heard.changed);
    const Deaf = struct {
        pub fn guns(_: @This(), _: Guns) !void {}
        pub fn died(_: @This(), _: u16) !void {}
        pub fn tile(_: @This(), _: Tile) !void {}
    };
    try std.testing.expectError(error.Truncated, readNews(shape, s.newsPart(n - 1)[0 .. s.news_lens[n - 1] - 1], Deaf{}));
    try std.testing.expectEqual(0, try s.writeNews(shape, 6, &.{}, &.{}, &.{}));
    try std.testing.expectEqual(1, try s.writeNews(shape, 7, &.{.smg}, &.{}, &.{}));
}

fn expectNear(a: sim.Vec2, b: sim.Vec2) !void {
    try std.testing.expectApproxEqAbs(a.x, b.x, 0.5001);
    try std.testing.expectApproxEqAbs(a.y, b.y, 0.5001);
}

fn expectTurn(a: f32, b: f32, width: u5) !void {
    const off = @mod(a - b + std.math.pi, std.math.tau) - std.math.pi;
    try std.testing.expect(@abs(off) <= std.math.pi / @as(f32, @floatFromInt(@as(u32, 1) << width)) + 0.0001);
}

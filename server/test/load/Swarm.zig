//! A trial format for rooms with very many players. Everyone is sent the same picture: a few bits for each player, in
//! the order they joined, so nobody needs an id. Bullets are only counted, by whoever fired them since the last picture.
//! A client flies them itself from where that player is, with spread drawn from a seed it can work out from the picture,
//! the player and the hand. It also works out health and animation, and is put right about each player once a second.
const std = @import("std");
const protocol = @import("udp").protocol;
const sim = @import("sim");

const Swarm = @This();

/// The aim of those who are not shooting, just to hold their weapons right.
const idle_bits = 3;
const health_bits = 7;
/// Picture numbers start over here. Divides by every possible number of pictures a second.
const wrap = 65_520;
const anim_bits = 3;
/// Kind, picture, part, number of parts, first player, number of players.
const header = 1 + 2 + 1 + 1 + 2 + 2;
/// What only the receiver needs, to predict its own movement. In the first part.
pub const own_size = size: {
    var buf: [256]u8 = undefined;
    break :size writeOwn(&buf, 0, &.{}, 0, 0);
};
pub const max_parts = 64;

pub const Body = struct {
    pos: sim.Vec2,
    aim: f32,
    /// Shots by each hand since the last picture. The aim is that of the last one.
    fired: [2]u8 = .{ 0, 0 },
    health: f32,
    anim: u8,

    pub fn shoots(b: *const Body) bool {
        return b.fired[0] + b.fired[1] > 0;
    }
};

/// Widths that depend on the room, which both sides know.
pub const Shape = struct {
    x_bits: u5,
    y_bits: u5,
    fired_bits: u5,
    /// The aim of those who are shooting. Bullets fly along the rounded aim on the server too, see `snap`.
    aim_bits: u5,
    /// In how many pictures everyone's health comes round.
    beat: usize,

    /// Positions to the nearest pixel.
    pub fn init(w: f32, h: f32, most_fired: usize, aim_bits: u5, beat: usize) Shape {
        return .{ .x_bits = bitsFor(@intFromFloat(w)), .y_bits = bitsFor(@intFromFloat(h)), .fired_bits = bitsFor(most_fired + 1), .aim_bits = aim_bits, .beat = beat };
    }

    /// Enough for every value below `n`.
    fn bitsFor(n: usize) u5 {
        return @intCast(std.math.log2_int_ceil(usize, @max(2, n)));
    }

    pub fn mostFired(s: Shape) u8 {
        return @intCast((@as(u32, 1) << s.fired_bits) - 1);
    }

    fn most(s: Shape) usize {
        return @as(usize, s.x_bits) + s.y_bits + 1 + 2 * @as(usize, s.fired_bits) + @max(s.aim_bits, idle_bits) + health_bits + anim_bits;
    }

    /// The nearest aim that can be sent exactly.
    pub fn snap(s: Shape, angle: f32) f32 {
        return Bits.angleOf(Bits.stepOf(angle, s.aim_bits), s.aim_bits);
    }

    fn isBeat(s: Shape, picture: u32, player: usize) bool {
        return player % s.beat == picture % wrap % s.beat;
    }
};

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

    /// One bit for the many who did not shoot. For the others, which hand did, and how often if it can be more than once.
    fn putFired(b: *Bits, s: Shape, fired: [2]u8) void {
        const any = fired[0] + fired[1] > 0;
        b.put(@intFromBool(any), 1);
        if (!any) return;
        b.put(fired[0], s.fired_bits);
        if (fired[0] > 0 or s.fired_bits > 1) b.put(fired[1], s.fired_bits);
    }

    fn takeFired(b: *Bits, s: Shape) error{Truncated}![2]u8 {
        if (try b.take(1) == 0) return .{ 0, 0 };
        const left_hand: u8 = @intCast(try b.take(s.fired_bits));
        if (left_hand == 0 and s.fired_bits == 1) return .{ 0, 1 };
        return .{ left_hand, @intCast(try b.take(s.fired_bits)) };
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
};

parts: [max_parts][protocol.max_packet]u8 = undefined,
lens: [max_parts]usize = undefined,
len: usize = 0,
/// How much of the last picture was for bullets, and for putting health and animation right.
bullet_bits: u64 = 0,
beat_bits: u64 = 0,
bits: u64 = 0,

/// Draws the picture that everyone gets. Fails if it takes more than `max_parts` packets.
pub fn write(s: *Swarm, shape: Shape, picture: u32, bodies: []const Body) error{TooLarge}!void {
    var next: usize = 0;
    s.len = 0;
    s.bits = 0;
    s.bullet_bits = 0;
    s.beat_bits = 0;
    while (next < bodies.len) : (s.len += 1) {
        if (s.len == max_parts) return error.TooLarge;
        const at: usize = header + if (s.len == 0) @as(usize, own_size) else 0;
        var b: Bits = .{ .buf = s.parts[s.len][at..] };
        const first = next;
        while (next < bodies.len and b.left() >= shape.most()) : (next += 1) {
            const p = &bodies[next];
            b.putPlace(shape, p.pos);
            const placed = b.at;
            b.putFired(shape, p.fired);
            const width = if (p.shoots()) shape.aim_bits else idle_bits;
            b.put(Bits.stepOf(p.aim, width), width);
            s.bullet_bits += b.at - placed - @min(width, idle_bits);
            if (!shape.isBeat(picture, next)) continue;
            // Only the dead have none.
            b.put(@intFromFloat(@ceil(std.math.clamp(p.health, 0, 1) * ((1 << health_bits) - 1))), health_bits);
            b.put(p.anim, anim_bits);
            s.beat_bits += health_bits + anim_bits;
        }
        var w: protocol.Writer = .{ .buf = &s.parts[s.len] };
        w.tag(protocol.Tell.state);
        w.int(u16, @intCast(picture % wrap));
        w.int(u8, @intCast(s.len));
        w.int(u8, 0);
        w.int(u16, @intCast(first));
        w.int(u16, @intCast(next - first));
        s.lens[s.len] = at + (std.math.divCeil(usize, b.at, 8) catch unreachable);
        s.bits += b.at;
    }
    for (s.parts[0..s.len]) |*p| p[4] = @intCast(s.len);
}

/// Reads one part of a picture into `bodies`. Health and animation are left alone unless it was that player's turn.
pub fn read(shape: Shape, data: []const u8, bodies: []Body) error{ Truncated, Nonsense }!void {
    var r: protocol.Reader = .{ .data = data };
    _ = try r.int(u8);
    const picture = try r.int(u16);
    const index = try r.int(u8);
    _ = try r.int(u8);
    const first = try r.int(u16);
    const count = try r.int(u16);
    if (index == 0) _ = try r.bytes(own_size);
    if (@as(usize, first) + count > bodies.len) return error.Nonsense;
    var b: Bits = .{ .buf = @constCast(r.data) };
    for (bodies[first..][0..count], first..) |*p, i| {
        p.pos = try b.takePlace(shape);
        p.fired = try b.takeFired(shape);
        const width = if (p.shoots()) shape.aim_bits else idle_bits;
        p.aim = Bits.angleOf(try b.take(width), width);
        if (!shape.isBeat(picture, i)) continue;
        p.health = @as(f32, @floatFromInt(try b.take(health_bits))) / ((1 << health_bits) - 1);
        p.anim = @intCast(try b.take(anim_bits));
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

test "pictures over several packets come back the way they were" {
    for ([_]u8{ 1, 2 }) |most_fired| try expectSame(most_fired);
}

fn expectSame(most_fired: u8) !void {
    const shape: Shape = .init(2048, 576, most_fired, 7, 20);
    var prng: std.Random.DefaultPrng = .init(3);
    const random = prng.random();
    var bodies: [1500]Body = undefined;
    for (&bodies) |*b| b.* = .{
        .pos = .init(random.float(f32) * 2047, random.float(f32) * 575),
        .aim = random.float(f32) * std.math.tau,
        .fired = if (random.boolean()) .{ 0, 0 } else .{ random.uintAtMost(u8, most_fired), random.uintAtMost(u8, most_fired) },
        .anim = random.uintLessThan(u8, 6),
        .health = random.float(f32),
    };
    var got: [1500]Body = @splat(.{ .pos = .zero, .aim = 0, .health = -1, .anim = 7 });
    var s: Swarm = .{};
    // A second of them, after which everyone's health is known. The number wraps on the way.
    for (65_520..65_540) |picture| {
        try s.write(shape, @intCast(picture), &bodies);
        try std.testing.expect(s.len > 3);
        const move: sim.MoveState = .{};
        s.address(9, &move, 100, 100);
        for (0..s.len) |i| {
            try std.testing.expect(s.part(i).len <= protocol.max_packet);
            try read(shape, s.part(i), &got);
        }
        for (&bodies, &got) |*want, *g| {
            try expectNear(want.pos, g.pos);
            try std.testing.expectEqual(want.fired, g.fired);
            try expectTurn(want.aim, g.aim, if (want.shoots()) shape.aim_bits else idle_bits);
        }
    }
    for (&bodies, &got) |*want, *g| {
        try std.testing.expectEqual(want.anim, g.anim);
        try std.testing.expectApproxEqAbs(want.health, g.health, 0.008);
    }
    for (0..s.part(1).len) |n| try std.testing.expectError(error.Truncated, read(shape, s.part(1)[0..n], &got));
}

fn expectNear(a: sim.Vec2, b: sim.Vec2) !void {
    try std.testing.expectApproxEqAbs(a.x, b.x, 0.5001);
    try std.testing.expectApproxEqAbs(a.y, b.y, 0.5001);
}

fn expectTurn(a: f32, b: f32, width: u5) !void {
    const off = @mod(a - b + std.math.pi, std.math.tau) - std.math.pi;
    try std.testing.expect(@abs(off) <= std.math.pi / @as(f32, @floatFromInt(@as(u32, 1) << width)) + 0.0001);
}

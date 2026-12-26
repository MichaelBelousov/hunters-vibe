//! A trial format for rooms with very many players. Everyone is sent the same picture: a few bits for each player, in
//! the order they joined, so nobody needs an id. Bullets are only mentioned when fired. A client flies them itself from
//! where and which way they started, with spread drawn from a seed it can work out from who fired and when.
const std = @import("std");
const protocol = @import("udp").protocol;
const sim = @import("sim");

const Swarm = @This();

/// How finely directions are sent. A bullet is off by at most 1.6 pixels at the end of the longest flight.
const angle_bits = 10;
const aim_bits = 5;
const anim_bits = 3;
const health_bits = 3;
/// Tick, part, number of parts, first player, number of players, number of shots.
const header = 1 + 2 + 1 + 1 + 2 + 2 + 2;
/// What only the receiver needs, to predict its own movement. In the first part.
pub const own_size = size: {
    var buf: [256]u8 = undefined;
    break :size writeOwn(&buf, 0, &.{}, 0, 0);
};
pub const max_parts = 64;

pub const Body = struct { pos: sim.Vec2, aim: f32, anim: u8, health: f32 };
pub const Shot = struct {
    who: u16,
    hand: u1,
    /// Ticks before this picture.
    ago: u8,
    pos: sim.Vec2,
    angle: f32,
};

/// Widths that depend on the room, which both sides know.
pub const Shape = struct {
    x_bits: u5,
    y_bits: u5,
    who_bits: u5,
    ago_bits: u5,

    /// Positions to the nearest pixel.
    pub fn init(w: f32, h: f32, players: usize, interval: usize) Shape {
        return .{ .x_bits = bitsFor(@intFromFloat(w)), .y_bits = bitsFor(@intFromFloat(h)), .who_bits = bitsFor(players), .ago_bits = bitsFor(interval) };
    }

    /// Enough for every value below `n`.
    fn bitsFor(n: usize) u5 {
        return @intCast(std.math.log2_int_ceil(usize, @max(2, n)));
    }

    pub fn bodyBits(s: Shape) usize {
        return @as(usize, s.x_bits) + s.y_bits + aim_bits + anim_bits + health_bits;
    }

    pub fn shotBits(s: Shape) usize {
        return @as(usize, s.who_bits) + 1 + s.ago_bits + s.x_bits + s.y_bits + angle_bits;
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

    pub fn take(b: *Bits, width: u5) u32 {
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

    fn putTurn(b: *Bits, angle: f32, width: u5) void {
        const steps: f32 = @floatFromInt(@as(u32, 1) << width);
        const step: u32 = @intFromFloat(@round(@mod(angle / std.math.tau, 1) * steps));
        b.put(step & ((@as(u32, 1) << width) - 1), width);
    }

    fn takeTurn(b: *Bits, width: u5) f32 {
        return @as(f32, @floatFromInt(b.take(width))) / @as(f32, @floatFromInt(@as(u32, 1) << width)) * std.math.tau;
    }

    fn putPlace(b: *Bits, s: Shape, p: sim.Vec2) void {
        for ([_]f32{ p.x, p.y }, [_]u5{ s.x_bits, s.y_bits }) |v, width| {
            const top: f32 = @floatFromInt((@as(u32, 1) << width) - 1);
            b.put(@intFromFloat(std.math.clamp(@round(v), 0, top)), width);
        }
    }

    fn takePlace(b: *Bits, s: Shape) sim.Vec2 {
        const x: f32 = @floatFromInt(b.take(s.x_bits));
        return .init(x, @floatFromInt(b.take(s.y_bits)));
    }
};

parts: [max_parts][protocol.max_packet]u8 = undefined,
lens: [max_parts]usize = undefined,
len: usize = 0,

/// Draws the picture that everyone gets. Fails if it takes more than `max_parts` packets.
pub fn write(s: *Swarm, shape: Shape, tick: u32, bodies: []const Body, shots: []const Shot) error{TooLarge}!void {
    var body: usize = 0;
    var shot: usize = 0;
    s.len = 0;
    while (s.len == 0 or body < bodies.len or shot < shots.len) : (s.len += 1) {
        if (s.len == max_parts) return error.TooLarge;
        const at: usize = header + if (s.len == 0) @as(usize, own_size) else 0;
        var b: Bits = .{ .buf = s.parts[s.len][at..] };
        const first = body;
        const bodies_here = @min(bodies.len - body, b.left() / shape.bodyBits());
        for (bodies[body..][0..bodies_here]) |p| {
            b.putPlace(shape, p.pos);
            b.putTurn(p.aim, aim_bits);
            b.put(p.anim, anim_bits);
            // Only the dead have none.
            b.put(@intFromFloat(@ceil(std.math.clamp(p.health, 0, 1) * ((1 << health_bits) - 1))), health_bits);
        }
        body += bodies_here;
        const shots_here = @min(shots.len - shot, b.left() / shape.shotBits());
        for (shots[shot..][0..shots_here]) |o| {
            b.put(o.who, shape.who_bits);
            b.put(o.hand, 1);
            b.put(o.ago, shape.ago_bits);
            b.putPlace(shape, o.pos);
            b.putTurn(o.angle, angle_bits);
        }
        shot += shots_here;
        var w: protocol.Writer = .{ .buf = &s.parts[s.len] };
        w.tag(protocol.Tell.state);
        w.int(u16, @truncate(tick));
        w.int(u8, @intCast(s.len));
        w.int(u8, 0);
        w.int(u16, @intCast(first));
        w.int(u16, @intCast(bodies_here));
        w.int(u16, @intCast(shots_here));
        s.lens[s.len] = at + (std.math.divCeil(usize, b.at, 8) catch unreachable);
    }
    for (s.parts[0..s.len]) |*p| p[4] = @intCast(s.len);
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

test "a picture over several packets comes back the way it was" {
    const shape: Shape = .init(2048, 576, 700, 3);
    try std.testing.expectEqual(32, shape.bodyBits());
    var prng: std.Random.DefaultPrng = .init(3);
    const random = prng.random();
    var bodies: [700]Body = undefined;
    for (&bodies) |*b| b.* = .{
        .pos = .init(random.float(f32) * 2047, random.float(f32) * 575),
        .aim = random.float(f32) * std.math.tau,
        .anim = random.uintLessThan(u8, 6),
        .health = random.float(f32),
    };
    var shots: [900]Shot = undefined;
    for (&shots) |*o| o.* = .{
        .who = random.uintLessThan(u16, 700),
        .hand = random.int(u1),
        .ago = random.uintLessThan(u8, 3),
        .pos = .init(random.float(f32) * 2047, random.float(f32) * 575),
        .angle = (random.float(f32) - 0.5) * std.math.tau,
    };
    var s: Swarm = .{};
    try s.write(shape, 70_000, &bodies, &shots);
    const move: sim.MoveState = .{};
    s.address(9, &move, 100, 100);
    try std.testing.expect(s.len > 5);

    var body: usize = 0;
    var shot: usize = 0;
    for (0..s.len) |i| {
        const data = s.part(i);
        try std.testing.expect(data.len <= protocol.max_packet);
        try std.testing.expectEqual(s.len, data[4]);
        try std.testing.expectEqual(body, std.mem.readInt(u16, data[5..7], .little));
        const n = std.mem.readInt(u16, data[7..9], .little);
        const m = std.mem.readInt(u16, data[9..11], .little);
        var b: Bits = .{ .buf = @constCast(data[header + if (i == 0) @as(usize, own_size) else 0 ..]) };
        for (bodies[body..][0..n]) |want| {
            try expectNear(want.pos, b.takePlace(shape));
            try expectTurn(want.aim, b.takeTurn(aim_bits), aim_bits);
            try std.testing.expectEqual(want.anim, b.take(anim_bits));
            _ = b.take(health_bits);
        }
        for (shots[shot..][0..m]) |want| {
            try std.testing.expectEqual(want.who, b.take(shape.who_bits));
            try std.testing.expectEqual(want.hand, b.take(1));
            try std.testing.expectEqual(want.ago, b.take(shape.ago_bits));
            try expectNear(want.pos, b.takePlace(shape));
            try expectTurn(want.angle, b.takeTurn(angle_bits), angle_bits);
        }
        body += n;
        shot += m;
    }
    try std.testing.expectEqual(bodies.len, body);
    try std.testing.expectEqual(shots.len, shot);
}

fn expectNear(a: sim.Vec2, b: sim.Vec2) !void {
    try std.testing.expectApproxEqAbs(a.x, b.x, 0.5001);
    try std.testing.expectApproxEqAbs(a.y, b.y, 0.5001);
}

fn expectTurn(a: f32, b: f32, width: u5) !void {
    const off = @mod(a - b + std.math.pi, std.math.tau) - std.math.pi;
    try std.testing.expect(@abs(off) <= std.math.pi / @as(f32, @floatFromInt(@as(u32, 1) << width)) + 0.0001);
}

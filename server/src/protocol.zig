//! Datagram layout, little endian. Nothing is resent on request: movement is latest-wins, and everything that lasts,
//! such as tiles and bags, is repeated often enough for a lost packet to heal.
const std = @import("std");
const sim = @import("sim");

pub const version = 2;
/// Fits any path without fragmentation.
pub const max_packet = 1200;
pub const max_inputs = 16;

pub const Ask = enum(u8) { hello, input, leave, command, _ };
pub const Tell = enum(u8) { welcome, full, state, tiles, bag, dead, _ };

/// Hellos are padded to this, so a forged one never makes the server send more than it received.
pub const hello_size = 32;

/// Two coordinates within a room, to the nearest quarter pixel.
pub const Spot = packed struct(u32) {
    x: u16,
    y: u16,

    pub fn init(p: sim.Vec2) Spot {
        return .{ .x = quantize(p.x), .y = quantize(p.y) };
    }

    /// Room for shots and creatures a little outside the room.
    const margin = 256;

    fn quantize(v: f32) u16 {
        return std.math.lossyCast(u16, @round(((if (v == v) v else 0) + margin) * 4));
    }

    pub fn at(s: Spot) sim.Vec2 {
        return .init(@as(f32, @floatFromInt(s.x)) / 4 - margin, @as(f32, @floatFromInt(s.y)) / 4 - margin);
    }
};

/// A fraction in a byte. Only exactly zero, or less, is sent as zero.
pub fn fraction(v: f32) u8 {
    return std.math.lossyCast(u8, @ceil((if (v == v) v else 0) * 255));
}

pub const ent_size = 14;
pub const fx_size = 10;
pub const tile_size = 2;

/// Writes fields into a fixed buffer. Overflow is a programming error.
pub const Writer = struct {
    buf: [max_packet]u8 = undefined,
    len: usize = 0,

    pub fn int(w: *Writer, comptime T: type, v: T) void {
        std.mem.writeInt(T, w.buf[w.len..][0..@sizeOf(T)], v, .little);
        w.len += @sizeOf(T);
    }

    pub fn float(w: *Writer, v: f32) void {
        w.int(u32, @bitCast(v));
    }

    /// Leaves a byte to count into. There is always space for one after the fixed fields.
    pub fn reserve(w: *Writer) *u8 {
        w.int(u8, 0);
        return &w.buf[w.len - 1];
    }

    pub fn room(w: *const Writer) usize {
        return max_packet - w.len;
    }

    /// What anyone can see of an entity.
    pub fn ent(w: *Writer, r: *sim.Room, e: *const sim.entity.Ent) void {
        const look = e.look(r.playerOf(e));
        w.int(u16, e.id);
        w.int(u8, @backingInt(e.kind));
        w.int(u8, e.sub);
        w.int(u32, @bitCast(Spot.init(e.pos)));
        w.int(u16, @bitCast(look.flags));
        w.int(u8, look.anim);
        w.int(u8, fraction(e.hp / e.max_hp));
        w.int(u8, look.a);
        w.int(u8, look.b);
    }

    pub fn effect(w: *Writer, f: sim.entity.Fx) void {
        w.int(u8, @backingInt(f.kind));
        w.int(u8, f.p);
        w.int(u32, @bitCast(Spot.init(f.a)));
        w.int(u32, @bitCast(Spot.init(f.b)));
    }

    pub fn tile(w: *Writer, c: sim.Cell) void {
        w.int(u8, @backingInt(c.mat) | @as(u8, @intFromBool(c.fire > 0)) << 7);
        w.int(u8, @backingInt(c.fluid) << 4 | c.level);
    }

    pub fn hand(w: *Writer, held: ?*const sim.Bag.Item) void {
        const k: sim.Bag.Weapon = if (held) |i| i.weapon else .{};
        w.int(u8, std.math.lossyCast(u8, k.mag));
        w.int(u8, if (k.reload > 0) fraction(1 - k.reload / k.info().reload) else 0);
        w.int(u8, fraction(k.heat));
        w.int(u8, @intFromBool(k.overheated));
    }

    pub fn bag(w: *Writer, p: *sim.entity.Player) void {
        w.int(u32, p.abilities);
        w.int(u8, @intCast(p.bag.len));
        for (p.bag.items()) |*i| {
            for ([_]u8{ i.id, @backingInt(i.kind), i.sub, std.math.lossyCast(u8, i.count), std.math.lossyCast(u8, i.level()), fraction(i.condition()) }) |v| w.int(u8, v);
            w.int(u8, @backingInt(i.place.zone) | @as(u8, i.place.rot) << 2);
            w.int(u8, i.place.x | i.place.y << 4);
        }
        w.int(u8, p.bag.layout);
        for (0..sim.Bag.layouts) |l| for ([2]u1{ 0, 1 }) |h| {
            w.int(u8, if (p.bag.byUid(p.bag.inLayout(@intCast(l), h))) |i| i.id else 0);
        };
    }

    pub fn written(w: *const Writer) []const u8 {
        return w.buf[0..w.len];
    }

    /// Everything prediction needs to replay unacknowledged input from here.
    pub fn moveState(w: *Writer, m: *const sim.MoveState) void {
        for ([_]f32{ m.pos.x, m.pos.y, m.vel.x, m.vel.y, m.dash_dir.x, m.dash_dir.y, m.coyote, m.buffer, m.dash_time, m.dash_cool, m.drop_time }) |v| w.float(v);
        for ([_]i8{ m.face, m.wall, m.kicked }) |v| w.int(i8, v);
        w.int(u8, m.air_jumps);
        w.int(u8, @intFromBool(m.ground));
        w.int(u8, @intFromBool(m.climb));
        w.int(u16, @bitCast(m.prev));
    }
};

pub const Reader = struct {
    data: []const u8,

    pub fn int(r: *Reader, comptime T: type) error{Truncated}!T {
        if (r.data.len < @sizeOf(T)) return error.Truncated;
        defer r.data = r.data[@sizeOf(T)..];
        return std.mem.readInt(T, r.data[0..@sizeOf(T)], .little);
    }
};

test "the fullest possible bag fits one packet" {
    var p: sim.entity.Player = .{ .move = .{} };
    for (0..200) |i| _ = p.bag.add(if (i % 2 == 0) .ingredient else .weapon, if (i % 2 == 0) 0 else 1, 10, 1, 1);
    for (0..40) |_| _ = p.bag.add(.module, 1, 1, 1, 1);
    // One item for every cell there is.
    try std.testing.expect(4 + 1 + sim.Bag.max_items * 8 + 1 + sim.Bag.layouts * 2 + 1 <= max_packet);
    var w: Writer = .{};
    w.bag(&p);
    try std.testing.expectEqual(4 + 1 + p.bag.len * 8 + 1 + sim.Bag.layouts * 2, w.len);
}

test "positions survive quantizing, and nonsense does not crash it" {
    const p: sim.Vec2 = .init(511.75, -20.25);
    try std.testing.expectEqual(p, Spot.init(p).at());
    for ([_]f32{ std.math.nan(f32), std.math.inf(f32), -std.math.inf(f32), 1e30 }) |v| _ = Spot.init(.init(v, v));
}

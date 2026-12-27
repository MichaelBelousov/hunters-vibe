//! Datagram layout, little endian. Movement and everything seen in passing is latest-wins and never resent. Everything
//! that has to arrive, in order, goes through Stream.zig as messages.
const std = @import("std");
const sim = @import("sim");

pub const version = 19;
/// Fits any path without fragmentation.
pub const max_packet = 1200;
pub const max_inputs = 16;
pub const max_name = 12;
pub const max_commands = 8;
/// The longest request: a full `Ask.input`.
pub const max_ask = 1 + 4 + 8 + 4 + 1 + max_inputs * 8;

/// From a client.
pub const Ask = enum(u8) { hello, input, command, leave, _ };
/// From the server.
pub const Tell = enum(u8) { challenge, welcome, refused, state, stream };
/// Within the stream, after a 16 bit length.
pub const Message = enum(u8) { new_run, room, tiles, bag, map, marker, roster, text, notice, claimed, died, victory, radar };
pub const Refusal = enum(u8) { version, full };

/// What a client proves who it is with, or zeros.
pub const token_size = 16;
/// Hellos are padded to this, so a forged one never makes the server send more than it received.
pub const hello_size = 48;

/// A fraction in a byte. Only exactly zero, or less, is sent as zero.
pub fn fraction(v: f32) u8 {
    return std.math.lossyCast(u8, @ceil((if (v == v) v else 0) * 255));
}

pub const ent_size = 15;
pub const fx_size = 10;
pub const tile_size = 2;
pub const blip_size = 5;

/// Writes fields into a buffer. Overflow is a programming error.
pub const Writer = struct {
    buf: []u8,
    len: usize = 0,

    pub fn int(w: *Writer, comptime T: type, v: T) void {
        std.mem.writeInt(T, w.buf[w.len..][0..@sizeOf(T)], v, .little);
        w.len += @sizeOf(T);
    }

    pub fn tag(w: *Writer, v: anytype) void {
        w.int(u8, @backingInt(v));
    }

    pub fn flag(w: *Writer, v: bool) void {
        w.int(u8, @intFromBool(v));
    }

    pub fn float(w: *Writer, v: f32) void {
        w.int(u32, @bitCast(v));
    }

    pub fn text(w: *Writer, s: []const u8) void {
        w.int(u8, @intCast(s.len));
        @memcpy(w.buf[w.len..][0..s.len], s);
        w.len += s.len;
    }

    /// A cell of the world graph.
    pub fn place(w: *Writer, p: sim.World.Pos) void {
        w.int(i8, @intCast(p.x));
        w.int(i8, @intCast(p.y));
    }

    /// To the nearest sixteenth of a pixel.
    pub fn spot(w: *Writer, p: sim.Vec2) void {
        for ([_]f32{ p.x, p.y }) |v| w.int(i16, std.math.lossyCast(i16, @round((if (v == v) v else 0) * 16)));
    }

    /// Something a radar found: 0 for the unoxcyte or a player's id, and where it is in 32nds of a cell of the world graph.
    pub fn blip(w: *Writer, who: u8, at: sim.Vec2) void {
        w.int(u8, who);
        for ([_]f32{ at.x, at.y }) |v| w.int(i16, std.math.lossyCast(i16, @floor(v * 32)));
    }

    /// Leaves a byte to count into.
    pub fn reserve(w: *Writer) *u8 {
        w.int(u8, 0);
        return &w.buf[w.len - 1];
    }

    pub fn space(w: *const Writer) usize {
        return w.buf.len - w.len;
    }

    /// What anyone can see of an entity.
    pub fn ent(w: *Writer, r: *sim.Room, e: *const sim.entity.Ent) void {
        const look = e.look(r.playerOf(e));
        w.int(u16, e.id);
        w.tag(e.kind);
        w.int(u8, e.sub);
        w.spot(e.pos);
        w.int(u16, @bitCast(look.flags));
        w.int(u8, look.anim);
        w.int(u8, fraction(e.hp / e.max_hp));
        w.int(u8, std.math.lossyCast(u8, @mod(e.angle / std.math.tau, 1) * 256));
        w.int(u8, look.a);
        w.int(u8, look.b);
    }

    pub fn effect(w: *Writer, f: sim.entity.Fx) void {
        w.tag(f.kind);
        w.int(u8, f.p);
        w.spot(f.a);
        w.spot(f.b);
    }

    pub fn tile(w: *Writer, c: sim.Cell) void {
        w.int(u16, tileBits(c));
    }

    /// The whole room, as runs of up to 255 like tiles.
    pub fn tiles(w: *Writer, cells: []const sim.Cell) void {
        var i: usize = 0;
        while (i < cells.len) {
            const bits = tileBits(cells[i]);
            var run: usize = 1;
            while (run < 255 and i + run < cells.len and tileBits(cells[i + run]) == bits) run += 1;
            w.int(u8, @intCast(run));
            w.int(u16, bits);
            i += run;
        }
    }

    pub fn hand(w: *Writer, held: ?*const sim.Bag.Item) void {
        const k: sim.Bag.Weapon = if (held) |i| i.weapon else .{};
        w.int(u8, std.math.lossyCast(u8, k.mag));
        w.int(u8, if (k.reload > 0) fraction(1 - k.reload / k.info().reload) else 0);
        w.int(u8, fraction(k.heat));
        w.flag(k.overheated);
    }

    pub fn bag(w: *Writer, p: *sim.entity.Player) void {
        w.int(u32, p.abilities);
        w.int(u8, @intCast(p.bag.len));
        for (p.bag.items()) |*i| {
            for ([_]u8{ i.id, @backingInt(i.kind), i.sub, std.math.lossyCast(u8, i.count), std.math.lossyCast(u8, i.level()), fraction(i.condition()) }) |v| w.int(u8, v);
            w.tag(i.place.zone);
            for ([_]u8{ i.place.x, i.place.y, i.place.rot }) |v| w.int(u8, v);
        }
        w.int(u8, p.bag.layout);
    }

    pub fn written(w: *const Writer) []const u8 {
        return w.buf[0..w.len];
    }

    /// Everything prediction needs to replay unacknowledged input from here.
    pub fn moveState(w: *Writer, m: *const sim.MoveState) void {
        for ([_]f32{ m.pos.x, m.pos.y, m.vel.x, m.vel.y, m.dash_dir.x, m.dash_dir.y, m.coyote, m.buffer, m.dash_time, m.dash_cool, m.drop_time, m.fuel }) |v| w.float(v);
        for ([_]i8{ m.face, m.wall, m.kicked }) |v| w.int(i8, v);
        w.int(u8, m.air_jumps);
        w.flag(m.ground);
        w.flag(m.climb);
        w.flag(m.jet);
        w.flag(m.held);
        w.int(u16, @bitCast(m.prev));
    }
};

pub fn tileBits(c: sim.Cell) u16 {
    return @backingInt(c.mat) | @as(u16, @intFromBool(c.fire > 0)) << 7 | @as(u16, @backingInt(c.fluid)) << 12 | @as(u16, c.level) << 8;
}

pub const Reader = struct {
    data: []const u8,

    pub fn int(r: *Reader, comptime T: type) error{Truncated}!T {
        return std.mem.readInt(T, (try r.bytes(@sizeOf(T)))[0..@sizeOf(T)], .little);
    }

    pub fn bytes(r: *Reader, n: usize) error{Truncated}![]const u8 {
        if (r.data.len < n) return error.Truncated;
        defer r.data = r.data[n..];
        return r.data[0..n];
    }

    pub fn text(r: *Reader) error{Truncated}![]const u8 {
        return r.bytes(try r.int(u8));
    }
};

test "nonsense positions can be sent" {
    var buf: [64]u8 = undefined;
    var w: Writer = .{ .buf = &buf };
    for ([_]f32{ std.math.nan(f32), std.math.inf(f32), -std.math.inf(f32), 1e30 }) |v| w.spot(.init(v, v));
    try std.testing.expectEqual(16, w.len);
}

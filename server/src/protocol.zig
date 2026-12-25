//! Datagram layout, little endian. Movement is latest-wins, so nothing here is resent by the server.
const std = @import("std");
const sim = @import("sim");

pub const version = 1;
/// Fits any path without fragmentation.
pub const max_packet = 1200;
pub const max_inputs = 16;

pub const Ask = enum(u8) { hello, input, leave, _ };
pub const Tell = enum(u8) { welcome, full, state, _ };

/// Hellos are padded to this, so a forged one never makes the server send more than it received.
pub const hello_size = 32;

/// Another player in the room, to the nearest pixel.
pub const Spot = packed struct(u32) {
    seat: u8,
    x: u12,
    y: u12,

    pub fn init(seat: u8, p: sim.Vec2) Spot {
        return .{ .seat = seat, .x = quantize(p.x), .y = quantize(p.y) };
    }

    fn quantize(v: f32) u12 {
        return @intFromFloat(@round(std.math.clamp(if (v == v) v else 0, 0, std.math.maxInt(u12))));
    }
};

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

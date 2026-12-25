const math = @import("math.zig");

pub const Vec2 = extern struct {
    x: f32 = 0,
    y: f32 = 0,

    pub const zero: Vec2 = .{};

    pub fn init(x: f32, y: f32) Vec2 {
        return .{ .x = x, .y = y };
    }

    pub fn splat(v: f32) Vec2 {
        return .{ .x = v, .y = v };
    }

    /// The unit vector at an angle.
    pub fn polar(a: f32) Vec2 {
        return .{ .x = math.cos(a), .y = math.sin(a) };
    }

    pub fn add(a: Vec2, b: Vec2) Vec2 {
        return .{ .x = a.x + b.x, .y = a.y + b.y };
    }

    pub fn sub(a: Vec2, b: Vec2) Vec2 {
        return .{ .x = a.x - b.x, .y = a.y - b.y };
    }

    pub fn scale(a: Vec2, k: f32) Vec2 {
        return .{ .x = a.x * k, .y = a.y * k };
    }

    pub fn neg(a: Vec2) Vec2 {
        return .{ .x = -a.x, .y = -a.y };
    }

    pub fn dot(a: Vec2, b: Vec2) f32 {
        return a.x * b.x + a.y * b.y;
    }

    pub fn len(a: Vec2) f32 {
        return @sqrt(a.dot(a));
    }

    pub fn dist(a: Vec2, b: Vec2) f32 {
        return a.sub(b).len();
    }

    /// Zero for a zero vector.
    pub fn normalized(a: Vec2) Vec2 {
        const l = a.len();
        if (!(l > 0)) return .zero;
        return .{ .x = a.x / l, .y = a.y / l };
    }

    pub fn lerp(a: Vec2, b: Vec2, t: f32) Vec2 {
        return .{ .x = a.x + (b.x - a.x) * t, .y = a.y + (b.y - a.y) * t };
    }

    pub fn reflect(a: Vec2, n: Vec2) Vec2 {
        const d = 2 * a.dot(n);
        return .{ .x = a.x - d * n.x, .y = a.y - d * n.y };
    }

    pub fn angle(a: Vec2) f32 {
        return math.atan2(a.y, a.x);
    }
};

pub const Vec2 = extern struct {
    x: f32 = 0,
    y: f32 = 0,

    pub fn init(x: f32, y: f32) Vec2 {
        return .{ .x = x, .y = y };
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

    pub fn normalized(a: Vec2) Vec2 {
        const len = @sqrt(a.x * a.x + a.y * a.y);
        return .{ .x = a.x / len, .y = a.y / len };
    }
};

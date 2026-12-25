//! Smooth noise that is the same for the same seed and place.
const Rng = @import("Rng.zig");
const math = @import("math.zig");

/// Remembers the corners around the last place asked about, which neighbouring tiles share.
pub const Noise = struct {
    seed: u64,
    x: i32 = 0,
    y: i32 = 0,
    corners: ?[4]f32 = null,

    pub fn init(seed: u64) Noise {
        return .{ .seed = seed };
    }

    /// In [0, 1).
    pub fn at(n: *Noise, x: f32, y: f32) f32 {
        const ix = math.int(@floor(x));
        const iy = math.int(@floor(y));
        if (n.corners == null or n.x != ix or n.y != iy) {
            n.corners = .{ n.lattice(ix, iy), n.lattice(ix + 1, iy), n.lattice(ix, iy + 1), n.lattice(ix + 1, iy + 1) };
            n.x = ix;
            n.y = iy;
        }
        const a, const b, const c, const d = n.corners.?;
        var fx = x - math.float(ix);
        var fy = y - math.float(iy);
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
    }

    fn lattice(n: *const Noise, x: i32, y: i32) f32 {
        return @as(f32, @floatFromInt(Rng.hash(n.seed, x, y, 0) >> 40)) / (1 << 24);
    }
};

/// Octaves of noise added up, each finer and fainter.
pub fn Fractal(comptime octaves: usize) type {
    return struct {
        layers: [octaves]Noise,

        pub fn init(seed: u64) @This() {
            var f: @This() = undefined;
            for (&f.layers, 0..) |*l, i| l.* = .init(seed +% i);
            return f;
        }

        pub fn at(f: *@This(), at_x: f32, at_y: f32) f32 {
            var x = at_x;
            var y = at_y;
            var sum: f32 = 0;
            var amp: f32 = 0.5;
            var norm: f32 = 0;
            for (&f.layers) |*l| {
                sum += l.at(x, y) * amp;
                norm += amp;
                amp *= 0.5;
                x *= 2;
                y *= 2;
            }
            return sum / norm;
        }
    };
}

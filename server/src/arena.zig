//! The room everyone plays in until worlds are ported.
const std = @import("std");
const sim = @import("sim");
const Spawn = sim.Room.Spawn;

pub const w = 64;
pub const h = 36;
const floor = 27;
pub const entrance: sim.Vec2 = .init(w / 2 * sim.grid.tile, floor * sim.grid.tile);

pub fn build(gpa: std.mem.Allocator, seed: u64) !sim.Room {
    return .init(gpa, .{ .w = w, .h = h, .cells = &tiles, .spawns = &spawns, .seed = seed, .max_ents = 160 });
}

const tiles = blk: {
    @setEvalBranchQuota(100_000);
    var cells: [w * h]sim.Cell = @splat(.{});
    for (&cells, 0..) |*c, i| {
        const x = i % w;
        const y = i / w;
        if (x == 0 or x == w - 1 or y == 0 or y >= floor + 3) {
            c.mat = .bedrock;
        } else if (y >= floor) {
            if (x >= 8 and x < 16) c.* = .{ .fluid = .water, .level = 8 } else c.mat = if (x >= 50) .moss else .rock;
        } else if (y == floor - 5 and x >= 17 and x < 29) {
            c.mat = .platform;
        } else if (y >= floor - 2 and x >= 44 and x < 50) c.mat = .dirt;
    }
    break :blk cells;
};

const spawns = blk: {
    const y = floor * sim.grid.tile;
    const mob = struct {
        fn at(s: sim.defs.Species, x: f32) Spawn {
            return .{ .kind = .creature, .sub = @backingInt(s), .pos = .init(x, y) };
        }
    }.at;
    break :blk [_]Spawn{
        mob(.skitter, 440),
        mob(.skitter, 460),
        mob(.mosshorn, 150),
        mob(.bulwark, 380),
        mob(.sentry, 180),
        mob(.eel, 96),
        .{ .kind = .crate, .pos = .init(200, y) },
        .{ .kind = .flora, .sub = @backingInt(sim.defs.Flora.fire_bulb), .pos = .init(420, y) },
        .{ .kind = .flora, .sub = @backingInt(sim.defs.Flora.glow_cap), .pos = .init(310, y) },
        .{ .kind = .weapon, .sub = @backingInt(sim.defs.WeaponType.machine_gun), .pos = .init(230, y) },
        .{ .kind = .weapon, .sub = @backingInt(sim.defs.WeaponType.shotgun), .pos = .init(285, y) },
        .{ .kind = .weapon, .sub = @backingInt(sim.defs.WeaponType.napalm), .pos = .init(340, y) },
        .{ .kind = .medkit, .pos = .init(180, y - 40) },
    };
};

//! Checks that generated worlds can be won, and that seeds keep meaning the same worlds.
const std = @import("std");
const World = @import("World.zig");
const RoomBuilder = @import("RoomBuilder.zig");
const CellSim = @import("CellSim.zig");
const Rng = @import("Rng.zig");
const Room = @import("Room.zig");
const Trail = @import("Trail.zig");
const body = @import("body.zig");
const player = @import("player.zig");
const Ability = body.Ability;
const testing = std.testing;
const expect = testing.expect;

const Run = struct { won: bool, returns: u32 };

/// Explores in random order like a player would, only opening gates with keycards whose pieces were all found. The core also needs the
/// generator room to have been visited.
fn explore(w: *const World, seed: u64, forbidden: Ability) !Run {
    var rng: Rng = .init(seed);
    var have: std.EnumSet(enum { none, phase_dash, rocket_jump, power_jump, jetpack, thermal_shell, red_key, green_key, white_key, core_power }) = .initOne(.none);
    var visited: std.StaticBitSet(512) = .empty;
    visited.set(0);
    var returns: u32 = 0;
    var parts: [World.ring_count]usize = @splat(0);
    for (0..w.rooms.len) |_| {
        var pick: ?struct { from: *const World.Node, to: *const World.Node } = null;
        var n: u32 = 0;
        for (w.rooms) |*from| {
            if (!visited.isSet(from.id)) continue;
            for (from.exits()) |e| {
                const to = &w.rooms[e.neighbor];
                if (visited.isSet(e.neighbor) or !have.contains(@fromBackingInt(@intCast(@backingInt(e.gate))))) continue;
                if (to.kind == .core and !have.contains(.core_power)) continue;
                n += 1;
                if (rng.below(n) == 0) pick = .{ .from = from, .to = to };
            }
        }
        const step = pick orelse return .{ .won = false, .returns = returns };
        if (step.to.ring > step.from.ring) {
            try testing.expectEqual(.gate, step.from.kind);
            returns += 1;
        }
        visited.set(step.to.id);
        if (step.to.kind == .generator and forbidden != .core_power) have.insert(.core_power);
        if (step.to.part != null) {
            const ring = step.to.ring;
            parts[ring] += 1;
            if (parts[ring] == 3 and World.keyOf(ring) != forbidden) have.insert(@fromBackingInt(@intCast(@backingInt(World.keyOf(ring)))));
        }
        if (step.to.kind == .core) return .{ .won = true, .returns = returns };
    }
    return .{ .won = false, .returns = returns };
}

test "every world can be won, but not without every keycard and the generator" {
    for (0..150) |seed| {
        var w: World = try .init(testing.allocator, seed);
        defer w.deinit(testing.allocator);
        const run = try explore(&w, seed * 31, .none);
        try expect(run.won);
        try testing.expectEqual(3, run.returns);
        for (@backingInt(Ability.red_key)..@backingInt(Ability.core_power) + 1) |a| {
            try expect(!(try explore(&w, seed, @fromBackingInt(@intCast(a)))).won);
        }
    }
}

test "the core and the generator are long walks in different directions" {
    for (0..150) |seed| {
        var w: World = try .init(testing.allocator, seed);
        defer w.deinit(testing.allocator);
        var core: World.Walk = undefined;
        var gen: World.Walk = undefined;
        World.route(w.rooms, 0, w.find(.core).id, &core);
        World.route(w.rooms, 0, w.find(.generator).id, &gen);
        var shared: usize = 0;
        for (core.slice()) |r| shared += std.mem.count(u16, gen.slice(), &.{r});
        for ([_]i32{ core.hops(), gen.hops() }) |hops| try expect(hops >= World.min_route and hops <= World.max_route);
        try expect(shared <= World.max_shared);
        try expect(w.rooms.len >= World.min_rooms and w.rooms.len <= World.max_rooms);
        try expect(World.heading(w.rooms) <= World.max_heading);
        try expect(World.loops(w.rooms) >= World.min_loops);
    }
}

test "the generator needs no keys, vaults do, and doors agree on both sides" {
    var secrets: usize = 0;
    var starts: std.EnumSet(World.Theme) = .empty;
    for (0..150) |seed| {
        var w: World = try .init(testing.allocator, seed);
        defer w.deinit(testing.allocator);
        starts.insert(w.rooms[0].theme);
        var gates: usize = 0;
        for (w.rooms) |*n| {
            gates += @intFromBool(n.kind == .gate);
            for (n.exits()) |e| {
                secrets += @intFromBool(e.secret);
                if (n.kind == .vault) try testing.expectEqual(World.keyOf(n.ring), e.gate);
                const back = for (w.rooms[e.neighbor].exits()) |o| {
                    if (o.neighbor == n.id and o.side == e.side.opposite() and o.cell.eql(e.cell.step(e.side))) break o;
                } else return error.OneWayDoor;
                try testing.expectEqual(e.gate, back.gate);
                try expect(e.gate == .none or @backingInt(e.gate) >= @backingInt(Ability.red_key));
                try testing.expectEqual(e.secret, back.secret);
            }
        }
        try testing.expectEqual(3, gates);

        var open: std.StaticBitSet(512) = .empty;
        open.set(0);
        for (0..w.rooms.len) |_| for (w.rooms) |*n| {
            if (open.isSet(n.id)) for (n.exits()) |e| {
                if (e.gate == .none) open.set(e.neighbor);
            };
        };
        try expect(open.isSet(w.find(.generator).id));
    }
    try expect(secrets > 200);
    try testing.expectEqual(@typeInfo(World.Theme).@"enum".field_names.len, starts.count());
}

test "portals are many, spread out, and there is one close to the start that needs no card" {
    for (0..150) |seed| {
        var w: World = try .init(testing.allocator, seed);
        defer w.deinit(testing.allocator);
        var nearest: i32 = 99;
        var portals: usize = 0;
        var rings: [World.ring_count]usize = @splat(0);
        for (w.rooms) |*n| {
            if (n.kind != .portal) continue;
            portals += 1;
            rings[n.ring] += 1;
            try testing.expectEqual(1, n.cw * n.ch);
            for (n.exits()) |e| try expect(w.rooms[e.neighbor].kind != .portal);
            var walk: World.Walk = undefined;
            World.route(w.rooms, 0, n.id, &walk);
            nearest = @min(nearest, walk.hops());
        }
        errdefer std.debug.print("seed {d}: {d} portals {any}, first after {d}\n", .{ seed, portals, rings, nearest });
        try expect(nearest >= World.first_portal and nearest <= 5);
        try expect(portals >= 10 and portals <= World.max_portals);
        for (rings) |n| try expect(n >= 1);
    }
}

test "abilities and weapons are spread evenly, and pieces of a card apart" {
    for (0..60) |seed| {
        var w: World = try .init(testing.allocator, seed);
        defer w.deinit(testing.allocator);
        var prizes: i32 = 0;
        var arms: i32 = 0;
        var kinds: std.EnumSet(enum { none, phase_dash, rocket_jump, power_jump, jetpack, thermal_shell }) = .empty;
        var parts: [World.ring_count]usize = @splat(0);
        for (w.rooms) |*n| {
            prizes += @intFromBool(n.prize != .none);
            arms += @intFromBool(n.armed);
            kinds.insert(@fromBackingInt(@intCast(@backingInt(n.prize))));
            if (n.part == null) continue;
            parts[n.ring] += 1;
            for (w.rooms) |*o| try expect(o.id == n.id or o.ring != n.ring or o.part != n.part);
        }
        errdefer std.debug.print("seed {d}: {d} abilities, {d} weapons\n", .{ seed, prizes, arms });
        try testing.expectEqual(6, kinds.count());
        try testing.expectEqual(@as([World.ring_count]usize, @splat(3)), parts);
        try testing.expectEqual(13, prizes);
        try expect(arms >= 9 and arms <= 28);
    }
}

/// Runs at the cliff from many distances, jumps, and uses whatever these abilities are good for on the way up.
fn climbs(b: *const RoomBuilder, abilities: u32, rng: *Rng) bool {
    const perch = b.perch.?;
    const g = b.f.view();
    const mid: i32 = @as(i32, b.node.cliff_x) * RoomBuilder.cell_w + RoomBuilder.cell_w / 2;
    const toward = perch.x > mid;
    for (0..240) |n| {
        const back: i32 = @intCast(n % 24);
        var s: player.MoveState = .{ .pos = .init(@floatFromInt((mid + if (toward) -back else back) * 8), 27 * 8 - player.half.y) };
        const run = rng.below(70);
        const second = 15 + rng.below(15);
        const lift = n % 2 == 0;
        for (0..220) |t| {
            const up = t >= run and t < run + second;
            const again = t > run + second;
            const ahead = !lift or t < run or t > run + second + 12;
            player.step(&s, .{ .buttons = .{
                .left = ahead and !toward,
                .right = ahead and toward,
                .up = again and t < run + second + 12,
                .jump = up or again,
                .dash = again,
            } }, g, &.{}, abilities);
            if (s.ground and @abs(s.pos.x / 8 - @as(f32, @floatFromInt(perch.x))) < 8 and s.pos.y < @as(f32, @floatFromInt(perch.y * 8 + 8))) return true;
        }
    }
    return false;
}

test "nearly every world has a cliff that takes the right ability, which is to be found on the near side" {
    const b: *RoomBuilder = try .create(testing.allocator);
    defer b.destroy(testing.allocator);
    const dash = body.worn(.phase_dash, 1);
    const rocket = body.worn(.rocket_jump, 1);
    const jetpack = body.worn(.jetpack, 1);
    const other = body.worn(.power_jump, 3) | body.worn(.thermal_shell, 1);
    var first_ring: usize = 0;
    const worlds = 100;
    for (0..worlds) |seed| {
        var w: World = try .init(testing.allocator, seed);
        defer w.deinit(testing.allocator);
        for (w.rooms) |*n| {
            if (n.cliff == .none) continue;
            first_ring += @intFromBool(n.ring == 0);
            errdefer std.debug.print("seed {d} room {d} {t} {t}\n", .{ seed, n.id, n.theme, n.cliff });
            var near: usize = 0;
            const open = w.openWithout(n.ring);
            for (w.rooms) |*o| {
                if (open.isSet(o.id) and o.cliff == .none) near += @intFromBool(o.prize == .jetpack or (n.cliff == .leap and (o.prize == .phase_dash or o.prize == .rocket_jump)));
            }
            try expect(near > 0);
            if (seed >= 12) continue;
            b.build(&w, n);
            var rng: Rng = .init(seed);
            try expect(!climbs(b, other, &rng));
            try expect(climbs(b, jetpack, &rng));
            try testing.expectEqual(n.cliff == .leap, climbs(b, dash, &rng));
            try testing.expectEqual(n.cliff == .leap, climbs(b, rocket, &rng));
        }
    }
    errdefer std.debug.print("{d} of {d}\n", .{ first_ring, worlds });
    try expect(first_ring * 100 >= worlds * 95);
}

test "no dead end is for nothing, and no creature starts inside a wall" {
    const b: *RoomBuilder = try .create(testing.allocator);
    defer b.destroy(testing.allocator);
    var ends: usize = 0;
    for (0..8) |seed| {
        var w: World = try .init(testing.allocator, seed);
        defer w.deinit(testing.allocator);
        for (w.rooms) |*n| {
            errdefer std.debug.print("seed {d} room {d} {t} {t}\n", .{ seed, n.id, n.kind, n.theme });
            b.build(&w, n);
            ends += b.ends.len;
            for (b.ends.buf[0..b.ends.len]) |end| {
                const rewarded = for (b.spawns.buf[0..b.spawns.len]) |s| {
                    if (s.kind == .flora or s.kind == .lamp or s.kind == .creature) continue;
                    if (@abs(s.pos.x / 8 - @as(f32, @floatFromInt(end.x))) < 13 and @abs(s.pos.y / 8 - @as(f32, @floatFromInt(end.y))) < 3) break true;
                } else false;
                try expect(rewarded);
            }
            var r: Room = try .init(testing.allocator, b.options());
            defer r.deinit(testing.allocator);
            for (r.ents()) |*e| {
                if (e.kind == .creature) try expect(!body.overlaps(r.field.view(), e.pos, e.half));
            }
        }
    }
    try expect(ends > 1000);
}

test "every door and prize is within reach without upgrades" {
    const b: *RoomBuilder = try .create(testing.allocator);
    defer b.destroy(testing.allocator);
    for (0..12) |seed| {
        var w: World = try .init(testing.allocator, seed);
        defer w.deinit(testing.allocator);
        for (w.rooms) |*n| {
            b.build(&w, n);
            for (n.exits()) |e| {
                if (e.secret) RoomBuilder.setPlug(&b.f, n, e, .empty);
            }
            errdefer std.debug.print("seed {d} room {d} {t} {t}\n", .{ seed, n.id, n.kind, n.theme });
            try expect(b.doorsConnected());
            const door = RoomBuilder.doorTile(n, n.exits()[0]);
            b.flood.run(b.f.view(), door.x, door.y);
            for (b.spawns.buf[0..b.spawns.len]) |s| switch (s.kind) {
                .part, .lamp => |k| if (k == .part) {
                    const x: i32 = @intFromFloat(s.pos.x / 8);
                    const y: i32 = @intFromFloat(s.pos.y / 8);
                    try testing.expectEqual(n.cliff == .none, b.flood.reaches(x, y - 1) or b.flood.reaches(x - 1, y - 1));
                },
                .ability, .weapon, .portal, .generator => {
                    const x: i32 = @intFromFloat(s.pos.x / 8);
                    const y: i32 = @intFromFloat(s.pos.y / 8);
                    try expect(b.flood.reaches(x, y - 1) or b.flood.reaches(x - 1, y - 1));
                },
                else => {},
            };
        }
    }
}

test "whatever fits a corridor gets from any door of a vein to any other, and through most rooms" {
    const b: *RoomBuilder = try .create(testing.allocator);
    defer b.destroy(testing.allocator);
    const dist = try testing.allocator.alloc(u16, RoomBuilder.max_tiles);
    defer testing.allocator.free(dist);
    var ways: usize = 0;
    var open: usize = 0;
    for (0..6) |seed| {
        var w: World = try .init(testing.allocator, seed);
        defer w.deinit(testing.allocator);
        for (w.rooms) |*n| {
            b.build(&w, n);
            for (n.exits()) |e| {
                if (e.secret) RoomBuilder.setPlug(&b.f, n, e, .empty);
            }
            const from = doorCorner(b, n, n.exits()[0]) orelse return error.NoRoomAtDoor;
            var trail: Trail = .{ .dist = dist[0..b.f.cells.len] };
            trail.update(&b.f, .ooze, 1, Trail.middle(from), 0);
            for (n.exits()[1..]) |e| {
                errdefer std.debug.print("seed {d} room {d} {t} {t}\n", .{ seed, n.id, n.kind, n.theme });
                const to = doorCorner(b, n, e) orelse return error.NoRoomAtDoor;
                const connected = trail.distance(&b.f, to) != null;
                if (n.theme == .unox_vein) try expect(connected);
                ways += 1;
                open += @intFromBool(connected);
            }
        }
    }
    try expect(open * 100 > ways * 85 and open < ways);
}

fn doorCorner(b: *const RoomBuilder, n: *const World.Node, e: World.Exit) ?Trail.Step {
    const door = RoomBuilder.doorTile(n, e);
    return Trail.nearestRoomy(&b.f, Trail.middle(.{ .x = door.x, .y = door.y - 1 }), 3);
}

test "lockdowns are common in bases, and have their terminals far apart within reach" {
    const b: *RoomBuilder = try .create(testing.allocator);
    defer b.destroy(testing.allocator);
    var bases: usize = 0;
    var rigged: usize = 0;
    for (0..12) |seed| {
        var w: World = try .init(testing.allocator, seed);
        defer w.deinit(testing.allocator);
        for (w.rooms) |*n| {
            if (n.kind != .normal or n.theme != .base) continue;
            b.build(&w, n);
            bases += 1;
            const locks = b.locks.buf[0..b.locks.len];
            if (locks.len == 0) continue;
            rigged += 1;
            try expect(locks.len >= 2);
            const door = RoomBuilder.doorTile(n, n.exits()[0]);
            b.flood.run(b.f.view(), door.x, door.y);
            for (locks, 0..) |at, i| {
                try expect(b.flood.reaches(@intFromFloat(at.x / 8 - 1), @intFromFloat(at.y / 8 - 1)));
                for (locks[0..i]) |o| try expect(o.dist(at) > 70);
            }
            for (n.exits()) |e| {
                const barred = for (b.gates.buf[0..b.gates.len]) |g| {
                    const tile = RoomBuilder.doorTile(n, e);
                    if (g.ability == .clearance and g.overlaps(.init(@floatFromInt(tile.x * 8 + 4), @floatFromInt(tile.y * 8)), .init(12, 12))) break true;
                } else false;
                try expect(barred);
            }
        }
    }
    try expect(rigged * 100 > bases * 15 and rigged * 100 < bases * 50);
}

test "nothing flows in a new room, and no fluid stands in a door to somewhere dry" {
    const b: *RoomBuilder = try .create(testing.allocator);
    defer b.destroy(testing.allocator);
    for (0..12) |seed| {
        var w: World = try .init(testing.allocator, seed);
        defer w.deinit(testing.allocator);
        for (w.rooms) |*n| {
            errdefer std.debug.print("seed {d} room {d} {t} {t}\n", .{ seed, n.id, n.kind, n.theme });
            b.build(&w, n);
            for (n.exits()) |e| {
                const there = w.rooms[e.neighbor].theme;
                if (n.theme == .magma) try expect(there != .flooded and there != .ice);
                if (e.secret) continue;
                const door = RoomBuilder.doorTile(n, e);
                const c = switch (e.side) {
                    .left => b.f.at(0, door.y),
                    .right => b.f.at(b.f.w - 1, door.y),
                    .up => continue,
                    .down => b.f.at(door.x, b.f.h - 1),
                };
                try expect(c.fluid != .lava);
                if (!there.hasPuddles()) try testing.expectEqual(.none, c.fluid);
            }
            var cells: CellSim = .{};
            var rng: Rng = .init(seed);
            for (0..8) |_| try testing.expectEqual(0, cells.step(&b.f, &rng));
        }
    }
}

/// Of the graph and of every tile, gate and spawn. A change here means existing seeds now make different worlds.
const recorded: u64 = 15712978309161587972;

test "seeds make the worlds they always made" {
    const b: *RoomBuilder = try .create(testing.allocator);
    defer b.destroy(testing.allocator);
    var h: std.hash.Fnv1a_64 = .init();
    for (0..4) |seed| {
        var w: World = try .init(testing.allocator, seed);
        defer w.deinit(testing.allocator);
        for (w.rooms) |*n| {
            for ([_]i32{ n.x, n.y, n.cw, n.ch, n.ring, @backingInt(n.kind), @backingInt(n.theme), @backingInt(n.prize), @intFromBool(n.armed), n.part orelse 9, @backingInt(n.cliff) }) |v| h.update(std.mem.asBytes(&v));
            for (n.exits()) |e| {
                for ([_]i32{ e.cell.x, e.cell.y, e.neighbor, @backingInt(e.side), @backingInt(e.gate), @intFromBool(e.secret) }) |v| h.update(std.mem.asBytes(&v));
            }
            b.build(&w, n);
            h.update(std.mem.sliceAsBytes(b.f.cells));
            for (b.gates.buf[0..b.gates.len]) |g| {
                h.update(&.{@backingInt(g.ability)});
                h.update(std.mem.asBytes(&[_]f32{ g.x0, g.y0, g.x1, g.y1 }));
            }
            for (b.locks.buf[0..b.locks.len]) |at| h.update(std.mem.asBytes(&at));
            for (b.spawns.buf[0..b.spawns.len]) |s| {
                h.update(&.{ @backingInt(s.kind), s.sub, @intFromBool(s.elite) });
                h.update(std.mem.asBytes(&s.pos));
            }
        }
    }
    try testing.expectEqual(recorded, h.final());
}

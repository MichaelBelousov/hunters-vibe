//! Checks that generated worlds can be won, and that seeds keep meaning the same worlds.
const std = @import("std");
const World = @import("World.zig");
const RoomBuilder = @import("RoomBuilder.zig");
const Rng = @import("Rng.zig");
const Trail = @import("Trail.zig");
const Ability = @import("body.zig").Ability;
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
            try testing.expectEqual(.portal, step.from.kind);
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
        var portals: usize = 0;
        for (w.rooms) |*n| {
            portals += @intFromBool(n.kind == .portal);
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
        try testing.expectEqual(3, portals);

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
                .ability, .part, .weapon, .portal, .module, .generator => {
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

/// Of the graph and of every tile, gate and spawn. A change here means existing seeds now make different worlds.
const recorded: u64 = 6022467651332935144;

test "seeds make the worlds they always made" {
    const b: *RoomBuilder = try .create(testing.allocator);
    defer b.destroy(testing.allocator);
    var h: std.hash.Fnv1a_64 = .init();
    for (0..4) |seed| {
        var w: World = try .init(testing.allocator, seed);
        defer w.deinit(testing.allocator);
        for (w.rooms) |*n| {
            for ([_]i32{ n.x, n.y, n.cw, n.ch, n.ring, @backingInt(n.kind), @backingInt(n.theme), @backingInt(n.prize), @intFromBool(n.armed), n.part orelse 9 }) |v| h.update(std.mem.asBytes(&v));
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

//! Checks that generated worlds can be won, and that seeds keep meaning the same worlds.
const std = @import("std");
const World = @import("World.zig");
const RoomBuilder = @import("RoomBuilder.zig");
const Rng = @import("Rng.zig");
const Ability = @import("body.zig").Ability;
const testing = std.testing;
const expect = testing.expect;

const Run = struct { won: bool, returns: u32 };

/// Explores in random order like a player would, only opening gates with abilities already found. The core also needs the
/// generator room to have been visited.
fn explore(w: *const World, seed: u64, forbidden: Ability) !Run {
    var rng: Rng = .init(seed);
    var have: std.EnumSet(enum { none, phase_dash, grav_boots, thermal_shell, red_key, green_key, white_key, core_power }) = .initOne(.none);
    var visited: std.StaticBitSet(512) = .empty;
    visited.set(0);
    var returns: u32 = 0;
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
        if (step.to.reward != forbidden) have.insert(@fromBackingInt(@intCast(@backingInt(step.to.reward))));
        if (step.to.kind == .core) return .{ .won = true, .returns = returns };
    }
    return .{ .won = false, .returns = returns };
}

test "every world can be won, but not without each ability, key and the generator" {
    for (0..150) |seed| {
        var w: World = try .init(testing.allocator, seed);
        defer w.deinit(testing.allocator);
        const run = try explore(&w, seed * 31, .none);
        try expect(run.won);
        try testing.expectEqual(3, run.returns);
        for (@backingInt(Ability.phase_dash)..@backingInt(Ability.core_power) + 1) |a| {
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
                .ability, .weapon, .portal, .module, .generator => {
                    const x: i32 = @intFromFloat(s.pos.x / 8);
                    const y: i32 = @intFromFloat(s.pos.y / 8);
                    try expect(b.flood.reaches(x, y - 1) or b.flood.reaches(x - 1, y - 1));
                },
                else => {},
            };
        }
    }
}

/// Of the graph and of every tile, gate and spawn. A change here means existing seeds now make different worlds.
const recorded: u64 = 3762263970515651587;

test "seeds make the worlds they always made" {
    const b: *RoomBuilder = try .create(testing.allocator);
    defer b.destroy(testing.allocator);
    var h: std.hash.Fnv1a_64 = .init();
    for (0..4) |seed| {
        var w: World = try .init(testing.allocator, seed);
        defer w.deinit(testing.allocator);
        for (w.rooms) |*n| {
            for ([_]i32{ n.x, n.y, n.cw, n.ch, n.ring, @backingInt(n.kind), @backingInt(n.theme), @backingInt(n.reward) }) |v| h.update(std.mem.asBytes(&v));
            for (n.exits()) |e| {
                for ([_]i32{ e.cell.x, e.cell.y, e.neighbor, @backingInt(e.side), @backingInt(e.gate), @intFromBool(e.secret) }) |v| h.update(std.mem.asBytes(&v));
            }
            b.build(&w, n);
            h.update(std.mem.sliceAsBytes(b.f.cells));
            for (b.gates.buf[0..b.gates.len]) |g| {
                h.update(&.{@backingInt(g.ability)});
                h.update(std.mem.asBytes(&[_]f32{ g.x0, g.y0, g.x1, g.y1 }));
            }
            for (b.spawns.buf[0..b.spawns.len]) |s| {
                h.update(&.{ @backingInt(s.kind), s.sub, @intFromBool(s.elite) });
                h.update(std.mem.asBytes(&s.pos));
            }
        }
    }
    try testing.expectEqual(recorded, h.final());
}

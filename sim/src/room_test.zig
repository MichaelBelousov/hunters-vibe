//! Plays out small scenes to check that the rules do what they are meant to.
const std = @import("std");
const sim = @import("root.zig");
const Room = sim.Room;
const Bag = sim.Bag;
const Vec2 = sim.Vec2;
const Ent = sim.entity.Ent;
const Weapon = sim.defs.WeaponType;
const testing = std.testing;
const expect = testing.expect;

const w = 64;
const h = 36;
const floor = 30;
const ground: f32 = floor * sim.grid.tile;

/// A walled hall. Entities are held by id, since the room moves them around.
const Arena = struct {
    r: Room,
    lives: u32 = 0,
    seq: u32 = 0,

    fn init() !Arena {
        return .{ .r = try .init(testing.allocator, .{ .w = w, .h = h, .cells = &hall(), .seed = 3 }) };
    }

    fn hall() [w * h]sim.Cell {
        var cells: [w * h]sim.Cell = @splat(.{});
        for (&cells, 0..) |*c, i| {
            const x = i % w;
            const y = i / w;
            if (x == 0 or x == w - 1 or y == 0 or y > floor) c.mat = .bedrock else if (y == floor) c.mat = .rock;
        }
        return cells;
    }

    fn deinit(a: *Arena) void {
        a.r.deinit(testing.allocator);
    }

    /// Joins with these weapons and nothing else.
    fn join(a: *Arena, x: f32, weapons: []const Weapon) !u32 {
        a.lives += 1;
        var t: Room.Traveler = .init(a.lives, @intCast(a.lives));
        t.player.bag = .{};
        for (weapons) |k| try testing.expectEqual(0, Room.give(&t.ent, &t.player, .weapon, @backingInt(k), .{}));
        t.player.at_home = true;
        return a.r.enter(t, .init(x, ground - 10)).?.uid;
    }

    /// Stands still where it is put unless it is `awake`.
    fn beast(a: *Arena, s: sim.defs.Species, x: f32, awake: bool) u32 {
        const uid = a.r.spawnCreature(s, .init(x, ground), false).uid;
        a.r.flush();
        const e = a.get(uid).?;
        e.pos.x = x;
        e.data.creature.hidden = false;
        if (!awake) e.stun = 1000;
        return uid;
    }

    fn get(a: *Arena, uid: u32) ?*Ent {
        return a.r.resolve(.{ .uid = uid });
    }

    fn player(a: *Arena, uid: u32) *sim.entity.Player {
        return a.r.playerOf(a.get(uid).?).?;
    }

    fn act(a: *Arena, uid: u32, buttons: sim.Buttons, aim: f32) void {
        const e = a.get(uid) orelse return;
        const turns = aim / std.math.tau;
        a.seq += 1;
        _ = a.r.stepPlayer(e, .{ .seq = a.seq, .buttons = buttons, .aim = @truncate(@as(u32, @intFromFloat((turns - @floor(turns)) * 65536))) });
    }

    /// Holds the buttons for so many ticks, aiming at something for as long as it is there.
    fn hold(a: *Arena, uid: u32, buttons: sim.Buttons, target: ?u32, ticks: usize) void {
        for (0..ticks) |_| {
            var aim: f32 = 0;
            if (a.get(uid)) |me| if (target) |t| if (a.get(t)) |o| {
                aim = o.pos.sub(me.pos).angle();
            };
            a.act(uid, buttons, aim);
            a.r.tick();
        }
    }

    fn wait(a: *Arena, ticks: usize) void {
        for (0..ticks) |_| a.r.tick();
    }

    fn count(a: *Arena, kind: sim.entity.Kind, sub: ?u8) usize {
        var n: usize = 0;
        for (a.r.ents()) |*e| {
            if (e.kind == kind and (sub == null or sub.? == e.sub)) n += 1;
        }
        return n;
    }

    fn shots(a: *Arena, kind: sim.entity.ShotKind) usize {
        return a.count(.shot, @backingInt(kind));
    }

    fn fill(a: *Arena, x0: i32, y0: i32, x1: i32, y1: i32, mat: sim.Mat, water: bool) void {
        var y = y0;
        while (y <= y1) : (y += 1) {
            var x = x0;
            while (x <= x1) : (x += 1) {
                a.r.field.setMat(x, y, mat);
                if (water) a.r.field.setFluid(x, y, .water, 8);
            }
        }
    }

    fn sawCombo(a: *Arena, c: sim.entity.Combo) bool {
        for (a.r.fx.slice()) |f| {
            if (f.kind == .combo and f.p == @backingInt(c)) return true;
        }
        return false;
    }
};

const left: sim.Buttons = .{ .fire_l = true };

test "every weapon that deals damage can kill" {
    for (1..sim.defs.count(Weapon)) |i| {
        const k: Weapon = @fromBackingInt(@intCast(i));
        if (k.info().damage == 0) continue;
        errdefer std.debug.print("with {t}\n", .{k});
        var a: Arena = try .init();
        defer a.deinit();
        const p = try a.join(100, &.{k});
        const far: f32 = switch (k.kind()) {
            .saber, .halberd, .nunchuks => 22,
            .bombs, .mines => 34,
            else => 70,
        };
        const prey = a.beast(.skitter, 100 + far, false);
        const before = a.get(prey).?.hp;
        for (0..30) |_| {
            const e = a.get(prey) orelse break;
            if (e.hp < before) break;
            a.get(p).?.invuln = 1;
            // Tapping works for everything, and then whatever was thrown is set off.
            a.hold(p, left, prey, 12);
            a.hold(p, .{}, prey, 12);
            a.hold(p, .{ .detonate = true }, prey, 1);
        }
        const hurt = if (a.get(prey)) |e| e.hp < before else true;
        try expect(hurt);
    }
}

test "running dry forces a reload" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.sidearm});
    const gun = &a.player(p).bag.hand(0).?.weapon;
    for (0..400) |_| {
        a.hold(p, left, null, 1);
        if (gun.mag == 0) break;
    }
    try expect(gun.reload > 0);
    a.hold(p, .{}, null, 60);
    try testing.expectEqual(12, gun.mag);
}

test "sniper shots pass through a line of creatures" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(60, &.{.sniper});
    const row = [_]u32{ a.beast(.bulwark, 140, false), a.beast(.bulwark, 200, false), a.beast(.bulwark, 260, false) };
    a.hold(p, left, null, 1);
    for (row) |b| try expect(a.get(b).?.hp < a.get(b).?.max_hp);
}

test "a bulwark's front shrugs off bullets until it is stunned" {
    var a: Arena = try .init();
    defer a.deinit();
    _ = try a.join(60, &.{});
    const b = a.beast(.bulwark, 200, false);
    const e = a.get(b).?;
    e.left = true;
    const stunned = a.r.hurt(e, 10, .kinetic, .none, .init(5, 0));
    e.stun = 0;
    const front = a.r.hurt(e, 10, .kinetic, .none, .init(5, 0));
    const back = a.r.hurt(e, 10, .kinetic, .none, .init(-5, 0));
    try expect(front < back * 0.2);
    try testing.expectEqual(back, stunned);
}

test "a bulwark that charges into a wall stuns itself" {
    var a: Arena = try .init();
    defer a.deinit();
    const b = a.beast(.bulwark, 440, true);
    const e = a.get(b).?;
    e.left = false;
    e.data.creature.state = .attack;
    e.data.creature.t = 1.6;
    // Something to charge at.
    const p = try a.join(490, &.{});
    a.get(p).?.invuln = 100;
    a.get(b).?.data.creature.target = a.get(p).?.ref();
    a.get(b).?.data.creature.provoked = 10;
    for (0..60) |_| {
        a.wait(1);
        if (a.get(b).?.stun > 0) return;
    }
    return error.NeverStunned;
}

test "lightning through water reaches everyone standing in it" {
    var a: Arena = try .init();
    defer a.deinit();
    a.fill(10, floor, 40, floor, .empty, true);
    const p = try a.join(60, &.{.lightning});
    const near = a.beast(.mosshorn, 130, false);
    const far = a.beast(.mosshorn, 300, false);
    a.wait(30);
    a.hold(p, left, near, 2);
    try expect(a.get(near).?.hp < a.get(near).?.max_hp);
    try expect(a.get(far).?.hp < a.get(far).?.max_hp);
}

test "lasers melt ice and bounce off crystal" {
    var a: Arena = try .init();
    defer a.deinit();
    a.fill(25, 1, 25, floor - 1, .ice, false);
    const p = try a.join(100, &.{.laser});
    a.hold(p, left, null, 50);
    try testing.expectEqual(sim.Mat.empty, a.r.field.at(25, floor - 2).mat);

    a.fill(40, 1, 40, floor - 1, .crystal, false);
    a.hold(p, .{}, null, 120);
    a.r.fx.len = 0;
    a.hold(p, left, null, 1);
    var beams: usize = 0;
    for (a.r.fx.slice()) |f| beams += @intFromBool(f.kind == .beam);
    try expect(beams > 1);
}

test "napalm burns creatures and moss, and water puts them out" {
    var a: Arena = try .init();
    defer a.deinit();
    a.fill(18, floor, 30, floor, .moss, false);
    const p = try a.join(80, &.{.napalm});
    const prey = a.beast(.bulwark, 150, false);
    a.hold(p, left, prey, 40);
    try expect(a.get(prey).?.burn > 0);
    var burning: usize = 0;
    for (a.r.field.cells) |c| burning += @intFromBool(c.fire > 0);
    try expect(burning > 0);
    a.fill(14, floor - 4, 30, floor - 1, .empty, true);
    a.wait(3);
    try testing.expectEqual(0, a.get(prey).?.burn);
}

test "grenades bounce, then go off half a second after landing" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.grenades});
    a.act(p, left, -0.6);
    a.r.tick();
    try testing.expectEqual(1, a.shots(.grenade));
    var landed: ?usize = null;
    for (0..400) |i| {
        a.wait(1);
        const g = for (a.r.ents()) |*e| {
            if (e.kind == .shot) break e;
        } else {
            try testing.expectApproxEqAbs(@as(f32, 30), @as(f32, @floatFromInt(i - landed.?)), 2);
            return;
        };
        if (landed == null and g.data.shot.fuse >= 0) landed = i;
    }
    return error.NeverExploded;
}

test "mines wait for someone else to come close, and only so many are kept" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.mines});
    for (0..14) |_| {
        a.hold(p, left, null, 1);
        a.hold(p, .{}, null, 90);
    }
    try testing.expectEqual(5, a.shots(.mine));
    const mine = for (a.r.ents()) |*e| {
        if (e.shotKind() == .mine) break e.pos;
    } else unreachable;
    const prey = a.beast(.bulwark, mine.x, false);
    a.wait(2);
    try expect(a.shots(.mine) < 5);
    try expect(if (a.get(prey)) |e| e.hp < e.max_hp else true);
}

test "the swapper trades places, and a missile caught by it does no harm to the numbers" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.swapper});
    const prey = a.beast(.mosshorn, 240, false);
    a.hold(p, left, prey, 30);
    try testing.expectApproxEqAbs(240, a.get(p).?.pos.x, 1);
    try testing.expectApproxEqAbs(100, a.get(prey).?.pos.x, 1);

    const m = sim.combat.shoot(&a.r, a.get(prey).?.ref(), .missile, .init(200, 120), .init(50, 0), 40, .blast, .{}).uid;
    a.r.flush();
    try expect(sim.gadgets.swapPlaces(&a.r, a.get(p).?, a.get(m).?, 0));
    for (0..200) |_| {
        a.wait(1);
        for (a.r.ents()) |*e| try expect(std.math.isFinite(e.pos.x) and std.math.isFinite(e.pos.y) and std.math.isFinite(e.hp));
    }
    try testing.expectEqual(null, a.get(m));
}

test "discs gain damage with each bounce" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(400, &.{.ricochet});
    a.act(p, left, 0);
    a.r.flush();
    const disc = for (a.r.ents()) |*e| {
        if (e.kind == .shot) break e.uid;
    } else unreachable;
    const before = a.get(disc).?.data.shot.damage;
    a.wait(40);
    const after = a.get(disc).?.data.shot;
    try expect(after.bounces > 0 and after.damage > before);
}

test "energy walls stand for a while, block shots and then fade" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.wall_gun});
    a.act(p, left, 0);
    a.wait(60);
    var tiles: usize = 0;
    for (a.r.field.cells) |c| tiles += @intFromBool(c.mat == .energy);
    try testing.expectEqual(7, tiles);
    a.wait(420);
    for (a.r.field.cells) |c| try expect(c.mat != .energy);
}

test "freezing then striking shatters for extra damage" {
    var a: Arena = try .init();
    defer a.deinit();
    _ = try a.join(60, &.{});
    const prey = a.beast(.bulwark, 200, false);
    const e = a.get(prey).?;
    const plain = a.r.hurt(e, 10, .blade, .none, .zero);
    e.frozen = 1;
    const cracked = a.r.hurt(e, 10, .blade, .none, .zero);
    try testing.expectApproxEqRel(plain * 2.5, cracked, 1e-5);
    try expect(a.sawCombo(.shatter));
    try testing.expectEqual(0, e.frozen);
}

test "sabers bat shots back at whoever fired them" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.saber});
    const foe = a.beast(.sentry, 300, false);
    const bolt = sim.combat.shoot(&a.r, a.get(foe).?.ref(), .bolt, .init(125, ground - 10), .init(-200, 0), 8, .energy, .{}).uid;
    a.r.flush();
    a.act(p, left, 0);
    const s = a.get(bolt).?;
    try expect(s.vel.x > 0);
    try testing.expectEqual(p, s.data.shot.owner.uid);
}

test "breath runs out under water and then it hurts" {
    var a: Arena = try .init();
    defer a.deinit();
    a.fill(2, 10, 61, floor - 1, .empty, true);
    const p = try a.join(200, &.{});
    a.wait(60 * 11);
    try testing.expectEqual(100, a.get(p).?.hp);
    a.wait(60 * 3);
    try expect(a.get(p).?.hp < 100);
}

test "living walls heal, and cutting them angers phages" {
    var a: Arena = try .init();
    defer a.deinit();
    a.fill(20, floor, 24, floor, .flesh, false);
    const p = try a.join(120, &.{});
    a.get(p).?.invuln = 1000;
    const phage = a.beast(.phage, 220, true);
    try expect(a.r.field.damage(22, floor, 1000));
    a.wait(1);
    try testing.expectEqual(p, a.get(phage).?.data.creature.target.uid);
    a.get(phage).?.dead = true;
    a.get(p).?.pos.x = 400;
    a.wait(961);
    try testing.expectEqual(sim.Mat.flesh, a.r.field.at(22, floor).mat);
}

test "a killer gets the bounty and the victim keeps only what is bound to them" {
    var a: Arena = try .init();
    defer a.deinit();
    const killer = try a.join(100, &.{.sidearm});
    const victim = try a.join(300, &.{ .sidearm, .machine_gun });
    _ = a.r.hurt(a.get(victim).?, 500, .kinetic, a.get(killer).?.ref(), .zero);
    try testing.expectEqual(1, a.player(killer).kills);
    try testing.expectEqual(1, a.player(victim).bag.len);
    try testing.expectEqual(Weapon.sidearm, a.player(victim).bag.hand(0).?.weapon.type);
    const died = a.r.events.slice()[0];
    try testing.expectEqual(.player_died, died.kind);
    try testing.expectEqual(killer, died.killer.uid);
    a.wait(1);
    try testing.expectEqual(null, a.get(victim));
    try expect(a.count(.pickup, @backingInt(Bag.PickupKind.weapon)) >= 2);
}

test "items near a player come to them, but not back to whoever dropped them" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.sidearm});
    const e = a.get(p).?;
    a.r.conjure(e, .medkit, 0);
    const id = a.player(p).bag.first(.medkit, 0).?.id;
    a.r.putDown(e, id);
    a.hold(p, .{}, null, 60);
    try testing.expectEqual(0, a.player(p).bag.total(.medkit, 0));
    const other = try a.join(110, &.{});
    a.hold(other, .{}, null, 60);
    try testing.expectEqual(3, a.player(other).bag.total(.medkit, 0));
}

test "crafting spends ingredients only when it works" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.machine_gun});
    const e = a.get(p).?;
    const bag = &a.player(p).bag;
    try expect(!a.r.craft(e, 1));
    a.r.conjure(e, .ingredient, @backingInt(sim.defs.Ingredient.chitin));
    a.r.conjure(e, .ingredient, @backingInt(sim.defs.Ingredient.circuit));
    // Nothing to repair yet.
    try expect(!a.r.craft(e, 1));
    try testing.expectEqual(10, bag.total(.ingredient, @backingInt(sim.defs.Ingredient.chitin)));
    bag.hand(0).?.weapon.condition = 0.2;
    try expect(a.r.craft(e, 1));
    try testing.expectApproxEqAbs(0.8, bag.hand(0).?.weapon.condition, 1e-6);
    try testing.expectEqual(9, bag.total(.ingredient, @backingInt(sim.defs.Ingredient.chitin)));
}

test "weapons that wear out break and leave the sidearm in hand" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{ .machine_gun, .sidearm });
    a.player(p).bag.hand(0).?.weapon.condition = 0.0001;
    a.hold(p, left, null, 1);
    try testing.expectEqual(1, a.player(p).bag.len);
    try testing.expectEqual(Weapon.sidearm, a.player(p).bag.hand(0).?.weapon.type);
}

test "the boss only wakes for the owner of its world, and dies once its banks are gone" {
    const cells = Arena.hall();
    const spawns = [_]Room.Spawn{.{ .kind = .boss, .pos = .init(256, ground) }};
    var a: Arena = .{ .r = try .init(testing.allocator, .{ .w = w, .h = h, .cells = &cells, .spawns = &spawns, .seed = 1 }) };
    defer a.deinit();
    const guest = try a.join(40, &.{});
    a.player(guest).at_home = false;
    a.wait(60);
    const boss = for (a.r.ents()) |*e| {
        if (e.kind == .boss) break e.uid;
    } else unreachable;
    try testing.expectEqual(.dormant, a.get(boss).?.data.boss.move);
    try testing.expectEqual(0, a.r.hurt(a.get(boss).?, 100, .kinetic, .none, .zero));

    const owner = try a.join(60, &.{});
    for (0..1200) |_| {
        for ([_]u32{ guest, owner }) |p| a.get(p).?.hp = 100;
        a.wait(1);
    }
    try expect(a.get(boss).?.data.boss.move != .dormant);
    for (a.r.ents()) |*e| {
        if (e.kind == .bank) _ = a.r.hurt(e, 1000, .energy, .none, .zero);
    }
    a.wait(1);
    a.r.events.len = 0;
    _ = a.r.hurt(a.get(boss).?, 5000, .kinetic, a.get(owner).?.ref(), .zero);
    try testing.expectEqual(.boss_died, a.r.events.slice()[0].kind);
}

test "rearranging a bag at random never loses, duplicates or overlaps anything" {
    var prng: std.Random.DefaultPrng = .init(5);
    const random = prng.random();
    for (0..60) |_| {
        var bag: Bag = .{};
        var total: i32 = 0;
        for (0..600) |_| {
            if (random.uintLessThan(u8, 10) == 0) {
                const kind = random.enumValue(Bag.PickupKind);
                const sub = random.int(u8);
                if (sim.command.isItem(@backingInt(kind), sub)) total += 5 - bag.add(kind, sub, 5, 1, 1);
            }
            if (bag.len == 0) continue;
            const item = bag.items()[random.uintLessThan(usize, bag.len)];
            _ = switch (random.uintLessThan(u8, 5)) {
                0 => bag.toggle(item.uid),
                1 => bag.cycle(random.int(u1)),
                2 => bag.select(random.uintLessThan(u8, 5)),
                else => bag.move(item.uid, .{ .zone = random.enumValue(Bag.Zone), .x = random.uintLessThan(u8, 10), .y = random.uintLessThan(u8, 10), .rot = random.int(u2) }),
            };
            var count: i32 = 0;
            var used: [3]u64 = @splat(0);
            for (bag.view()) |*i| {
                count += i.count;
                const zone = @backingInt(i.place.zone);
                const cells = Bag.cover(i.kind, i.sub, i.place) orelse return error.OutsideGrid;
                try testing.expectEqual(0, used[zone] & cells);
                used[zone] |= cells;
                try expect(!i.lifted and i.count > 0 and i.count <= Bag.stack(i.kind));
            }
            try testing.expectEqual(total, count);
        }
    }
}

/// Everything at once: every species, a flooded and burning floor, and players mashing buttons.
fn riot(seed: u64, max_ents: u16, ticks: usize, sink: anytype) !void {
    var prng: std.Random.DefaultPrng = .init(seed);
    const random = prng.random();
    var cells = Arena.hall();
    for (cells[w * (floor - 3) .. w * floor], 0..) |*c, i| switch (i % w) {
        8...20 => c.* = .{ .fluid = .water, .level = 8 },
        30...33 => c.* = .{ .fluid = .lava, .level = 8 },
        40...45 => c.mat = .flesh,
        46...52 => c.mat = .ice,
        else => {},
    };
    var spawns: [sim.defs.count(sim.defs.Species) + 5]Room.Spawn = undefined;
    for (&spawns, 0..) |*s, i| {
        const n = sim.defs.count(sim.defs.Species);
        s.* = .{ .kind = if (i < n) .creature else .flora, .sub = @intCast(if (i < n) i else i - n), .elite = i % 3 == 0, .pos = .init(40 + 28 * @as(f32, @floatFromInt(i)), ground - 24) };
    }
    var r: Room = try .init(testing.allocator, .{ .w = w, .h = h, .cells = &cells, .spawns = &spawns, .seed = seed, .max_ents = max_ents });
    defer r.deinit(testing.allocator);
    var life: u32 = 0;
    var ids: [4]u32 = @splat(0);
    for (0..ticks) |tick| {
        for (&ids, 0..) |*id, sub| {
            const e = r.playerById(id.*) orelse {
                life += 1;
                id.* = life;
                const e = r.enter(.init(life, @intCast(sub)), .init(60 + 100 * @as(f32, @floatFromInt(sub)), ground - 40)) orelse continue;
                for (0..5) |_| r.conjure(e, .weapon, random.intRangeLessThan(u8, 1, sim.defs.count(Weapon)));
                continue;
            };
            // Any bits at all may arrive from a client.
            _ = r.stepPlayer(e, .{ .seq = @intCast(tick), .buttons = @bitCast(random.int(u16)), .aim = random.int(u16) });
            var bytes: [sim.Command.size]u8 = undefined;
            random.bytes(&bytes);
            bytes[0] %= 8;
            bytes[1] %= 32;
            if (random.uintLessThan(u8, 8) == 0) if (sim.Command.decode(bytes)) |c| r.run(e, c);
        }
        r.tick();
        try expect(r.ents().len <= max_ents);
        for (r.ents()) |*e| try expect(std.math.isFinite(e.pos.x) and std.math.isFinite(e.pos.y) and std.math.isFinite(e.hp));
        sim.dump.room(&r, sink);
        r.fx.len = 0;
        r.notices.len = 0;
        r.events.len = 0;
    }
}

const Hash = struct {
    value: u64 = 0xcbf29ce484222325,

    pub fn word(s: *Hash, v: u32) void {
        s.value = (s.value ^ v) *% 0x100000001b3;
    }
};

test "a riot plays out the same in every build" {
    var hash: Hash = .{};
    for (1..6) |seed| try riot(seed, 256, 600, &hash);
    try testing.expectEqual(83601858966046433, hash.value);
}

test "a room too small for all that goes on drops things instead of failing" {
    var hash: Hash = .{};
    for (1..5) |seed| try riot(seed, 24, 400, &hash);
}

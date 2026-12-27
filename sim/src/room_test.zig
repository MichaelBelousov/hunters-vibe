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

    fn aimed(a: *Arena, uid: u32, buttons: sim.Buttons, aim: f32, ticks: usize) void {
        for (0..ticks) |_| {
            a.act(uid, buttons, aim);
            a.r.tick();
        }
    }

    fn give(a: *Arena, uid: u32, kind: Bag.PickupKind, sub: u8, n: i32) void {
        _ = Room.give(a.get(uid).?, a.player(uid), kind, sub, .{ .count = n });
    }

    fn item(a: *Arena, uid: u32, kind: Bag.PickupKind, sub: u8) *Bag.Item {
        return a.player(uid).bag.first(kind, sub).?;
    }

    fn weapon(a: *Arena, uid: u32, k: Weapon) *Bag.Item {
        return a.item(uid, .weapon, @backingInt(k));
    }

    fn held(a: *Arena, uid: u32, side: u1) Weapon {
        return if (a.player(uid).bag.hand(side)) |i| i.weapon.type else .none;
    }

    fn warp(a: *Arena, uid: u32, x: f32, y: f32) void {
        a.get(uid).?.pos = .init(x, y);
        a.player(uid).move.pos = .init(x, y);
    }

    /// Hangs in the air, except for grenades and the like that something else sets off.
    fn put(a: *Arena, owner: u32, kind: sim.entity.ShotKind, x: f32, y: f32) u32 {
        const e = sim.combat.shoot(&a.r, a.get(owner).?.ref(), kind, .init(x, y), .zero, 50, .blast, .{});
        e.data.shot.gravity = 0;
        e.data.shot.life = 90;
        const uid = e.uid;
        a.r.flush();
        return uid;
    }

    fn tiles(a: *Arena, mat: sim.Mat) usize {
        var n: usize = 0;
        for (a.r.field.cells) |c| n += @intFromBool(c.mat == mat);
        return n;
    }

    fn pool(a: *Arena, x0: i32, x1: i32, fluid: sim.Fluid) void {
        var x = x0;
        while (x <= x1) : (x += 1) {
            a.r.field.setMat(x, floor, .empty);
            a.r.field.setFluid(x, floor, fluid, 8);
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
    try testing.expectEqual(Bag.stack(.medkit, 0), a.player(other).bag.total(.medkit, 0));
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
    const full = Bag.stack(.ingredient, 0);
    try testing.expectEqual(full, bag.total(.ingredient, @backingInt(sim.defs.Ingredient.chitin)));
    bag.hand(0).?.weapon.condition = 0.2;
    try expect(a.r.craft(e, 1));
    try testing.expectApproxEqAbs(0.8, bag.hand(0).?.weapon.condition, 1e-6);
    try testing.expectEqual(full - 1, bag.total(.ingredient, @backingInt(sim.defs.Ingredient.chitin)));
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
                1, 2 => {
                    bag.layout = random.uintLessThan(u8, Bag.layouts);
                    continue;
                },
                else => bag.move(item.uid, .{ .zone = random.enumValue(Bag.Zone), .x = random.uintLessThan(u8, 10), .y = random.uintLessThan(u8, 10), .rot = random.int(u2) }),
            };
            var count: i32 = 0;
            var used: [3]u128 = @splat(0);
            for (bag.view(), 0..) |*i, k| {
                count += i.count;
                try expect(i.count > 0 and i.count <= Bag.stack(i.kind, i.sub));
                try testing.expectEqual(Bag.isPouched(i.kind, i.sub), i.place.zone == .pouch);
                if (i.place.zone == .pouch) {
                    for (bag.view()[0..k]) |*o| try expect(!o.is(i.kind, i.sub));
                    continue;
                }
                const zone = @backingInt(i.place.zone);
                const cells = Bag.cover(i.kind, i.sub, i.place) orelse return error.OutsideGrid;
                try testing.expectEqual(0, used[zone] & cells);
                used[zone] |= cells;
                try expect(!i.lifted);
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
    try testing.expectEqual(4277204172828574449, hash.value);
}

test "a room too small for all that goes on drops things instead of failing" {
    var hash: Hash = .{};
    for (1..5) |seed| try riot(seed, 24, 400, &hash);
}

const right: sim.Buttons = .{ .fire_r = true };

test "each mouse button fires its own hand" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{ .sidearm, .bombs });
    a.hold(p, right, null, 2);
    a.hold(p, .{}, null, 1);
    try testing.expectEqual(12, a.weapon(p, .sidearm).weapon.mag);
    try testing.expectEqual(3, a.weapon(p, .bombs).weapon.mag);
    a.hold(p, .{ .fire_l = true, .fire_r = true }, null, 2);
    try testing.expectEqual(11, a.weapon(p, .sidearm).weapon.mag);
}

test "weapons fill the loadouts in order, then the pack" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{ .sidearm, .shotgun, .saber, .sniper, .smg, .laser, .bombs, .mines, .halberd });
    const bag = &a.player(p).bag;
    try testing.expectEqual(0, bag.layout);
    const want = [Bag.layouts][2]Weapon{ .{ .sidearm, .saber }, .{ .shotgun, .shotgun }, .{ .sniper, .sniper }, .{ .smg, .bombs }, .{ .laser, .laser } };
    for (want, 0..) |hands, l| for (hands, 0..) |k, side| {
        try testing.expectEqual(k, bag.inLayout(@intCast(l), @intCast(side)).?.weapon.type);
    };
    try testing.expectEqual(.pack, a.weapon(p, .mines).place.zone);
    try testing.expectEqual(.pack, a.weapon(p, .halberd).place.zone);
}

test "two handed weapons take both hands of one loadout" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{ .sidearm, .saber, .sniper });
    const bag = &a.player(p).bag;
    const saber = a.weapon(p, .saber).uid;
    const sniper = a.weapon(p, .sniper).uid;
    try expect(!bag.move(sniper, .{ .zone = .hands, .x = 1 }));
    try expect(!bag.move(sniper, .{ .zone = .hands, .x = 9 }));
    // The pair it lands on moves to where it was, each to the same hand.
    try expect(bag.move(sniper, .{ .zone = .hands }));
    try testing.expectEqual(bag.hand(0).?, bag.hand(1).?);
    try testing.expectEqual(Weapon.sidearm, bag.inLayout(1, 0).?.weapon.type);
    try testing.expectEqual(saber, bag.inLayout(1, 1).?.uid);
    // One of a pair cannot trade with it without splitting up, so the large one finds other room.
    try expect(bag.move(saber, .{ .zone = .hands, .x = 1 }));
    try testing.expectEqual(saber, bag.hand(1).?.uid);
    try testing.expectEqual(null, bag.hand(0));
    try testing.expectEqual(2, bag.byUid(sniper).?.place.x / 2);
}

test "using a weapon in the pack puts it in the loadout at hand" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{ .sidearm, .shotgun });
    const bag = &a.player(p).bag;
    const shotgun = a.weapon(p, .shotgun).uid;
    try expect(bag.toggle(shotgun));
    try testing.expectEqual(.pack, bag.byUid(shotgun).?.place.zone);
    bag.layout = 3;
    try expect(bag.toggle(shotgun));
    try testing.expectEqual(6, bag.byUid(shotgun).?.place.x);
}

test "every gun has a small and a stronger large version, and all but the sidearm and the scanner wear out" {
    for (1..sim.defs.count(Weapon)) |i| {
        const k: Weapon = @fromBackingInt(@intCast(i));
        errdefer std.debug.print("{t}\n", .{k});
        try testing.expectEqual(k != .sidearm and k != .scanner, k.info().life > 0);
        switch (k) {
            .sidearm, .saber, .halberd, .nunchuks, .radar, .scanner => continue,
            else => {},
        }
        try testing.expectEqual(k, k.twin().twin());
        const small = (if (k.info().hands == 1) k else k.twin()).info();
        const big = (if (k.info().hands == 1) k.twin() else k).info();
        try testing.expectEqual(3, small.hands + big.hands);
        try expect(big.damage >= small.damage);
        if (small.mag == 0 or big.mag == 1) continue;
        try expect(big.mag > small.mag and big.reload < small.reload);
    }
}

test "scrolling goes through the loadouts that hold anything" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.smg});
    const e = a.get(p).?;
    const bag = &a.player(p).bag;
    a.r.scrollLayout(e, true);
    try testing.expectEqual(0, bag.layout);
    a.give(p, .weapon, @backingInt(Weapon.shotgun), 1);
    try expect(bag.move(a.weapon(p, .shotgun).uid, .{ .zone = .hands, .x = 6 }));
    a.r.scrollLayout(e, true);
    try testing.expectEqual(3, bag.layout);
    try testing.expectEqual(Weapon.shotgun, a.held(p, 1));
    a.r.scrollLayout(e, true);
    try testing.expectEqual(0, bag.layout);
    a.r.scrollLayout(e, false);
    try testing.expectEqual(3, bag.layout);
    a.r.run(e, .{ .select_layout = 1 });
    try testing.expectEqual(Weapon.none, a.held(p, 0));
}

test "switching away with the trigger held does not fire on coming back" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{ .bombs, .sidearm });
    a.hold(p, .{ .fire_l = true }, null, 3);
    a.r.run(a.get(p).?, .{ .select_layout = 1 });
    a.wait(5);
    a.r.run(a.get(p).?, .{ .select_layout = 0 });
    a.hold(p, .{}, null, 3);
    try testing.expectEqual(4, a.weapon(p, .bombs).weapon.mag);
}

test "picking up small things says what and how many" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.sidearm});
    a.r.notices.len = 0;
    _ = a.r.drop(.ingredient, 1, a.get(p).?.pos, .{ .count = 3 });
    a.hold(p, .{}, null, 60);
    try testing.expectEqual(1, a.r.notices.len);
    const n = a.r.notices.slice()[0];
    try testing.expectEqual(.gained, n.kind);
    try testing.expectEqual(1, n.item);
    try testing.expectEqual(3, n.level);
}

test "a broken weapon leaves its owner with the sidearm" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{ .sidearm, .shotgun });
    const bag = &a.player(p).bag;
    bag.layout = 1;
    a.weapon(p, .shotgun).weapon.condition = 0.0001;
    a.hold(p, .{ .fire_l = true }, null, 3);
    try testing.expectEqual(0, bag.layout);
    try testing.expectEqual(Weapon.sidearm, a.held(p, 0));
}

test "health comes back slowly, but not right after losing some" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.sidearm});
    a.wait(60);
    a.get(p).?.invuln = 0;
    _ = a.r.hurt(a.get(p).?, 20, .kinetic, .none, .zero);
    a.wait(Room.regen_delay * 60 - 5);
    try testing.expectEqual(80, a.get(p).?.hp);
    a.wait(605);
    try testing.expectApproxEqAbs(90, a.get(p).?.hp, 0.2);
    a.wait(1200);
    try testing.expectEqual(100, a.get(p).?.hp);
}

test "nunchuks shock others through metal but not their owner" {
    var a: Arena = try .init();
    defer a.deinit();
    var x: i32 = 5;
    while (x < 40) : (x += 1) a.r.field.setMat(x, floor, .hull);
    const p = try a.join(100, &.{.nunchuks});
    const foe = try a.join(150, &.{.sidearm});
    a.wait(60);
    for ([_]u32{ p, foe }) |id| a.get(id).?.invuln = 0;
    a.aimed(p, .{ .fire_l = true }, 0.6, 30);
    try testing.expectEqual(100, a.get(p).?.hp);
    try expect(a.get(foe).?.hp < 100);
}

test "large gadgets do more" {
    const cases = [_]struct { Weapon, sim.entity.ShotKind, usize }{ .{ .disc_cannon, .disc, 3 }, .{ .mine_launcher, .mine, 3 }, .{ .ricochet, .disc, 1 }, .{ .mines, .mine, 1 } };
    for (cases) |c| {
        var a: Arena = try .init();
        defer a.deinit();
        const p = try a.join(100, &.{c[0]});
        a.aimed(p, left, -0.4, 1);
        try testing.expectEqual(c[2], a.shots(c[1]));
    }
    var walls: [2]usize = undefined;
    for ([_]Weapon{ .wall_gun, .rampart }, &walls) |k, *n| {
        var a: Arena = try .init();
        defer a.deinit();
        const p = try a.join(100, &.{k});
        a.hold(p, left, null, 1);
        a.hold(p, .{}, null, 60);
        n.* = a.tiles(.energy);
    }
    try expect(walls[1] > walls[0]);
}

test "a worn weapon can be repaired until it is new, and keeps its wear on the ground" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{ .shotgun, .sidearm });
    const repair = 1;
    a.hold(p, left, null, 2);
    try testing.expectApproxEqAbs(1 - 1 / Weapon.shotgun.info().life, a.weapon(p, .shotgun).weapon.condition, 1e-4);
    a.give(p, .ingredient, @backingInt(sim.defs.Ingredient.chitin), 3);
    a.give(p, .ingredient, @backingInt(sim.defs.Ingredient.circuit), 3);
    a.weapon(p, .shotgun).weapon.condition = 0.1;
    for ([_]f32{ 0.7, 1 }) |c| {
        try expect(a.r.craft(a.get(p).?, repair));
        try testing.expectApproxEqAbs(c, a.weapon(p, .shotgun).weapon.condition, 1e-4);
    }
    try expect(!a.r.craft(a.get(p).?, repair));

    a.weapon(p, .shotgun).weapon.condition = 0.3;
    a.r.putDown(a.get(p).?, a.weapon(p, .shotgun).id);
    a.r.flush();
    try testing.expectEqual(null, a.player(p).bag.first(.weapon, @backingInt(Weapon.shotgun)));
    a.hold(p, .{ .interact = true }, null, 1);
    try testing.expectApproxEqAbs(0.3, a.weapon(p, .shotgun).weapon.condition, 1e-4);
}

test "upgrades are paid for and raise the level" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.sidearm});
    const recipe = 2;
    try expect(!a.r.craft(a.get(p).?, recipe));
    for (sim.defs.recipes[recipe].cost) |c| a.give(p, .ingredient, @backingInt(c.item), c.count);
    try expect(a.r.craft(a.get(p).?, recipe));
    try testing.expectEqual(2, a.weapon(p, .sidearm).weapon.level);
    try testing.expectEqual(1, a.player(p).bag.len);
}

test "gear only works while worn, but keys always do" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.sidearm});
    a.give(p, .module, @backingInt(sim.defs.Module.vital), 1);
    a.give(p, .ability, @backingInt(sim.Ability.phase_dash), 1);
    a.give(p, .ability, @backingInt(sim.Ability.red_key), 1);
    try testing.expectEqual(120, a.get(p).?.max_hp);
    try expect(a.player(p).has(.phase_dash) and a.player(p).has(.red_key));
    a.r.useItem(a.get(p).?, a.item(p, .module, @backingInt(sim.defs.Module.vital)).uid);
    a.r.useItem(a.get(p).?, a.item(p, .ability, @backingInt(sim.Ability.phase_dash)).uid);
    try testing.expectEqual(100, a.get(p).?.max_hp);
    try expect(!a.player(p).has(.phase_dash) and a.player(p).has(.red_key));
}

test "pieces of a keycard never run out, and the third makes the card" {
    var a: Arena = try .init();
    defer a.deinit();
    const key = @backingInt(sim.Ability.green_key);
    for (3..6) |part| _ = a.r.drop(.part, @intCast(part), .init(60 * @as(f32, @floatFromInt(part)), ground - 10), .{ .floating = true });
    a.r.flush();
    for (0..2) |_| {
        const p = try a.join(100, &.{.sidearm});
        for ([_]f32{ 180, 240, 300 }, 1..) |x, n| {
            a.warp(p, x, ground - 10);
            for (0..2) |_| {
                a.hold(p, .{ .interact = true }, null, 1);
                a.hold(p, .{}, null, 1);
            }
            try testing.expectEqual(n == 3, a.player(p).has(.green_key));
        }
        try testing.expectEqual(1, a.player(p).bag.total(.ability, key));
        for (3..6) |part| try testing.expectEqual(0, a.player(p).bag.total(.part, @intCast(part)));
        try testing.expectEqual(3, a.count(.pickup, null));
    }
}

fn wear(a: *Arena, p: u32, ability: sim.Ability, level: i32) void {
    a.give(p, .ability, @backingInt(ability), level);
}

test "finding an ability again upgrades it, up to a point" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.sidearm});
    for ([_]u2{ 1, 2, 3, 3 }) |level| {
        _ = a.r.drop(.ability, @backingInt(sim.Ability.rocket_jump), .init(100, ground - 10), .{ .floating = true });
        a.r.flush();
        a.hold(p, .{ .interact = true }, null, 1);
        a.hold(p, .{}, null, 1);
        try testing.expectEqual(level, sim.body.level(a.player(p).abilities, .rocket_jump));
    }
    try testing.expectEqual(1, a.count(.pickup, null));
}

/// The highest a player gets by tapping jump again and again, above where they stood.
fn climbs(a: *Arena, p: u32) f32 {
    var top: f32 = ground;
    for (0..12) |_| {
        for ([_]bool{ true, false }) |on| for (0..12) |_| {
            a.hold(p, .{ .jump = on }, null, 1);
            top = @min(top, a.get(p).?.pos.y);
        };
        if (a.get(p).?.ground) break;
    }
    a.hold(p, .{}, null, 90);
    return ground - 10 - top;
}

test "each rocket jump goes higher" {
    var last: f32 = 0;
    for (0..4) |level| {
        var a: Arena = try .init();
        defer a.deinit();
        const p = try a.join(100, &.{.sidearm});
        if (level > 0) wear(&a, p, .rocket_jump, @intCast(level));
        const height = climbs(&a, p);
        try expect(height > last + 15);
        last = height;
    }
}

test "a jetpack burns while jump is held, runs dry and refills on the ground" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.sidearm});
    wear(&a, p, .jetpack, 1);
    a.hold(p, .{}, null, 2);
    for (0..2) |_| {
        a.hold(p, .{ .jump = true }, null, 4);
        a.hold(p, .{}, null, 20);
        try expect(!a.player(p).move.jet);
        a.hold(p, .{ .jump = true }, null, 20);
        try expect(a.player(p).move.jet and a.get(p).?.vel.y < -100);
        a.hold(p, .{ .jump = true }, null, 40);
        try expect(!a.player(p).move.jet);
        try testing.expectEqual(0, a.player(p).move.fuel);
        a.hold(p, .{}, null, 120);
        try expect(a.get(p).?.ground and a.player(p).move.fuel > 0.6);
    }
}

test "a power jump hurts what is close and not behind walls" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(200, &.{.sidearm});
    const near = a.beast(.mosshorn, 225, false);
    const far_off = a.beast(.mosshorn, 330, false);
    a.fill(21, floor - 8, 21, floor - 1, .rock, false);
    const walled = a.beast(.mosshorn, 155, false);
    a.hold(p, .{ .jump = true }, null, 2);
    try testing.expectEqual(a.get(near).?.max_hp, a.get(near).?.hp);
    a.hold(p, .{}, null, 90);
    wear(&a, p, .power_jump, 1);
    a.hold(p, .{ .jump = true }, null, 2);
    try expect(a.get(near).?.hp < a.get(near).?.max_hp);
    for ([_]u32{ far_off, walled }) |b| try testing.expectEqual(a.get(b).?.max_hp, a.get(b).?.hp);
    try testing.expectEqual(100, a.get(p).?.hp);
}

test "nothing is hungry unless the room is" {
    for ([_]bool{ false, true }) |hungry| {
        var a: Arena = try .init();
        defer a.deinit();
        a.r.hungry = hungry;
        const prey = a.beast(.skitter, 260, false);
        _ = a.beast(.burrower, 200, true);
        a.get(prey).?.hp = 10;
        a.wait(60 * 60);
        try testing.expectEqual(hungry, a.get(prey) == null);
    }
}

test "medkits are carried until they are needed" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.sidearm});
    a.give(p, .medkit, 0, 2);
    a.hold(p, .{ .heal = true }, null, 1);
    try testing.expectEqual(2, a.player(p).bag.total(.medkit, 0));
    a.get(p).?.hp = 30;
    a.hold(p, .{}, null, 2);
    a.hold(p, .{ .heal = true }, null, 5);
    try testing.expectEqual(75, a.get(p).?.hp);
    try testing.expectEqual(1, a.player(p).bag.total(.medkit, 0));
}

test "lasers burn hotter over time" {
    var dealt: [2]f32 = undefined;
    for ([_]usize{ 20, 60 }, &dealt) |ticks, *d| {
        var a: Arena = try .init();
        defer a.deinit();
        const p = try a.join(100, &.{.laser});
        const prey = a.beast(.mosshorn, 160, false);
        a.get(prey).?.hp = 10_000;
        a.hold(p, left, prey, ticks);
        d.* = 10_000 - a.get(prey).?.hp;
    }
    try expect(dealt[1] > dealt[0] * 4);
}

test "fluids settle flat, go quiet, and turn lava to obsidian" {
    var a: Arena = try .init();
    defer a.deinit();
    a.fill(2, 5, 7, 24, .empty, true);
    a.wait(3000);
    var least: i32 = std.math.maxInt(i32);
    var most: i32 = 0;
    for (1..w - 1) |x| {
        var depth: i32 = 0;
        for (0..floor) |y| depth += a.r.field.at(@intCast(x), @intCast(y)).level;
        least = @min(least, depth);
        most = @max(most, depth);
    }
    try expect(most > 0 and most - least < 4);
    a.r.field.settle(a.r.field.changed().len);
    a.wait(120);
    try testing.expectEqual(0, a.r.field.changed().len);
    a.pool(20, 25, .lava);
    a.wait(120);
    try expect(a.tiles(.obsidian) > 2);
}

test "wounds in living walls wait for whoever stands in them" {
    var a: Arena = try .init();
    defer a.deinit();
    a.r.field.setMat(12, 28, .flesh);
    const p = try a.join(100, &.{});
    sim.combat.chipTile(&a.r, 12, 28, 100, .blade);
    try testing.expectEqual(sim.Mat.empty, a.r.field.at(12, 28).mat);
    a.get(p).?.invuln = 100;
    a.wait(1500);
    try testing.expectEqual(sim.Mat.empty, a.r.field.at(12, 28).mat);
    a.warp(p, 300, ground - 10);
    a.wait(120);
    try testing.expectEqual(sim.Mat.flesh, a.r.field.at(12, 28).mat);
}

test "bombs wait for the button, bullets or lightning, and dig rock" {
    for ([_]Weapon{ .none, .sidearm, .shock_pistol }) |other| {
        errdefer std.debug.print("with {t}\n", .{other});
        var a: Arena = try .init();
        defer a.deinit();
        const p = try a.join(100, &.{.bombs});
        a.aimed(p, left, -0.3, 3);
        a.aimed(p, .{}, -0.3, 80);
        try testing.expectEqual(1, a.shots(.bomb));
        const rock = a.tiles(.rock);
        if (other != .none) a.give(p, .weapon, @backingInt(other), 1);
        const bomb = for (a.r.ents()) |*e| {
            if (e.shotKind() == .bomb) break e.uid;
        } else unreachable;
        a.hold(p, if (other == .none) left else right, bomb, 60);
        try testing.expectEqual(null, a.get(bomb));
        try expect(a.tiles(.rock) < rock);
    }
}

test "the freeze ray turns water to ice and lava to obsidian" {
    for ([_]sim.Fluid{ .water, .lava }, [_]sim.Mat{ .ice, .obsidian }) |fluid, mat| {
        var a: Arena = try .init();
        defer a.deinit();
        const p = try a.join(100, &.{.freeze_ray});
        a.pool(16, 24, fluid);
        a.aimed(p, left, 0.25, 50);
        try expect(a.tiles(mat) > 0);
    }
}

test "flame hits frozen bodies harder" {
    var dealt: [2]f32 = undefined;
    for ([_]f32{ 0, 3 }, &dealt) |frozen, *d| {
        var a: Arena = try .init();
        defer a.deinit();
        const p = try a.join(100, &.{.flame_thrower});
        const prey = a.beast(.mosshorn, 150, false);
        a.get(prey).?.hp = 1000;
        a.get(prey).?.max_hp = 1000;
        a.get(prey).?.frozen = frozen;
        a.hold(p, left, null, 24);
        d.* = 1000 - a.get(prey).?.hp;
    }
    try expect(dealt[1] > dealt[0] + 5);
}

test "fire and lightning set off whatever is lying around" {
    for ([_]Weapon{ .flame_thrower, .lightning }) |k| for ([_]sim.entity.ShotKind{ .mine, .grenade }) |ordnance| {
        errdefer std.debug.print("{t} on {t}\n", .{ k, ordnance });
        var a: Arena = try .init();
        defer a.deinit();
        const p = try a.join(100, &.{k});
        const s = a.put(p, ordnance, 160, ground - 10);
        a.r.fx.len = 0;
        a.hold(p, left, s, if (k == .lightning) 3 else 40);
        try testing.expectEqual(null, a.get(s));
        if (k == .lightning) try expect(a.sawCombo(.overcharge));
    };
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{});
    const s = a.put(p, .grenade, 300, ground - 4);
    sim.combat.spreadFire(&a.r, .init(300, ground - 4), 20, 200);
    a.wait(10);
    try testing.expectEqual(null, a.get(s));
}

test "energy walls block sight, conduct, and throw discs back harder" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.wall_gun});
    a.hold(p, left, null, 2);
    a.hold(p, .{}, null, 60);
    const at: f32 = for (a.r.field.cells, 0..) |c, i| {
        if (c.mat == .energy) break @floatFromInt(i % w * 8);
    } else unreachable;
    const y = a.get(p).?.pos.y;
    try expect(!sim.combat.sees(&a.r, .init(100, y), .init(at + 60, y)));
    const disc = sim.combat.shoot(&a.r, a.get(p).?.ref(), .disc, .init(100, y), .init(330, 0), 10, .kinetic, .{}).uid;
    a.r.flush();
    for (0..60) |_| {
        a.wait(1);
        if (a.get(disc).?.data.shot.bounces > 0) break;
    }
    try testing.expectEqual(15, a.get(disc).?.data.shot.damage);
    const prey = a.beast(.mosshorn, at + 18, false);
    const before = a.get(prey).?.hp;
    sim.combat.electrify(&a.r, .init(at + 4, y), 10, a.get(p).?.ref(), 0.5);
    try expect(a.get(prey).?.hp < before);
}

test "seekers prefer whatever burns" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.missiles});
    const near = a.beast(.skitter, 170, false);
    const hot = a.beast(.bulwark, 280, false);
    for ([_]u32{ near, hot }) |b| {
        a.get(b).?.hp = 1000;
        a.get(b).?.max_hp = 1000;
    }
    a.get(hot).?.burn = 100;
    a.aimed(p, left, -0.6, 2);
    a.aimed(p, .{}, -0.6, 100);
    try expect(a.get(hot).?.hp < 980);
    try testing.expectEqual(1000, a.get(near).?.hp);
}

test "neutral animals only fight back, and as a herd" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.sidearm});
    const one = a.beast(.mosshorn, 190, true);
    const two = a.beast(.mosshorn, 230, true);
    a.hold(p, .{}, null, 120);
    try testing.expectEqual(100, a.get(p).?.hp);
    try expect(a.get(one).?.data.creature.target.isNone());
    _ = a.r.hurt(a.get(one).?, 5, .kinetic, a.get(p).?.ref(), .zero);
    try testing.expectEqual(p, a.get(two).?.data.creature.target.uid);
    a.hold(p, .{}, null, 400);
    try expect(if (a.get(p)) |e| e.hp < 100 else true);
}

test "hostile animals hunt on sight" {
    for ([_]sim.defs.Species{ .skitter, .burrower, .rimewing, .stalker, .sentry, .shardback }) |s| {
        errdefer std.debug.print("{t}\n", .{s});
        var a: Arena = try .init();
        defer a.deinit();
        const p = try a.join(100, &.{.sidearm});
        const b = a.beast(s, 200, true);
        if (s.info().flies) a.get(b).?.pos.y -= 50;
        a.hold(p, .{}, null, 720);
        try expect(if (a.get(p)) |e| e.hp < 100 else true);
    }
}

test "weaknesses and strengths hold" {
    const Case = struct { sim.defs.Species, sim.defs.DamageType, bool, f32, f32 };
    // Species, damage, whether it is wet, and what 100 damage should come to.
    for ([_]Case{
        .{ .volt_jelly, .shock, false, 0, 0 },
        .{ .emberback, .fire, false, 0, 0 },
        .{ .rimewing, .fire, false, 200, 1000 },
        .{ .sentry, .shock, true, 300, 1000 },
    }) |c| {
        errdefer std.debug.print("{t} {t}\n", .{ c[0], c[1] });
        var a: Arena = try .init();
        defer a.deinit();
        const e = a.get(a.beast(c[0], 200, false)).?;
        e.stun = 0;
        e.hp = 1000;
        e.max_hp = 1000;
        e.wet = if (c[2]) 1 else 0;
        const dealt = a.r.hurt(e, 100, c[1], .none, .zero);
        try expect(dealt >= c[3] and dealt <= c[4]);
    }
}

test "dying to another player pays more than dying to nature" {
    var loot: [2]usize = undefined;
    for ([_]bool{ false, true }, &loot) |pvp, *n| {
        var a: Arena = try .init();
        defer a.deinit();
        const p = try a.join(100, &.{.sidearm});
        const v = try a.join(300, &.{ .sidearm, .shotgun });
        a.give(v, .ingredient, 0, 3);
        _ = a.r.hurt(a.get(v).?, 500, .kinetic, if (pvp) a.get(p).?.ref() else .none, .zero);
        a.r.flush();
        n.* = a.count(.pickup, null);
    }
    try expect(loot[1] > loot[0] + 5);
}

test "a cliff cannot be climbed by kicking off it" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(14, &.{});
    var top = ground;
    for (0..1200) |i| {
        a.hold(p, .{ .left = true, .jump = i % 8 < 4 }, null, 1);
        top = @min(top, a.get(p).?.pos.y);
    }
    try expect(ground - 10 - top < 72);
}

test "ladders are climbed, stood on and jumped from" {
    var a: Arena = try .init();
    defer a.deinit();
    a.fill(14, 18, 29, 18, .hull, false);
    a.fill(20, 18, 21, floor - 1, .ladder, false);
    const p = try a.join(163, &.{});
    const m = &a.player(p).move;
    a.hold(p, .{ .up = true }, null, 30);
    try expect(m.climb);
    try testing.expectEqual(168, m.pos.x);
    const y = m.pos.y;
    a.hold(p, .{}, null, 30);
    try testing.expectEqual(y, m.pos.y);
    a.hold(p, .{ .up = true }, null, 90);
    try expect(m.ground and !m.climb);
    try testing.expectEqual(18 * 8 - 10, m.pos.y);
    a.hold(p, .{ .down = true }, null, 20);
    try expect(m.climb);
    a.hold(p, .{ .jump = true, .right = true }, null, 12);
    try expect(!m.climb and m.pos.x > 180);
    a.hold(p, .{}, null, 60);
    try testing.expectEqual(ground - 10, m.pos.y);
}

test "doors open for those with the keycard, and locked hatches hold their weight" {
    const cells = Arena.hall();
    const g: sim.Grid = .{ .cells = &cells, .w = w, .h = h };
    for ([_]sim.Ability{ .red_key, .green_key, .white_key, .core_power }) |need| for ([_]bool{ false, true }) |has| {
        errdefer std.debug.print("{t} {}\n", .{ need, has });
        const gate: sim.Gate = .{ .ability = need, .x0 = 160, .y0 = 0, .x1 = 176, .y1 = ground };
        var m: sim.MoveState = .{ .pos = .init(100, ground - 10) };
        for (0..90) |i| sim.player.step(&m, .{ .buttons = .{ .right = true, .dash = i % 20 < 10 } }, g, &.{gate}, if (has) @as(u32, 1) << @intCast(@backingInt(need)) else 0);
        try testing.expectEqual(has, m.pos.x > 180);
        try testing.expectEqual(!has, m.pos.x < 161);
    };
    const hatch: sim.Gate = .{ .ability = .red_key, .x0 = 80, .y0 = 160, .x1 = 160, .y1 = 176 };
    for ([_]u32{ 0, 1 << @backingInt(sim.Ability.red_key) }) |abilities| {
        var m: sim.MoveState = .{ .pos = .init(120, 60) };
        for (0..60) |_| sim.player.step(&m, .{}, g, &.{hatch}, abilities);
        try testing.expectEqual(abilities == 0, m.pos.y == 150);
    }
}

/// Hungry, for creatures that only then look for prey.
fn starve(a: *Arena, uid: u32) void {
    a.get(uid).?.data.creature.appetite = 0;
}

test "predators hunt their prey once hungry, and are full after a kill" {
    var a: Arena = try .init();
    defer a.deinit();
    const hunter = a.beast(.burrower, 200, true);
    const prey = a.beast(.skitter, 260, false);
    a.get(prey).?.hp = 10;
    a.get(hunter).?.data.creature.appetite = 3;
    a.wait(120);
    try testing.expectEqual(10, a.get(prey).?.hp);
    a.wait(600);
    try testing.expectEqual(null, a.get(prey));
    const c = a.get(hunter).?.data.creature;
    try expect(c.fed > 0 and c.target.isNone());
}

test "rivals fight their own kind, and skitters turn on their wounded" {
    var a: Arena = try .init();
    defer a.deinit();
    const one = a.beast(.bulwark, 150, true);
    const two = a.beast(.bulwark, 230, true);
    a.wait(300);
    try expect(a.get(one) == null or a.get(two) == null or a.get(one).?.hp < a.get(one).?.max_hp or a.get(two).?.hp < a.get(two).?.max_hp);

    var b: Arena = try .init();
    defer b.deinit();
    const strong = b.beast(.skitter, 200, true);
    const weak = b.beast(.skitter, 240, false);
    starve(&b, strong);
    b.wait(200);
    try testing.expectEqual(b.get(weak).?.max_hp, b.get(weak).?.hp);
    b.get(weak).?.hp = 8;
    b.wait(300);
    try testing.expectEqual(null, b.get(weak));
}

test "whoever is attacked by another creature fights back" {
    var a: Arena = try .init();
    defer a.deinit();
    const horn = a.beast(.mosshorn, 200, true);
    const biter = a.beast(.burrower, 240, true);
    _ = a.r.hurt(a.get(horn).?, 5, .kinetic, a.get(biter).?.ref(), .zero);
    try testing.expectEqual(biter, a.get(horn).?.data.creature.target.uid);
}

test "food that a player puts down makes peace until someone breaks it" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(300, &.{});
    a.give(p, .ingredient, @backingInt(sim.defs.Ingredient.biomass), 3);
    const beast = a.beast(.skitter, 180, true);
    a.r.putDown(a.get(p).?, a.item(p, .ingredient, @backingInt(sim.defs.Ingredient.biomass)).id);
    a.get(p).?.invuln = 1000;
    a.wait(240);
    try expect(a.get(beast).?.data.creature.fed > 0);
    a.get(p).?.invuln = 0;
    a.get(p).?.hp = 100;
    a.warp(p, a.get(beast).?.pos.x, ground - 10);
    a.wait(600);
    try testing.expectEqual(100, a.get(p).?.hp);
    // One bite of three.
    var left_over: i32 = 0;
    for (a.r.ents()) |*e| if (e.kind == .pickup) {
        left_over += e.data.pickup.count;
    };
    try testing.expectEqual(2, left_over);
    _ = a.r.hurt(a.get(beast).?, 1, .kinetic, a.get(p).?.ref(), .zero);
    try testing.expectEqual(p, a.get(beast).?.data.creature.target.uid);
    try testing.expectEqual(0, a.get(beast).?.data.creature.fed);
}

test "a full pack still has room for ingredients and keycards" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(200, &.{.sidearm});
    const bag = &a.player(p).bag;
    try expect(bag.add(.weapon, @backingInt(sim.defs.WeaponType.saber), 200, 1, 1) > 0);
    try expect(!bag.hasRoom(.weapon, @backingInt(sim.defs.WeaponType.saber)));
    for (0..3) |part| a.give(p, .part, @intCast(part), 1);
    try expect(bag.carries(.ability, Bag.keyOfPart(0)));
    const chitin = @backingInt(sim.defs.Ingredient.chitin);
    a.give(p, .ingredient, chitin, 40);
    a.r.putDown(a.get(p).?, a.item(p, .ingredient, chitin).id);
    try testing.expectEqual(35, bag.total(.ingredient, chitin));
}

test "loot nobody offered and food of the wrong kind change nothing" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(400, &.{});
    a.give(p, .ingredient, @backingInt(sim.defs.Ingredient.circuit), 1);
    const beast = a.beast(.skitter, 390, true);
    _ = a.r.drop(.ingredient, @backingInt(sim.defs.Ingredient.biomass), .init(390, ground - 8), .{});
    a.r.putDown(a.get(p).?, a.item(p, .ingredient, @backingInt(sim.defs.Ingredient.circuit)).id);
    a.wait(200);
    try testing.expectEqual(0, a.get(beast).?.data.creature.fed);
}

test "hunters find a player they cannot see and others do not" {
    for ([_]struct { sim.defs.Species, bool }{ .{ .stalker, true }, .{ .burrower, true }, .{ .sentry, true }, .{ .skitter, false } }) |case| {
        errdefer std.debug.print("{t}\n", .{case[0]});
        var a: Arena = try .init();
        defer a.deinit();
        // Two walls to jump, and a roofed shelf with steps up to it.
        a.fill(20, floor - 4, 21, floor - 1, .rock, false);
        a.fill(32, 4, 33, floor - 8, .rock, false);
        a.fill(36, floor - 4, 60, floor - 4, .platform, false);
        a.fill(46, floor - 8, 60, floor - 8, .rock, false);
        const p = try a.join(450, &.{});
        a.warp(p, 450, ground - 8 * 8 - 10);
        a.get(p).?.invuln = 1000;
        const beast = a.beast(case[0], 60, true);
        a.get(beast).?.data.creature.appetite = 1000;
        var closest: f32 = 1000;
        for (0..1500) |_| {
            a.wait(1);
            closest = @min(closest, a.get(beast).?.pos.dist(a.get(p).?.pos));
        }
        try testing.expectEqual(case[1], closest < 110);
    }
}

test "an unoxcyte flows after a player, through what is as high as it is and no lower" {
    for ([_]i32{ 4, 3 }) |high| {
        var a: Arena = try .init();
        defer a.deinit();
        a.fill(24, 1, 34, floor - high - 1, .hull, false);
        const p = try a.join(400, &.{});
        const u = a.beast(.unoxcyte, 100, true);
        a.hold(p, .{}, null, 60 * 8);
        const at = a.get(u).?.pos.x;
        if (high == 4) try expect(at > 300) else try expect(at < 24 * 8);
        try expect(a.get(u).?.pos.y + a.get(u).?.half.y <= ground + 1);
    }
}

test "an unoxcyte climbs, and drops where there is nothing to hold" {
    var a: Arena = try .init();
    defer a.deinit();
    a.fill(30, 12, 50, floor - 1, .rock, false);
    const p = try a.join(320, &.{});
    a.warp(p, 320, 12 * 8 - 10);
    const u = a.beast(.unoxcyte, 150, true);
    a.get(u).?.pos.y = 40;
    a.get(u).?.data.creature.home = .init(100, 40);
    a.hold(p, .{}, null, 90);
    try expect(a.get(u).?.pos.y > 150);
    a.hold(p, .{}, null, 60 * 9);
    try expect(a.get(u).?.pos.y < 12 * 8);
}

test "an unoxcyte lies on the floor, and only leaves it for a living wall" {
    for ([_]bool{ false, true }) |living| {
        var a: Arena = try .init();
        defer a.deinit();
        a.r.living = living;
        const p = try a.join(420, &.{});
        a.get(p).?.invuln = 10000;
        const u = a.beast(.unoxcyte, 100, true);
        const c = &a.get(u).?.data.creature;
        c.shift = 1000;
        a.hold(p, .{}, null, 60);
        for (0..60 * 4) |_| {
            a.hold(p, .{}, null, 1);
            const e = a.get(u).?;
            try testing.expectApproxEqAbs(ground, e.pos.y + e.half.y, 1);
            try expect(e.ground);
        }
        // Up in the air with no way there over the floor.
        c.shift = 0;
        c.away = .init(300, 60);
        a.hold(p, .{}, null, 60 * 6);
        const e = a.get(u).?;
        try testing.expectEqual(living, e.pos.dist(.init(300, 60)) < 30);
        try testing.expectEqual(!living, e.ground);
        if (!living) continue;
        try expect(c.shift > 20 and c.shift < 120);
        c.shift = 0;
        c.away = .init(300, ground - 20);
        a.hold(p, .{}, null, 60 * 2);
        try expect(a.get(u).?.ground);
    }
}

test "an unoxcyte only grabs what it nearly touches" {
    for ([_]f32{ 30, 6 }) |space| {
        var a: Arena = try .init();
        defer a.deinit();
        const p = try a.join(200, &.{});
        a.hold(p, .{}, null, 100);
        const u = a.beast(.unoxcyte, 0, true);
        const e = a.get(u).?;
        e.pos.x = a.get(p).?.pos.x - sim.player.half.x - e.half.x - space;
        e.data.creature.home.x = e.pos.x;
        a.hold(p, .{}, null, 2);
        try testing.expectEqual(space < 10, a.get(u).?.data.creature.state == .windup);
    }
}

/// Stands next to one until it has them.
fn getCaught(a: *Arena, p: u32, u: u32) !void {
    for (0..60 * 8) |_| {
        if (a.player(p).move.held) break;
        a.hold(p, .{}, null, 1);
    }
    try expect(a.player(p).move.held);
    try expect(a.get(u).?.look(null).flags.act);
}

test "an unoxcyte holds on until its victim has attacked enough" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(200, &.{.sidearm});
    const u = a.beast(.unoxcyte, 130, true);
    try getCaught(&a, p, u);
    const at = a.get(p).?.pos;
    const hp = a.get(p).?.hp;
    a.hold(p, .{ .right = true, .jump = true }, null, 90);
    try testing.expectEqual(at, a.get(p).?.pos);
    try expect(a.get(p).?.hp < hp);
    var presses: usize = 0;
    while (a.player(p).move.held and presses < 40) : (presses += 1) {
        a.hold(p, .{ .fire_l = true }, u, 3);
        a.hold(p, .{}, u, 3);
    }
    errdefer std.debug.print("{d} presses\n", .{presses});
    try expect(presses >= 5 and presses <= 10);
    a.hold(p, .{ .right = true }, null, 30);
    try expect(a.get(p).?.pos.x > at.x + 30);
    try expect(!a.player(p).move.held);
}

test "an unoxcyte lets go when frozen, when it dies and when its victim leaves" {
    for (0..3) |how| {
        var a: Arena = try .init();
        defer a.deinit();
        const p = try a.join(200, &.{});
        const u = a.beast(.unoxcyte, 130, true);
        try getCaught(&a, p, u);
        const e = a.get(u).?;
        switch (how) {
            0 => sim.gadgets.chill(&a.r, e, 10),
            1 => {
                a.r.kill(e, .none);
                a.r.tick();
                try expect(a.count(.pickup, null) > 10);
            },
            else => {
                const t = a.r.leave(a.get(p).?);
                try expect(!t.player.move.held);
                a.r.tick();
                try expect(!a.get(u).?.look(null).flags.act);
                continue;
            },
        }
        a.r.tick();
        try expect(!a.player(p).move.held);
    }
}

test "an unoxcyte takes a lot, cannot be swapped with, and kills whoever does nothing" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(200, &.{});
    const u = a.beast(.unoxcyte, 130, true);
    try expect(a.get(u).?.hp > 1500);
    try expect(!sim.gadgets.swapPlaces(&a.r, a.get(p).?, a.get(u).?, 1));
    for (0..60 * 60) |_| {
        if (a.get(p) == null) break;
        a.hold(p, .{}, null, 1);
    }
    try expect(a.get(p) == null);
    try testing.expectEqual(@backingInt(sim.defs.Species.unoxcyte), a.r.events.slice()[0].killer.sub);
}

test "a lockdown shuts everyone in until its terminals are gone" {
    const gates = [_]sim.Gate{.{ .ability = .clearance, .x0 = 8, .y0 = ground - 40, .x1 = 24, .y1 = ground }};
    var a: Arena = .{ .r = try .init(testing.allocator, .{ .w = w, .h = h, .cells = &Arena.hall(), .gates = &gates, .locks = &.{ .init(300, ground), .init(460, ground) }, .seed = 3 }) };
    defer a.deinit();
    const p = try a.join(40, &.{.sidearm});
    a.hold(p, .{}, null, 120);
    try testing.expectEqual(0, a.count(.lock, null));
    a.hold(p, .{ .right = true }, null, 80);
    try testing.expectEqual(2, a.count(.lock, null));
    try expect(!a.player(p).has(.clearance));
    a.hold(p, .{ .left = true }, null, 120);
    try expect(a.get(p).?.pos.x > 28);

    const late = try a.join(20, &.{.sidearm});
    try expect(!a.player(late).has(.clearance));
    const traveler = a.r.leave(a.get(late).?);
    try expect(sim.body.has(traveler.player.abilities, .clearance));

    a.warp(p, 380, ground - 10);
    for (0..2) |_| {
        const lock = for (a.r.ents()) |*e| {
            if (e.kind == .lock) break e.uid;
        } else unreachable;
        for (0..60) |_| {
            if (a.get(lock) == null) break;
            a.hold(p, .{ .fire_l = true }, lock, 30);
        }
        try expect(a.get(lock) == null);
    }
    a.hold(p, .{}, null, 2);
    try expect(a.player(p).has(.clearance));
    a.warp(p, 60, ground - 10);
    a.hold(p, .{ .left = true }, null, 60);
    try expect(a.get(p).?.pos.x < 20);
    a.warp(p, 380, ground - 10);
    a.hold(p, .{}, null, 60);
    try testing.expectEqual(0, a.count(.lock, null));
}

test "a radar does nothing but show, and cannot be upgraded" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(200, &.{ .sidearm, .radar });
    const bag = &a.player(p).bag;
    try expect(bag.holds(.radar));
    a.give(p, .ingredient, @backingInt(sim.defs.Ingredient.circuit), 5);
    a.give(p, .ingredient, @backingInt(sim.defs.Ingredient.crystal), 5);
    try expect(bag.canCraft(sim.defs.recipes[2]) and !bag.canCraft(sim.defs.recipes[3]));
    a.hold(p, .{ .fire_r = true }, null, 60);
    try expect(bag.holds(.radar));
    a.r.selectLayout(a.get(p).?, 3);
    try expect(!bag.holds(.radar));
}

fn scans(a: *Arena) usize {
    var n: usize = 0;
    for (a.r.notices.slice()) |s| n += @intFromBool(s.kind == .scanned);
    return n;
}

test "a scanner reads what it is held on, once, and harms nothing" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(200, &.{.scanner});
    const beast = a.beast(.bulwark, 260, false);
    a.r.notices.len = 0;
    a.hold(p, .{ .fire_l = true }, beast, 70);
    try testing.expectEqual(0, scans(&a));
    a.hold(p, .{ .fire_l = true }, beast, 60);
    try testing.expectEqual(1, scans(&a));
    const n = for (a.r.notices.slice()) |n| {
        if (n.kind == .scanned) break n;
    } else unreachable;
    try testing.expectEqual(@backingInt(sim.entity.Kind.creature), n.item_kind);
    try testing.expectEqual(@backingInt(sim.defs.Species.bulwark), n.item);
    try testing.expectEqual(a.get(beast).?.max_hp, a.get(beast).?.hp);
    try testing.expectEqual(0, a.get(beast).?.data.creature.provoked);

    // Letting go starts over, and looking away loses some of it.
    a.r.notices.len = 0;
    a.player(p).scanned = .{};
    a.hold(p, .{ .fire_l = true }, beast, 1);
    a.hold(p, .{}, beast, 2);
    a.hold(p, .{ .fire_l = true }, beast, 60);
    a.aimed(p, .{ .fire_l = true }, std.math.pi, 5);
    a.hold(p, .{ .fire_l = true }, beast, 60);
    try testing.expectEqual(0, scans(&a));
    a.hold(p, .{ .fire_l = true }, beast, 30);
    try testing.expectEqual(1, scans(&a));
}

test "more of what was scanned before scans at once" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(200, &.{.scanner});
    const first = a.beast(.bulwark, 260, false);
    a.hold(p, .{ .fire_l = true }, first, 130);
    try testing.expectEqual(1, scans(&a));
    a.get(first).?.dead = true;
    for ([_]struct { sim.defs.Species, usize }{ .{ .bulwark, 1 }, .{ .mosshorn, 0 } }) |case| {
        errdefer std.debug.print("{t}\n", .{case[0]});
        a.hold(p, .{}, null, 2);
        const beast = a.beast(case[0], 260, false);
        a.r.notices.len = 0;
        a.hold(p, .{ .fire_l = true }, beast, 15);
        try testing.expectEqual(case[1], scans(&a));
        a.get(beast).?.dead = true;
    }
}

test "a scanner picks a creature over the plant in front of it" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(200, &.{.scanner});
    const beast = a.beast(.mosshorn, 280, false);
    a.r.spawn(.{ .kind = .flora, .pos = .init(240, ground) });
    a.r.flush();
    a.r.notices.len = 0;
    a.hold(p, .{ .fire_l = true }, beast, 140);
    try testing.expectEqual(1, scans(&a));
    for (a.r.notices.slice()) |n| if (n.kind == .scanned) try testing.expectEqual(@backingInt(sim.entity.Kind.creature), n.item_kind);
}

test "a scanner reads bombs and mines that were put down" {
    for ([_]Weapon{ .bombs, .mines }, [_]sim.entity.ShotKind{ .bomb, .mine }) |weapon, kind| {
        errdefer std.debug.print("with {t}\n", .{weapon});
        var a: Arena = try .init();
        defer a.deinit();
        const p = try a.join(200, &.{ weapon, .scanner });
        a.aimed(p, left, -0.3, 3);
        a.aimed(p, .{}, -0.3, 80);
        const placed = for (a.r.ents()) |*e| {
            if (e.shotKind() == kind) break e.uid;
        } else unreachable;
        for ([_]f32{ 5, 13 }) |x| a.r.spawn(.{ .kind = .weapon, .sub = @backingInt(Weapon.scanner), .pos = .init(a.get(p).?.pos.x + x, ground) });
        a.r.flush();
        a.r.notices.len = 0;
        a.hold(p, right, placed, 140);
        try testing.expectEqual(1, scans(&a));
        const n = for (a.r.notices.slice()) |n| {
            if (n.kind == .scanned) break n;
        } else unreachable;
        try testing.expectEqual(@backingInt(sim.entity.Kind.shot), n.item_kind);
        try testing.expectEqual(@backingInt(kind), n.item);
        try expect(a.get(placed) != null);
    }
}

test "a scanner does not see through walls or read bare ground" {
    var a: Arena = try .init();
    defer a.deinit();
    a.fill(29, 1, 30, floor - 1, .rock, false);
    const p = try a.join(200, &.{.scanner});
    const beast = a.beast(.bulwark, 270, false);
    a.r.notices.len = 0;
    a.hold(p, .{ .fire_l = true }, beast, 150);
    a.aimed(p, .{ .fire_l = true }, std.math.pi / 2.0, 150);
    try testing.expectEqual(0, scans(&a));
}

test "a shardback throws its crystals and is soft until they grow back" {
    var a: Arena = try .init();
    defer a.deinit();
    const p = try a.join(100, &.{.sidearm});
    const b = a.beast(.shardback, 200, true);
    a.get(p).?.invuln = 1000;
    var thrown: usize = 0;
    const armored = a.r.hurt(a.get(b).?, 10, .kinetic, .none, .zero);
    const state = &a.get(b).?.data.creature.state;
    for (0..600) |_| {
        a.hold(p, .{}, null, 1);
        thrown = 0;
        for (a.r.ents()) |*e| thrown += @intFromBool(e.shotKind() == .shard);
        if (thrown > 0) break;
    }
    try testing.expectEqual(6, thrown);
    try testing.expectEqual(.recover, state.*);
    try expect(a.r.hurt(a.get(b).?, 10, .kinetic, .none, .zero) > armored * 1.5);
    a.hold(p, .{}, null, 60 * 5);
    try expect(a.get(b).?.data.creature.state != .recover);
}

test "a shardback crawls up walls" {
    var a: Arena = try .init();
    defer a.deinit();
    a.fill(30, floor - 6, 62, floor - 1, .rock, false);
    const b = a.beast(.shardback, 190, true);
    var top: f32 = ground;
    for (0..60 * 40) |_| {
        a.wait(1);
        top = @min(top, a.get(b).?.pos.y);
    }
    try expect(top < ground - 6 * 8);
}

/// One volley from a gun in each hand, by someone standing still.
const Volley = struct {
    len: usize,
    y: [16]f32 = @splat(0),
    told: [2]f32,

    fn fire(weapon: Weapon, spray_seed: u32, room_seed: u64, number: u32) !Volley {
        var a: Arena = .{ .r = try .init(testing.allocator, .{ .w = w, .h = h, .cells = &Arena.hall(), .seed = room_seed, .spray_seed = spray_seed }) };
        defer a.deinit();
        const p = try a.join(200, &.{ weapon, weapon });
        a.r.volley = number;
        _ = a.r.stepPlayer(a.get(p).?, .{ .seq = 1, .buttons = .{ .fire_l = true, .fire_r = true } });
        const shots = a.r.freshEnts();
        const fired = a.r.fired.slice();
        try testing.expectEqual(2, fired.len);
        var v: Volley = .{ .len = shots.len, .told = .{ fired[0].angle, fired[1].angle } };
        for (shots, 0..) |*s, i| v.y[i] = s.vel.y;
        for (fired, 0..) |f, i| {
            const first = &shots[i * shots.len / 2];
            try testing.expectEqual(weapon, f.weapon);
            try testing.expectEqual(first.uid, f.uid);
            if (weapon == .smg) try testing.expectApproxEqAbs(0, Vec2.polar(f.angle).sub(first.vel.normalized()).len(), 1e-4);
        }
        return v;
    }
};

test "players can tell the pattern of a spray from the seed they know" {
    for ([_]Weapon{ .sawn_off, .torch }) |k| {
        const shots = try Volley.fire(k, 7, 1, 40);
        try expect(shots.len >= 2 and shots.y[0] != shots.y[shots.len / 2]);
        try testing.expectEqual([2]f32{ 0, 0 }, shots.told);
        try testing.expectEqual(shots, try Volley.fire(k, 7, 2, 40));
        try expect(shots.y[0] != (try Volley.fire(k, 8, 1, 40)).y[0]);
        try expect(shots.y[0] != (try Volley.fire(k, 7, 1, 41)).y[0]);
    }
}

test "players cannot tell where a single bullet goes until they are told" {
    const shots = try Volley.fire(.smg, 7, 1, 40);
    try testing.expectEqual(2, shots.len);
    try testing.expectEqual(shots, try Volley.fire(.smg, 8, 1, 41));
    var other: usize = 0;
    for (2..10) |seed| other += @intFromBool(!std.meta.eql(shots.told, (try Volley.fire(.smg, 7, seed, 40)).told));
    try expect(other > 5);
}

test "explosions push effects aside that players can work out themselves" {
    var a: Arena = try .init();
    defer a.deinit();
    for (0..Room.max_fx) |_| a.r.emit(.spark, .zero, .zero, 0);
    a.r.emit(.explosion, .init(50, 50), .zero, 0);
    a.r.emit(.spark, .zero, .zero, 0);
    try testing.expectEqual(Room.max_fx, a.r.fx.len);
    try testing.expectEqual(.explosion, a.r.fx.slice()[0].kind);
}

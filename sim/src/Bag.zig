//! What a player carries, in three grids: a row of loadouts of two hands each, a body-shaped grid for worn gear, and a pack.
//! Ingredients and keycards take no room: they are in a pouch without a grid, one stack of each.
const std = @import("std");
const defs = @import("defs.zig");
const Ability = @import("body.zig").Ability;
const WeaponType = defs.WeaponType;

const Bag = @This();

pub const PickupKind = enum(u8) { weapon, ability, ingredient, module, medkit, part };
/// Pieces that make one keycard. All those for the first card come first.
pub const parts_per_key = 3;
pub const part_count = 3 * parts_per_key;
pub const Zone = enum(u8) { hands, body, pack, pouch };
/// How many pairs of hands the row of weapons has. Only one is in use at a time.
pub const layouts = 5;
/// Every item fills at least one of the 112 cells, or is the only one of its kind in the pouch.
pub const max_items = 112 + defs.count(defs.Ingredient) + part_count + part_count / parts_per_key + 1;

pub const Weapon = struct {
    type: WeaponType = .none,
    level: i32 = 1,
    mag: i32 = 0,
    /// 1 is new, 0 is broken.
    condition: f32 = 1,
    reload: f32 = 0,
    cooldown: f32 = 0,
    heat: f32 = 0,
    hold: f32 = 0,
    spin: f32 = 0,
    focus: f32 = 0,
    focus_id: u16 = 0,
    overheated: bool = false,
    held: bool = false,

    pub fn info(w: Weapon) defs.WeaponInfo {
        return w.type.info();
    }

    pub fn big(w: Weapon) bool {
        return w.info().hands == 2;
    }
};

pub const Place = struct { zone: Zone = .pack, x: u8 = 0, y: u8 = 0, rot: u2 = 0 };

pub const Item = struct {
    /// Never reused within a bag, unlike the id clients see.
    uid: u32 = 0,
    id: u8 = 0,
    kind: PickupKind,
    sub: u8,
    count: i32 = 1,
    place: Place = .{},
    /// Out of the way while things are rearranged around it.
    lifted: bool = false,
    /// Only meaningful for weapons.
    weapon: Weapon = .{},

    pub fn is(i: *const Item, kind: PickupKind, sub: u8) bool {
        return i.kind == kind and i.sub == sub;
    }

    pub fn level(i: *const Item) i32 {
        return if (i.kind == .weapon) i.weapon.level else 1;
    }

    pub fn condition(i: *const Item) f32 {
        return if (i.kind == .weapon) i.weapon.condition else 1;
    }
};

buf: [max_items]Item = undefined,
len: usize = 0,
next_uid: u32 = 1,
/// The layout in use.
layout: u8 = 0,

pub fn items(b: *Bag) []Item {
    return b.buf[0..b.len];
}

pub fn view(b: *const Bag) []const Item {
    return b.buf[0..b.len];
}

/// For an ability, how far it can be upgraded by finding it again.
pub fn stack(kind: PickupKind, sub: u8) i32 {
    return switch (kind) {
        .ability => if (isKey(kind, sub) or sub == @backingInt(Ability.thermal_shell)) 1 else 3,
        .ingredient => 99,
        .medkit => 5,
        else => 1,
    };
}

pub fn isKey(kind: PickupKind, sub: u8) bool {
    return kind == .ability and sub >= @backingInt(Ability.red_key);
}

pub fn isPouched(kind: PickupKind, sub: u8) bool {
    return kind == .ingredient or kind == .part or isKey(kind, sub);
}

pub fn isGear(kind: PickupKind, sub: u8) bool {
    return kind == .module or (kind == .ability and !isKey(kind, sub));
}

/// Never dropped, by choice or by death.
pub fn isBound(kind: PickupKind, sub: u8) bool {
    return (kind == .weapon and sub == @backingInt(WeaponType.sidearm)) or (kind == .ability and !isKey(kind, sub));
}

/// Whether there is such an item, for values that come from outside.
pub fn exists(kind: PickupKind, sub: u8) bool {
    return switch (kind) {
        .weapon => sub > 0 and sub < defs.count(WeaponType),
        .ability => sub > 0 and sub <= @backingInt(Ability.core_power),
        .ingredient => sub < defs.count(defs.Ingredient),
        .module => sub < defs.count(defs.Module),
        .medkit => sub == 0,
        .part => sub < part_count,
    };
}

/// The keycard that a piece belongs to.
pub fn keyOfPart(sub: u8) u8 {
    return @backingInt(Ability.red_key) + sub / parts_per_key;
}

/// Whether either hand has one of these in it.
pub fn holds(b: *Bag, t: WeaponType) bool {
    for (0..2) |h| {
        if (b.hand(@intCast(h))) |i| if (i.weapon.type == t) return true;
    }
    return false;
}

/// Whether another one of these would be of any use.
pub fn wants(b: *const Bag, kind: PickupKind, sub: u8) bool {
    return switch (kind) {
        .ability => b.total(kind, sub) < stack(kind, sub),
        .part => !b.carries(kind, sub) and !b.carries(.ability, keyOfPart(sub)),
        else => true,
    };
}

/// A shape or grid as one bit per cell, row by row.
pub const Outline = extern struct { cells: [2]u64 = .{ 0, 0 }, w: u8 = 0, h: u8 = 0 };

pub fn outline(kind: PickupKind, sub: u8, rot: u2) Outline {
    const shape = shapeOf(kind, sub);
    const flat = rot % 2 == 0;
    var o: Outline = .{ .w = @intCast(if (flat) shape[0].len else shape.len), .h = @intCast(if (flat) shape.len else shape[0].len) };
    var cells: Cells = .{ .shape = shape, .at = .{ .rot = rot } };
    var mask: Mask = 0;
    while (cells.next()) |c| mask |= @as(Mask, 1) << @intCast(c[1] * o.w + c[0]);
    o.cells = .{ @truncate(mask), @intCast(mask >> 64) };
    return o;
}

pub fn zoneOutline(z: Zone) Outline {
    const s = size(z);
    var mask: Mask = 0;
    for (0..s.h) |y| for (0..s.w) |x| {
        if (z != .body or body_shape[y][x] == 'X') mask |= bit(z, x, y);
    };
    return .{ .cells = .{ @truncate(mask), @intCast(mask >> 64) }, .w = s.w, .h = s.h };
}

const Shape = []const []const u8;

fn shapeOf(kind: PickupKind, sub: u8) Shape {
    const one: Shape = &.{"X"};
    return switch (kind) {
        .weapon => if (@as(WeaponType, @fromBackingInt(@intCast(sub))).info().hands == 2) &.{"XX"} else one,
        .ability => switch (@as(Ability, @fromBackingInt(@intCast(sub)))) {
            .phase_dash => &.{ "X", "X" },
            .rocket_jump, .power_jump => &.{"X..X"},
            .jetpack => &.{ "XX", "XX" },
            .thermal_shell => &.{ "XX", "XX" },
            else => one,
        },
        .module => switch (@as(defs.Module, @fromBackingInt(@intCast(sub)))) {
            .vital => &.{ "XXX", ".X." },
            .overclock => &.{ "X", "X" },
            .capacitor => &.{ "XX", "XX" },
            .plating => &.{ "XX", "XX", "XX" },
            .servo => &.{ "X", "X", "X" },
            .loader => &.{ "XX", "X." },
        },
        else => one,
    };
}

const body_shape: Shape = &.{ "..XX..", "..XX..", "XXXXXX", "XXXXXX", "X.XX.X", "X.XX.X", ".XXXX.", ".X..X.", ".X..X." };

pub fn size(z: Zone) struct { w: u8, h: u8 } {
    return switch (z) {
        .hands => .{ .w = layouts * 2, .h = 1 },
        .body => .{ .w = 6, .h = 9 },
        .pack => .{ .w = 10, .h = 7 },
        .pouch => .{ .w = 0, .h = 0 },
    };
}

/// One bit per cell of a zone.
const Mask = u128;

fn bit(z: Zone, x: usize, y: usize) Mask {
    return @as(Mask, 1) << @intCast(y * size(z).w + x);
}

/// The largest shape covers six cells.
const max_cells = 6;

/// Yields the grid cells a shape covers when placed, in the order the shape is written.
const Cells = struct {
    shape: Shape,
    at: Place,
    i: usize = 0,

    fn next(c: *Cells) ?[2]usize {
        const w = c.shape[0].len;
        const h = c.shape.len;
        while (c.i < w * h) {
            const x = c.i % w;
            const y = c.i / w;
            c.i += 1;
            if (c.shape[y][x] != 'X') continue;
            // Quarter turns clockwise about the top left corner.
            const cx, const cy = switch (c.at.rot) {
                0 => .{ x, y },
                1 => .{ h - 1 - y, x },
                2 => .{ w - 1 - x, h - 1 - y },
                3 => .{ y, w - 1 - x },
            };
            return .{ c.at.x + cx, c.at.y + cy };
        }
        return null;
    }
};

/// Cells an item would cover, or null if it does not fit the grid there at all.
pub fn cover(kind: PickupKind, sub: u8, at: Place) ?Mask {
    const allowed = switch (at.zone) {
        .hands => kind == .weapon,
        .body => isGear(kind, sub),
        .pack => !isPouched(kind, sub),
        .pouch => false,
    };
    if (!allowed) return null;
    // A two-handed weapon has to be in both hands of the same layout.
    if (at.zone == .hands and at.x % 2 != 0 and shapeOf(kind, sub)[0].len == 2) return null;
    const s = size(at.zone);
    var mask: Mask = 0;
    var cells: Cells = .{ .shape = shapeOf(kind, sub), .at = at };
    while (cells.next()) |c| {
        if (c[0] >= s.w or c[1] >= s.h or (at.zone == .body and body_shape[c[1]][c[0]] != 'X')) return null;
        mask |= bit(at.zone, c[0], c[1]);
    }
    return mask;
}

fn covered(i: *const Item, z: Zone) Mask {
    if (i.lifted or i.place.zone != z) return 0;
    return cover(i.kind, i.sub, i.place) orelse 0;
}

/// Cells of a zone taken by anything but the item with this uid.
fn taken(b: *const Bag, z: Zone, except: u32) Mask {
    var mask: Mask = 0;
    for (b.view()) |*i| {
        if (i.uid != except) mask |= covered(i, z);
    }
    return mask;
}

/// First free place, trying unrotated ones first.
fn spot(b: *const Bag, i: *const Item, z: Zone) ?Place {
    const used = b.taken(z, i.uid);
    const s = size(z);
    for (0..4) |rot| for (0..s.h) |y| for (0..s.w) |x| {
        const at: Place = .{ .zone = z, .x = @intCast(x), .y = @intCast(y), .rot = @intCast(rot) };
        const mask = cover(i.kind, i.sub, at) orelse continue;
        if (mask & used == 0) return at;
    };
    return null;
}

fn anySpot(b: *const Bag, i: *const Item) ?Place {
    if (isPouched(i.kind, i.sub)) return if (b.carries(i.kind, i.sub)) null else .{ .zone = .pouch };
    if (i.kind == .weapon) return b.spot(i, .hands) orelse b.spot(i, .pack);
    if (isGear(i.kind, i.sub)) return b.spot(i, .body) orelse b.spot(i, .pack);
    return b.spot(i, .pack);
}

pub fn find(b: *Bag, id: u8) ?*Item {
    for (b.items()) |*i| {
        if (i.id == id) return i;
    }
    return null;
}

pub fn byUid(b: *Bag, uid: u32) ?*Item {
    if (uid == 0) return null;
    for (b.items()) |*i| {
        if (i.uid == uid) return i;
    }
    return null;
}

pub fn first(b: *Bag, kind: PickupKind, sub: u8) ?*Item {
    for (b.items()) |*i| {
        if (i.is(kind, sub)) return i;
    }
    return null;
}

/// What a hand holds. Both hands hold the same two-handed weapon.
pub fn hand(b: *Bag, x: u1) ?*Item {
    return b.inLayout(b.layout, x);
}

pub fn inLayout(b: *Bag, layout: u8, x: u1) ?*Item {
    for (b.items()) |*i| {
        if (covered(i, .hands) & bit(.hands, @as(usize, layout) * 2 + x, 0) != 0) return i;
    }
    return null;
}

pub fn carries(b: *const Bag, kind: PickupKind, sub: u8) bool {
    return b.total(kind, sub) > 0;
}

pub fn total(b: *const Bag, kind: PickupKind, sub: u8) i32 {
    var n: i32 = 0;
    for (b.view()) |*i| {
        if (i.is(kind, sub)) n += i.count;
    }
    return n;
}

pub fn worn(b: *const Bag, kind: PickupKind, sub: u8) u8 {
    var n: u8 = 0;
    for (b.view()) |*i| {
        if (i.place.zone == .body and i.is(kind, sub)) n += 1;
    }
    return n;
}

pub fn hasRoom(b: *const Bag, kind: PickupKind, sub: u8) bool {
    for (b.view()) |*i| {
        if (i.is(kind, sub) and i.count < stack(kind, sub)) return true;
    }
    return b.anySpot(&.{ .kind = kind, .sub = sub }) != null;
}

/// Stores as many as fit, topping up stacks first and equipping what it can. Returns how many were left over.
pub fn add(b: *Bag, kind: PickupKind, sub: u8, count: i32, level: i32, condition: f32) i32 {
    var left = count;
    for (b.items()) |*i| {
        if (!i.is(kind, sub)) continue;
        const n = @min(left, stack(kind, sub) - i.count);
        i.count += n;
        left -= n;
    }
    if (!b.wants(kind, sub)) return left;
    for (b.len..max_items) |_| {
        if (left <= 0) break;
        var item: Item = .{ .kind = kind, .sub = sub, .count = @min(left, stack(kind, sub)) };
        item.place = b.anySpot(&item) orelse break;
        if (kind == .weapon) {
            const t: WeaponType = @fromBackingInt(@intCast(sub));
            item.weapon = .{ .type = t, .level = level, .mag = t.info().mag, .condition = condition };
        }
        item.id = for (1..256) |id| {
            if (b.find(@intCast(id)) == null) break @intCast(id);
        } else unreachable;
        item.uid = b.next_uid;
        b.next_uid += 1;
        b.buf[b.len] = item;
        b.len += 1;
        left -= item.count;
    }
    return left;
}

pub fn remove(b: *Bag, uid: u32) void {
    for (b.items(), 0..) |*i, k| {
        if (i.uid != uid) continue;
        std.mem.copyForwards(Item, b.buf[k .. b.len - 1], b.buf[k + 1 .. b.len]);
        b.len -= 1;
        return;
    }
}

/// Takes from the smallest stacks first.
pub fn spend(b: *Bag, kind: PickupKind, sub: u8, count: i32) bool {
    if (b.total(kind, sub) < count) return false;
    var left = count;
    for (0..max_items) |_| {
        if (left <= 0) break;
        var least: ?*Item = null;
        for (b.items()) |*i| {
            if (i.is(kind, sub) and (least == null or i.count < least.?.count)) least = i;
        }
        const i = least orelse break;
        const n = @min(left, i.count);
        i.count -= n;
        left -= n;
        if (i.count == 0) b.remove(i.uid);
    }
    return true;
}

/// Whether the ingredients are there and, for work on a weapon, a weapon in hand that can take it.
pub fn canCraft(b: *Bag, recipe: defs.Recipe) bool {
    for (recipe.cost) |n| {
        if (b.total(.ingredient, @backingInt(n.item)) < n.count) return false;
    }
    switch (recipe.out) {
        .repair => {
            const i = b.hand(0) orelse return false;
            return i.weapon.info().life > 0 and i.weapon.condition < 0.99;
        },
        .upgrade => |h| {
            const w = (b.hand(h) orelse return false).weapon;
            return w.type != .radar and w.type != .scanner and w.level < 4;
        },
        .heal, .module => return true,
    }
}

/// Moves an item. Whatever was there goes to the spot it came from, or else wherever there is room; if that fails nothing
/// moves.
pub fn move(b: *Bag, uid: u32, to: Place) bool {
    const item = b.byUid(uid) orelse return false;
    if (cover(item.kind, item.sub, to) == null) return false;
    // Displaced items are handled in the order the moved item's cells meet them, which is row by row in its own shape.
    var in_way: [max_cells]u32 = undefined;
    var n: usize = 0;
    var cells: Cells = .{ .shape = shapeOf(item.kind, item.sub), .at = to };
    while (cells.next()) |c| {
        const cell = bit(to.zone, c[0], c[1]);
        for (b.items()) |*o| {
            if (o.uid == uid or covered(o, to.zone) & cell == 0) continue;
            if (std.mem.findScalar(u32, in_way[0..n], o.uid) == null) {
                in_way[n] = o.uid;
                n += 1;
            }
            break;
        }
    }
    if (n == 1) {
        const o = b.byUid(in_way[0]).?;
        if (o.is(item.kind, item.sub) and o.count < stack(item.kind, item.sub)) {
            const k = @min(item.count, stack(item.kind, item.sub) - o.count);
            o.count += k;
            item.count -= k;
            if (item.count == 0) b.remove(uid);
            return true;
        }
    }
    const before = b.*;
    const old = item.place;
    item.place = to;
    for (in_way[0..n]) |o| b.byUid(o).?.lifted = true;
    for (in_way[0..n]) |u| {
        const o = b.byUid(u).?;
        var back: Place = .{ .zone = old.zone, .x = old.x, .y = old.y, .rot = o.place.rot };
        // Two one-handed weapons trade places with a two-handed one as a pair.
        if (old.zone == .hands and to.zone == .hands) back.x = old.x / 2 * 2 + if (item.weapon.big()) o.place.x % 2 else if (o.weapon.big()) 0 else old.x % 2;
        o.place = if (b.fits(o, back)) back else (if (old.zone == .hands) b.anySpot(o) else b.spot(o, .pack)) orelse {
            b.* = before;
            return false;
        };
        o.lifted = false;
    }
    return true;
}

fn fits(b: *const Bag, i: *const Item, at: Place) bool {
    const mask = cover(i.kind, i.sub, at) orelse return false;
    return mask & b.taken(at.zone, i.uid) == 0;
}

/// Hand to pack or back, body to pack or back. Weapons go to the layout in use if it has room, or to the first that does.
pub fn toggle(b: *Bag, uid: u32) bool {
    const item = b.byUid(uid) orelse return false;
    const home: Zone = if (item.kind == .weapon) .hands else .body;
    if (home == .body and !isGear(item.kind, item.sub)) return false;
    const goal: Zone = if (item.place.zone == home) .pack else home;
    const here: Place = .{ .zone = .hands, .x = b.layout * 2 };
    if (goal == .hands) for ([_]Place{ here, .{ .zone = .hands, .x = here.x + 1 } }) |at| {
        if (b.fits(item, at)) return b.move(uid, at);
    };
    if (b.spot(item, goal)) |at| return b.move(uid, at);
    return goal == .hands and b.move(uid, here);
}

/// The next layout in a direction that holds anything, or the current one.
pub fn nextLayout(b: *Bag, forward: bool) u8 {
    for (1..layouts) |k| {
        const n: u8 = @intCast((b.layout + if (forward) k else layouts - k) % layouts);
        if (b.inLayout(n, 0) != null or b.inLayout(n, 1) != null) return n;
    }
    return b.layout;
}

/// Goes back to the sidearm if nothing is left in the layout in use.
pub fn rearm(b: *Bag) void {
    if (b.hand(0) != null or b.hand(1) != null) return;
    const spare = b.first(.weapon, @backingInt(WeaponType.sidearm)) orelse return;
    if (spare.place.zone == .hands) b.layout = spare.place.x / 2 else _ = b.toggle(spare.uid);
}

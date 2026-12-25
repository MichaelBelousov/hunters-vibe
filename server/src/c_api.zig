//! C ABI for core/Native. Functions borrow the caller's memory for the duration of the call.
const std = @import("std");
const sim = @import("sim");
const Bag = sim.Bag;
const Vec2 = sim.Vec2;

comptime {
    _ = @import("host.zig");
}

/// Struct sizes, so a caller built against another layout can refuse to start.
export fn bh_layout() u64 {
    return @as(u64, @sizeOf(sim.MoveState)) | @as(u64, @sizeOf(sim.Input)) << 16 |
        @as(u64, @sizeOf(sim.Cell)) << 32 | @as(u64, @sizeOf(sim.Gate)) << 48;
}

export fn bh_mat_flags(mat: u8) u32 {
    return @bitCast(@as(sim.Mat, @fromBackingInt(@intCast(mat))).flags());
}

export fn bh_player_step(s: *sim.MoveState, input: *const sim.Input, g: sim.Grid, gates: ?[*]const sim.Gate, gate_count: u32, abilities: u32) void {
    const list: []const sim.Gate = if (gates) |p| p[0..gate_count] else &.{};
    sim.player.step(s, input.*, g, list, abilities);
}

/// Copies one row if there is such a row, and returns how many rows there are.
export fn bh_weapon(i: u32, out: ?*sim.defs.WeaponInfo) u32 {
    const n = sim.defs.count(sim.defs.WeaponType);
    if (i < n) out.?.* = @as(sim.defs.WeaponType, @fromBackingInt(@intCast(i))).info();
    return n;
}

export fn bh_species(i: u32, out: ?*sim.defs.SpeciesInfo) u32 {
    const n = sim.defs.count(sim.defs.Species);
    if (i < n) out.?.* = @as(sim.defs.Species, @fromBackingInt(@intCast(i))).info().*;
    return n;
}

const Recipe = extern struct {
    const Cost = extern struct { item: u8, count: u8 };
    cost: [2]Cost,
};

export fn bh_recipe(i: u32, out: ?*Recipe) u32 {
    const n = sim.defs.recipes.len;
    if (i < n) for (&out.?.cost, sim.defs.recipes[i].cost) |*to, c| {
        to.* = .{ .item = @backingInt(c.item), .count = @intCast(c.count) };
    };
    return n;
}

const ItemTraits = packed struct(u32) { exists: bool = false, key: bool = false, gear: bool = false, bound: bool = false, _: u28 = 0 };

export fn bh_item_traits(kind: u8, sub: u8) ItemTraits {
    const k = std.enums.fromInt(Bag.PickupKind, kind) orelse return .{};
    if (!Bag.exists(k, sub)) return .{};
    return .{ .exists = true, .key = Bag.isKey(k, sub), .gear = Bag.isGear(k, sub), .bound = Bag.isBound(k, sub) };
}

export fn bh_ability_level(abilities: u32, ability: u8) u32 {
    return if (ability > 0 and ability < @backingInt(sim.Ability.red_key)) sim.body.level(abilities, @fromBackingInt(@intCast(ability))) else 0;
}

export fn bh_jet_time(abilities: u32) f32 {
    return sim.player.jet_time[sim.body.level(abilities, .jetpack)];
}

export fn bh_key_of_part(sub: u8) u8 {
    return Bag.keyOfPart(sub);
}

export fn bh_wants(list: [*]const Carried, len: u32, layout: u8, kind: u8, sub: u8) bool {
    const b = bagOf(list, len, layout) orelse return false;
    const k = std.enums.fromInt(Bag.PickupKind, kind) orelse return false;
    return Bag.exists(k, sub) and b.wants(k, sub);
}

export fn bh_item_outline(kind: u8, sub: u8, rot: u8, out: *Bag.Outline) void {
    const k = std.enums.fromInt(Bag.PickupKind, kind);
    out.* = if (k != null and Bag.exists(k.?, sub)) Bag.outline(k.?, sub, @truncate(rot)) else .{};
}

export fn bh_zone_outline(zone: u8, out: *Bag.Outline) void {
    out.* = if (std.enums.fromInt(Bag.Zone, zone)) |z| Bag.zoneOutline(z) else .{};
}

/// What a client knows about an item.
const Carried = extern struct { condition: f32, id: u8, kind: u8, sub: u8, count: u8, level: u8, zone: u8, x: u8, y: u8, rot: u8 };

fn bagOf(list: [*]const Carried, len: u32, layout: u8) ?Bag {
    if (len > Bag.max_items or layout >= Bag.layouts) return null;
    var b: Bag = .{ .layout = layout };
    for (list[0..len], b.buf[0..len], 1..) |c, *i, uid| {
        const kind = std.enums.fromInt(Bag.PickupKind, c.kind) orelse return null;
        const zone = std.enums.fromInt(Bag.Zone, c.zone) orelse return null;
        if (!Bag.exists(kind, c.sub)) return null;
        i.* = .{
            .uid = @intCast(uid),
            .id = c.id,
            .kind = kind,
            .sub = c.sub,
            .count = c.count,
            .place = .{ .zone = zone, .x = c.x, .y = c.y, .rot = @truncate(c.rot) },
        };
        if (kind == .weapon) i.weapon = .{ .type = @fromBackingInt(@intCast(c.sub)), .level = c.level, .condition = c.condition };
    }
    b.len = len;
    b.next_uid = len + 1;
    return b;
}

export fn bh_bag_would_move(list: [*]const Carried, len: u32, layout: u8, id: u8, zone: u8, x: u8, y: u8, rot: u8) bool {
    var b = bagOf(list, len, layout) orelse return false;
    const z = std.enums.fromInt(Bag.Zone, zone) orelse return false;
    const i = b.find(id) orelse return false;
    return b.move(i.uid, .{ .zone = z, .x = x, .y = y, .rot = @truncate(rot) });
}

export fn bh_bag_can_craft(list: [*]const Carried, len: u32, layout: u8, recipe: u32) bool {
    var b = bagOf(list, len, layout) orelse return false;
    return recipe < sim.defs.recipes.len and b.canCraft(sim.defs.recipes[recipe]);
}

/// Negative if it cannot be used from there.
export fn bh_use_distance(kind: u8, sub: u8, pos: *const Vec2, at: *const Vec2) f32 {
    const k = std.enums.fromInt(sim.entity.Kind, kind) orelse return -1;
    return sim.Room.useDistance(k, sub, pos.*, at.*) orelse -1;
}

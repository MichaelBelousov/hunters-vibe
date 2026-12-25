//! What a player can ask of their room besides moving and fighting.
const std = @import("std");
const defs = @import("defs.zig");
const Bag = @import("Bag.zig");
const Ability = @import("body.zig").Ability;

pub const Command = union(enum(u8)) {
    /// Items are named by the id clients see.
    move: struct { item: u8, to: Bag.Place },
    use: u8,
    select_layout: u8,
    /// Whether to go forward.
    scroll_layout: bool,
    craft: u8,
    discard: u8,

    pub const size = 6;

    /// Decodes untrusted bytes: which command, then its fields.
    pub fn decode(b: [size]u8) ?Command {
        return switch (b[0]) {
            0 => if (b[2] < defs.count(Bag.Zone)) .{ .move = .{
                .item = b[1],
                .to = .{ .zone = @fromBackingInt(@intCast(b[2])), .x = b[3], .y = b[4], .rot = @truncate(b[5]) },
            } } else null,
            1 => .{ .use = b[1] },
            2 => if (b[1] < Bag.layouts) .{ .select_layout = b[1] } else null,
            3 => .{ .scroll_layout = b[1] != 0 },
            4 => if (b[1] < defs.recipes.len) .{ .craft = b[1] } else null,
            5 => .{ .discard = b[1] },
            else => null,
        };
    }
};

/// Whether an item with this kind and sub id exists.
pub fn isItem(kind: u8, sub: u8) bool {
    if (kind >= defs.count(Bag.PickupKind)) return false;
    return switch (@as(Bag.PickupKind, @fromBackingInt(@intCast(kind)))) {
        .weapon => sub > 0 and sub < defs.count(defs.WeaponType),
        .ability => sub > 0 and sub <= @backingInt(Ability.white_key),
        .module => sub < defs.count(defs.Module),
        .ingredient => sub < defs.count(defs.Ingredient),
        .medkit => sub == 0,
        .part => sub < Bag.part_count,
    };
}

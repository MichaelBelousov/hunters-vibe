//! Numbers behind weapons, creatures and recipes. Names and descriptions live with the user interface.
const std = @import("std");
const Rng = @import("Rng.zig");

pub const DamageType = enum(u8) { kinetic, blade, energy, shock, fire, blast, cold };
pub const WeaponType = enum(u8) {
    none,
    sidearm,
    machine_gun,
    shotgun,
    sniper,
    laser,
    lightning,
    saber,
    halberd,
    nunchuks,
    missiles,
    bombs,
    napalm,
    freeze_ray,
    flame_thrower,
    grenades,
    swapper,
    ricochet,
    wall_gun,
    mines,
    smg,
    sawn_off,
    hand_cannon,
    laser_pistol,
    shock_pistol,
    micro_seekers,
    napalm_pistol,
    frost_pistol,
    torch,
    grenade_pistol,
    swap_cannon,
    disc_cannon,
    rampart,
    mine_launcher,
    bomb_launcher,
    radar,
    scanner,

    pub fn info(t: WeaponType) WeaponInfo {
        return weapons[@backingInt(t)];
    }

    /// The weapon whose behaviour this one shares.
    pub fn kind(t: WeaponType) WeaponType {
        const base = t.info().base;
        return if (base == .none) t else base;
    }

    /// The same weapon in the other size, or none.
    pub fn twin(t: WeaponType) WeaponType {
        if (t == .none or t.info().base != .none) return t.info().base;
        for (weapons, 0..) |w, i| {
            if (w.base == t) return @fromBackingInt(@intCast(i));
        }
        return .none;
    }
};

pub const Module = enum(u8) { vital, overclock, capacitor, plating, servo, loader };
pub const Ingredient = enum(u8) { biomass, chitin, volatiles, crystal, circuit };
pub const Flora = enum(u8) { glow_cap, fire_bulb, frost_lily, shard_bloom, bladder };

pub fn count(comptime T: type) comptime_int {
    return @typeInfo(T).@"enum".field_names.len;
}

/// Cooldown is seconds between shots or swings. Mag 0 means the weapon runs on heat or needs no ammo. Life is how many
/// shots, swings or seconds in use a weapon lasts before it breaks; 0 never wears. A weapon with a base is that weapon in
/// the other size: it behaves the same, scaled by its own numbers and by how many hands it takes.
pub const WeaponInfo = extern struct {
    hands: u8,
    type: DamageType,
    base: WeaponType,
    damage: f32,
    cooldown: f32,
    mag: i32,
    reload: f32,
    life: f32,
};

const weapons = [count(WeaponType)]WeaponInfo{
    .{ .hands = 1, .type = .kinetic, .base = .none, .damage = 0, .cooldown = 1, .mag = 0, .reload = 0, .life = 0 }, // none
    .{ .hands = 1, .type = .kinetic, .base = .none, .damage = 10, .cooldown = 0.34, .mag = 12, .reload = 0.9, .life = 0 }, // sidearm
    .{ .hands = 2, .type = .kinetic, .base = .none, .damage = 8, .cooldown = 0.075, .mag = 40, .reload = 1.6, .life = 700 }, // machine_gun
    .{ .hands = 2, .type = .kinetic, .base = .none, .damage = 10, .cooldown = 0.65, .mag = 5, .reload = 1.7, .life = 120 }, // shotgun
    .{ .hands = 2, .type = .kinetic, .base = .none, .damage = 90, .cooldown = 0.3, .mag = 1, .reload = 2.2, .life = 70 }, // sniper
    .{ .hands = 2, .type = .energy, .base = .none, .damage = 19, .cooldown = 0, .mag = 0, .reload = 0, .life = 80 }, // laser
    .{ .hands = 2, .type = .shock, .base = .none, .damage = 17, .cooldown = 0.24, .mag = 14, .reload = 1.4, .life = 300 }, // lightning
    .{ .hands = 1, .type = .blade, .base = .none, .damage = 24, .cooldown = 0.36, .mag = 0, .reload = 0, .life = 160 }, // saber
    .{ .hands = 2, .type = .blade, .base = .none, .damage = 44, .cooldown = 0.62, .mag = 0, .reload = 0, .life = 200 }, // halberd
    .{ .hands = 1, .type = .shock, .base = .none, .damage = 9, .cooldown = 0.12, .mag = 0, .reload = 0, .life = 500 }, // nunchuks
    .{ .hands = 2, .type = .blast, .base = .none, .damage = 40, .cooldown = 0.4, .mag = 4, .reload = 2.4, .life = 80 }, // missiles
    .{ .hands = 1, .type = .blast, .base = .none, .damage = 70, .cooldown = 0.35, .mag = 4, .reload = 2.6, .life = 55 }, // bombs
    .{ .hands = 2, .type = .fire, .base = .none, .damage = 14, .cooldown = 0.7, .mag = 3, .reload = 2.0, .life = 70 }, // napalm
    .{ .hands = 2, .type = .cold, .base = .none, .damage = 9, .cooldown = 0, .mag = 0, .reload = 0, .life = 80 }, // freeze_ray
    .{ .hands = 2, .type = .fire, .base = .none, .damage = 4, .cooldown = 0.05, .mag = 70, .reload = 2.1, .life = 1100 }, // flame_thrower
    .{ .hands = 2, .type = .blast, .base = .none, .damage = 58, .cooldown = 0.55, .mag = 4, .reload = 2.1, .life = 90 }, // grenades
    .{ .hands = 1, .type = .energy, .base = .none, .damage = 8, .cooldown = 0.7, .mag = 3, .reload = 2.2, .life = 60 }, // swapper
    .{ .hands = 1, .type = .kinetic, .base = .none, .damage = 11, .cooldown = 0.3, .mag = 9, .reload = 1.4, .life = 110 }, // ricochet
    .{ .hands = 1, .type = .energy, .base = .none, .damage = 0, .cooldown = 0.5, .mag = 2, .reload = 4, .life = 35 }, // wall_gun
    .{ .hands = 1, .type = .blast, .base = .none, .damage = 62, .cooldown = 0.45, .mag = 3, .reload = 2.6, .life = 40 }, // mines
    .{ .hands = 1, .type = .kinetic, .base = .machine_gun, .damage = 6, .cooldown = 0.085, .mag = 22, .reload = 1.8, .life = 450 }, // smg
    .{ .hands = 1, .type = .kinetic, .base = .shotgun, .damage = 9, .cooldown = 0.5, .mag = 2, .reload = 2, .life = 75 }, // sawn_off
    .{ .hands = 1, .type = .kinetic, .base = .sniper, .damage = 42, .cooldown = 0.45, .mag = 2, .reload = 2.6, .life = 45 }, // hand_cannon
    .{ .hands = 1, .type = .energy, .base = .laser, .damage = 11, .cooldown = 0, .mag = 0, .reload = 0, .life = 50 }, // laser_pistol
    .{ .hands = 1, .type = .shock, .base = .lightning, .damage = 12, .cooldown = 0.32, .mag = 7, .reload = 1.7, .life = 190 }, // shock_pistol
    .{ .hands = 1, .type = .blast, .base = .missiles, .damage = 24, .cooldown = 0.45, .mag = 2, .reload = 2.8, .life = 45 }, // micro_seekers
    .{ .hands = 1, .type = .fire, .base = .napalm, .damage = 9, .cooldown = 0.7, .mag = 1, .reload = 2.3, .life = 40 }, // napalm_pistol
    .{ .hands = 1, .type = .cold, .base = .freeze_ray, .damage = 6, .cooldown = 0, .mag = 0, .reload = 0, .life = 50 }, // frost_pistol
    .{ .hands = 1, .type = .fire, .base = .flame_thrower, .damage = 3, .cooldown = 0.06, .mag = 34, .reload = 2.4, .life = 700 }, // torch
    .{ .hands = 1, .type = .blast, .base = .grenades, .damage = 42, .cooldown = 0.6, .mag = 2, .reload = 2.5, .life = 55 }, // grenade_pistol
    .{ .hands = 2, .type = .energy, .base = .swapper, .damage = 24, .cooldown = 0.6, .mag = 6, .reload = 1.6, .life = 110 }, // swap_cannon
    .{ .hands = 2, .type = .kinetic, .base = .ricochet, .damage = 13, .cooldown = 0.42, .mag = 14, .reload = 1.2, .life = 150 }, // disc_cannon
    .{ .hands = 2, .type = .energy, .base = .wall_gun, .damage = 0, .cooldown = 0.6, .mag = 4, .reload = 2.8, .life = 60 }, // rampart
    .{ .hands = 2, .type = .blast, .base = .mines, .damage = 66, .cooldown = 0.7, .mag = 5, .reload = 2, .life = 60 }, // mine_launcher
    .{ .hands = 2, .type = .blast, .base = .bombs, .damage = 92, .cooldown = 0.4, .mag = 7, .reload = 2, .life = 100 }, // bomb_launcher
    .{ .hands = 1, .type = .energy, .base = .none, .damage = 0, .cooldown = 1, .mag = 0, .reload = 0, .life = 300 }, // radar
    .{ .hands = 1, .type = .energy, .base = .none, .damage = 0, .cooldown = 1, .mag = 0, .reload = 0, .life = 0 }, // scanner
};

pub const loot = struct {
    const early = [_]WeaponType{ .machine_gun, .shotgun, .saber, .bombs, .nunchuks, .laser, .ricochet, .mines, .flame_thrower, .swapper };
    const late = [_]WeaponType{ .sniper, .lightning, .halberd, .missiles, .napalm, .freeze_ray, .grenades, .wall_gun, .swapper };

    /// Half of all finds come in the other size.
    fn size(rng: *Rng, t: WeaponType) WeaponType {
        return if (rng.chance(0.5) and t.twin() != .none) t.twin() else t;
    }

    const first = [_]WeaponType{ .shotgun, .saber, .machine_gun, .ricochet, .flame_thrower };

    /// Lies where a run begins.
    pub fn starter(rng: *Rng) WeaponType {
        return size(rng, rng.pick(WeaponType, &first));
    }

    pub fn roll(rng: *Rng, ring: u32) WeaponType {
        const list: []const WeaponType = if (rng.chance(0.35 + 0.2 * @as(f32, @floatFromInt(ring)))) &late else &early;
        return size(rng, rng.pick(WeaponType, list));
    }
};

pub const Species = enum(u8) {
    skitter,
    bulwark,
    volt_jelly,
    burrower,
    emberback,
    rimewing,
    stalker,
    sentry,
    mosshorn,
    eel,
    phage,
    unoxcyte,
    shardback,

    pub fn info(s: Species) *const SpeciesInfo {
        return &species[@backingInt(s)];
    }

    pub fn habits(s: Species) Habits {
        return switch (s) {
            .skitter => .{ .prey = .initMany(&.{.phage}), .cannibal = true, .eats = .initMany(&.{ .biomass, .chitin }) },
            .bulwark => .{ .rival = true, .eats = .initMany(&.{.biomass}) },
            .volt_jelly => .{ .eats = .initMany(&.{.circuit}) },
            .burrower => .{ .prey = .initMany(&.{ .skitter, .mosshorn }), .hunts = true, .eats = .initMany(&.{ .biomass, .chitin }) },
            .emberback => .{ .eats = .initMany(&.{.volatiles}) },
            .rimewing => .{ .prey = .initMany(&.{ .skitter, .mosshorn }), .eats = .initMany(&.{ .biomass, .crystal }) },
            .stalker => .{ .prey = .initMany(&.{ .skitter, .mosshorn, .emberback, .burrower }), .rival = true, .hunts = true, .eats = .initMany(&.{.biomass}) },
            .sentry => .{ .prey = std.EnumSet(Species).initMany(&.{ .sentry, .unoxcyte }).complement(), .guard = true, .hunts = true },
            .mosshorn => .{ .eats = .initMany(&.{.biomass}) },
            .eel => .{ .prey = .initMany(&.{ .skitter, .mosshorn }), .eats = .initMany(&.{ .biomass, .chitin }) },
            .phage => .{ .prey = .initMany(&.{ .skitter, .burrower }), .eats = .initMany(&.{.biomass}) },
            .unoxcyte => .{},
            .shardback => .{ .eats = .initMany(&.{.crystal}) },
        };
    }

    /// Fewest and most that live together.
    pub fn pack(s: Species) [2]i32 {
        return switch (s) {
            .skitter, .phage => .{ 2, 4 },
            .bulwark, .stalker, .unoxcyte => .{ 1, 1 },
            .volt_jelly, .emberback, .rimewing => .{ 1, 3 },
            .burrower, .sentry, .eel, .shardback => .{ 1, 2 },
            .mosshorn => .{ 3, 5 },
        };
    }
};

/// What a species makes of other creatures, food and players it cannot see.
pub const Habits = struct {
    /// Attacked when hungry.
    prey: std.EnumSet(Species) = .empty,
    /// Fights any of its own kind that comes close.
    rival: bool = false,
    /// Turns on its own wounded when hungry.
    cannibal: bool = false,
    /// Attacks for duty rather than food, so it is never too full to.
    guard: bool = false,
    /// Goes looking for players it cannot see, and follows them through doors.
    hunts: bool = false,
    /// Makes peace when a player puts one of these down.
    eats: std.EnumSet(Ingredient) = .empty,
};

pub const SpeciesInfo = extern struct {
    /// Attacks players on sight.
    hostile: bool,
    flies: bool,
    drop: Ingredient,
    drop_max: u8,
    hp: f32,
    half_w: f32,
    half_h: f32,
    speed: f32,
    damage: f32,
    sight: f32,
    /// Damage multipliers in DamageType order.
    resist: [count(DamageType)]f32,
};

const species = [count(Species)]SpeciesInfo{
    .{ .hostile = true, .flies = false, .drop = .chitin, .drop_max = 1, .hp = 22, .half_w = 6, .half_h = 4, .speed = 72, .damage = 8, .sight = 150, .resist = .{ 1, 1.2, 1, 1, 2, 1, 1 } }, // skitter
    .{ .hostile = false, .flies = false, .drop = .chitin, .drop_max = 4, .hp = 130, .half_w = 12, .half_h = 9, .speed = 34, .damage = 22, .sight = 130, .resist = .{ 0.9, 0.8, 1, 1, 0.7, 1.7, 1 } }, // bulwark
    .{ .hostile = false, .flies = true, .drop = .crystal, .drop_max = 2, .hp = 40, .half_w = 8, .half_h = 9, .speed = 26, .damage = 14, .sight = 120, .resist = .{ 1.5, 0.7, 1, 0, 1, 1, 1 } }, // volt_jelly
    .{ .hostile = true, .flies = false, .drop = .biomass, .drop_max = 3, .hp = 60, .half_w = 8, .half_h = 7, .speed = 66, .damage = 17, .sight = 150, .resist = .{ 1, 1.3, 1.2, 1, 1, 1.6, 1 } }, // burrower
    .{ .hostile = false, .flies = false, .drop = .volatiles, .drop_max = 3, .hp = 75, .half_w = 10, .half_h = 8, .speed = 24, .damage = 10, .sight = 150, .resist = .{ 1, 1, 0.4, 1, 0, 0.8, 2.2 } }, // emberback
    .{ .hostile = true, .flies = true, .drop = .crystal, .drop_max = 2, .hp = 34, .half_w = 8, .half_h = 6, .speed = 92, .damage = 11, .sight = 170, .resist = .{ 0.6, 1, 1.3, 1, 2.2, 1, 0 } }, // rimewing
    .{ .hostile = true, .flies = false, .drop = .chitin, .drop_max = 3, .hp = 80, .half_w = 11, .half_h = 7, .speed = 98, .damage = 20, .sight = 170, .resist = .{ 1, 1.2, 0, 1.6, 1.2, 1, 1 } }, // stalker
    .{ .hostile = true, .flies = true, .drop = .circuit, .drop_max = 3, .hp = 48, .half_w = 8, .half_h = 7, .speed = 58, .damage = 8, .sight = 190, .resist = .{ 1, 0.9, 1, 2.2, 0.3, 1.2, 1 } }, // sentry
    .{ .hostile = false, .flies = false, .drop = .biomass, .drop_max = 3, .hp = 50, .half_w = 10, .half_h = 8, .speed = 48, .damage = 12, .sight = 130, .resist = .{ 1, 1, 1, 1, 1.8, 1, 1.2 } }, // mosshorn
    .{ .hostile = true, .flies = true, .drop = .biomass, .drop_max = 2, .hp = 30, .half_w = 9, .half_h = 4, .speed = 150, .damage = 13, .sight = 170, .resist = .{ 1, 1, 0.7, 1.8, 0.5, 1.5, 1 } }, // eel
    .{ .hostile = false, .flies = true, .drop = .biomass, .drop_max = 2, .hp = 26, .half_w = 7, .half_h = 7, .speed = 88, .damage = 7, .sight = 170, .resist = .{ 1, 1.3, 1, 0.5, 1.9, 1, 1.5 } }, // phage
    .{ .hostile = true, .flies = false, .drop = .biomass, .drop_max = 1, .hp = 1600, .half_w = 24, .half_h = 22, .speed = 58, .damage = 5, .sight = 400, .resist = .{ 0.8, 1.2, 1, 1, 1.3, 1, 1 } }, // unoxcyte
    .{ .hostile = true, .flies = false, .drop = .crystal, .drop_max = 3, .hp = 90, .half_w = 13, .half_h = 6, .speed = 30, .damage = 11, .sight = 160, .resist = .{ 0.7, 0.9, 0.4, 1, 1, 1.7, 0.8 } }, // shardback
};

pub const Cost = struct { item: Ingredient, count: i32 };

pub const Recipe = struct {
    out: union(enum) { heal, repair, upgrade: u1, module: Module },
    cost: [2]Cost,
};

pub const recipes = [_]Recipe{
    .{ .out = .heal, .cost = .{ .{ .item = .biomass, .count = 2 }, .{ .item = .chitin, .count = 1 } } },
    .{ .out = .repair, .cost = .{ .{ .item = .chitin, .count = 1 }, .{ .item = .circuit, .count = 1 } } },
    .{ .out = .{ .upgrade = 0 }, .cost = .{ .{ .item = .circuit, .count = 2 }, .{ .item = .crystal, .count = 2 } } },
    .{ .out = .{ .upgrade = 1 }, .cost = .{ .{ .item = .circuit, .count = 2 }, .{ .item = .crystal, .count = 2 } } },
    .{ .out = .{ .module = .plating }, .cost = .{ .{ .item = .chitin, .count = 4 }, .{ .item = .circuit, .count = 1 } } },
    .{ .out = .{ .module = .overclock }, .cost = .{ .{ .item = .circuit, .count = 3 }, .{ .item = .volatiles, .count = 2 } } },
    .{ .out = .{ .module = .capacitor }, .cost = .{ .{ .item = .crystal, .count = 4 }, .{ .item = .volatiles, .count = 1 } } },
};

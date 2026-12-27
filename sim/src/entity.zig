//! Everything that lives in a room. Entities refer to each other by Ref, never by pointer, so they can be moved around.
const std = @import("std");
const defs = @import("defs.zig");
const body = @import("body.zig");
const Bag = @import("Bag.zig");
const MoveState = @import("player.zig").MoveState;
const Vec2 = @import("Vec2.zig").Vec2;

pub const Kind = enum(u8) { player, creature, shot, pickup, flora, crate, lamp, terminal, portal, boss, bank, generator, lock };
pub const ShotKind = enum(u8) { bullet, pellet, missile, bomb, napalm, ice_shard, bolt, orb, ember, seeker, flame, grenade, swap, disc, wall_seed, mine, shard };
pub const AiState = enum(u8) { idle, chase, windup, attack, recover };
/// Seconds.
pub const rise_time = 0.7;
pub const BossMove = enum(u8) { dormant, idle, fan, floor, beam, seekers, drones };

pub const Flags = packed struct(u16) {
    left: bool = false,
    burning: bool = false,
    wet: bool = false,
    stunned: bool = false,
    hidden: bool = false,
    elite: bool = false,
    ground: bool = false,
    act: bool = false,
    frozen: bool = false,
    fed: bool = false,
    jet: bool = false,
    _: u5 = 0,
};

/// Names an entity, and still says what it was once it is gone.
pub const Ref = extern struct {
    /// 0 is nobody. Players keep theirs from room to room; everything else is numbered per room.
    uid: u32 = 0,
    kind: Kind = .player,
    sub: u8 = 0,

    pub const none: Ref = .{};
    /// Stands for anything that was left behind in another room.
    pub const elsewhere = std.math.maxInt(u31);

    pub fn eql(a: Ref, b: Ref) bool {
        return a.uid == b.uid;
    }

    pub fn isNone(a: Ref) bool {
        return a.uid == 0;
    }

    pub fn orElse(a: Ref, b: Ref) Ref {
        return if (a.isNone()) b else a;
    }
};

/// Kinds of things a player has scanned. Matches what counts as one entry in core/Net/LogEntry.cs.
pub const Scanned = struct {
    const kinds = defs.count(Kind);
    const span = 64;
    seen: std.StaticBitSet((kinds + defs.count(Bag.PickupKind)) * span) = .empty,

    fn index(e: *const Ent) usize {
        const kind: usize = @backingInt(e.kind);
        return switch (e.kind) {
            .creature, .flora, .bank, .shot => kind * span + e.sub,
            .pickup => (kinds + @as(usize, e.sub)) * span + switch (e.pickupKind().?) {
                .part => e.data.pickup.item / Bag.parts_per_key,
                else => e.data.pickup.item,
            },
            else => kind * span,
        };
    }

    pub fn has(s: *const Scanned, e: *const Ent) bool {
        return s.seen.isSet(index(e));
    }

    pub fn add(s: *Scanned, e: *const Ent) void {
        s.seen.set(index(e));
    }
};

pub const Player = struct {
    move: MoveState,
    bag: Bag = .{},
    /// Derived from the bag by refresh: open-door bits and worn module counts.
    abilities: u32 = 0,
    modules: [defs.count(defs.Module)]u8 = @splat(0),
    /// Whether the generator of the world this player is in runs.
    core_power: bool = false,
    /// Whether that world is their own.
    at_home: bool = false,
    /// In a room whose doors only open once its terminals are gone.
    locked_in: bool = false,
    scoped: bool = false,
    kills: u32 = 0,
    breath: f32 = 1,
    /// Seconds since last losing health.
    unhurt: f32 = 0,
    /// Seconds until a power jump can hit again.
    slam_cool: f32 = 0,
    fire_anim: f32 = 0,
    last_hit_by: Ref = .none,
    scanned: Scanned = .{},
    /// Shots since update `volley` of the room.
    pulls: u32 = 0,
    volley: u32 = 0,
    /// Set when the client's copy of the bag is out of date.
    bag_changed: bool = true,

    pub fn has(p: *const Player, a: body.Ability) bool {
        return body.has(p.abilities, a);
    }

    pub fn module(p: *const Player, m: defs.Module) u32 {
        return p.modules[@backingInt(m)];
    }

    pub fn bounty(p: *const Player) u32 {
        return 1 + p.kills * 2 + @popCount(p.abilities & 0b111110);
    }
};

pub const Creature = struct {
    state: AiState = .idle,
    t: f32,
    hit_cool: f32 = 0,
    provoked: f32 = 0,
    reveal: f32 = 0,
    target: Ref = .none,
    /// Following the target's trail rather than looking at it.
    trailing: bool = false,
    /// Dropping through the platform under it.
    sink: bool = false,
    /// Seconds left of being too full to fight.
    fed: f32 = 0,
    /// Seconds until it hunts for food again.
    appetite: f32 = 0,
    /// Food it is on its way to.
    bait: Ref = .none,
    /// How the target was last seen, for the moments between its death and picking another.
    corpse: Sight = .{},
    home: Vec2,
    /// Where it lives, if it followed someone out of there.
    origin: ?Origin = null,
    hidden: bool,
    shots: i32 = 0,
    /// How firmly it holds its target, from 1 down to 0 for not at all.
    grip: f32 = 0,
    /// Whether it is on the wall behind instead of the floor, and the seconds until it changes that.
    crawling: bool = false,
    shift: f32 = 0,
    /// Seconds until it can turn around again.
    turning: f32 = 0,
    /// Where it is going, whoever is around.
    away: ?Vec2 = null,
};

pub const Origin = struct { room: u16, home: Vec2 };

pub const Sight = struct { pos: Vec2 = .zero, left: bool = false, wet: bool = false };

pub const Shot = struct {
    owner: Ref,
    target: Ref = .none,
    damage: f32,
    life: f32,
    gravity: f32,
    /// Seconds left once lit, negative while unlit.
    fuse: f32 = -1,
    bounces: u32 = 0,
    type: defs.DamageType,
    stuck: bool = false,
    alt: bool = false,
};

pub const Pickup = struct {
    item: u8,
    count: i32,
    level: i32,
    condition: f32 = 1,
    floating: bool,
    /// Whoever put this down has to step away before it is collected again.
    dropped_by: Ref = .none,
    /// Put down by a player, so creatures take it for an offering.
    offered: bool = false,
};

pub const Boss = struct {
    move: BossMove = .dormant,
    phase: u8 = 1,
    step: u32 = 0,
    t: f32 = 0,
    open: bool = false,
};

pub const Ent = struct {
    uid: u32 = 0,
    id: u16 = 0,
    kind: Kind,
    sub: u8 = 0,
    pos: Vec2 = .zero,
    vel: Vec2 = .zero,
    half: Vec2 = .init(4, 4),
    hp: f32 = 1,
    max_hp: f32 = 1,
    angle: f32 = 0,
    burn: f32 = 0,
    wet: f32 = 0,
    stun: f32 = 0,
    invuln: f32 = 0,
    age: f32 = 0,
    chill: f32 = 0,
    frozen: f32 = 0,
    chill_proof: f32 = 0,
    dead: bool = false,
    left: bool = false,
    elite: bool = false,
    ground: bool = false,
    data: Data = .none,

    pub const Data = union(enum) {
        none,
        /// Index into the room's players.
        player: u16,
        creature: Creature,
        shot: Shot,
        pickup: Pickup,
        /// Uses counted at a portal.
        tally: u16,
        boss: Boss,
    };

    pub fn ref(e: *const Ent) Ref {
        return .{ .uid = e.uid, .kind = e.kind, .sub = e.sub };
    }

    pub fn overlaps(e: *const Ent, p: Vec2, half: Vec2) bool {
        return @abs(p.x - e.pos.x) < half.x + e.half.x and @abs(p.y - e.pos.y) < half.y + e.half.y;
    }

    pub fn isBody(e: *const Ent) bool {
        return e.kind == .player or e.kind == .creature;
    }

    pub fn species(e: *const Ent) ?defs.Species {
        return if (e.kind == .creature) @fromBackingInt(@intCast(e.sub)) else null;
    }

    pub fn is(e: *const Ent, s: defs.Species) bool {
        return e.species() == s;
    }

    pub fn shotKind(e: *const Ent) ?ShotKind {
        return if (e.kind == .shot) @fromBackingInt(@intCast(e.sub)) else null;
    }

    pub fn pickupKind(e: *const Ent) ?Bag.PickupKind {
        return if (e.kind == .pickup) @fromBackingInt(@intCast(e.sub)) else null;
    }

    pub const Look = struct { flags: Flags, anim: u8 = 0, a: u8 = 0, b: u8 = 0 };

    /// The part of its state that shows. What `anim`, `a` and `b` mean depends on the kind.
    pub fn look(e: *const Ent, p: ?*Player) Look {
        var l: Look = .{ .flags = .{
            .left = e.left,
            .burning = e.burn > 0,
            .wet = e.wet > 0,
            .stunned = e.stun > 0,
            .elite = e.elite,
            .ground = e.ground,
            .frozen = e.frozen > 0,
        } };
        switch (e.data) {
            // Security terminals take a moment to come out of the floor.
            .none => if (e.kind == .lock) {
                l.anim = std.math.lossyCast(u8, e.age / rise_time * 255);
            },
            .player => if (p) |who| {
                const m = &who.move;
                l.flags.act = who.fire_anim > 0;
                l.flags.hidden = m.dash_time > 0;
                l.flags.jet = m.jet;
                l.anim = if (m.dash_time > 0) 3 else if (m.climb) 5 else if (!e.ground) (if (m.wall != 0) 4 else 2) else @intFromBool(@abs(e.vel.x) > 12);
                l.a = if (who.bag.hand(0)) |i| i.sub else 0;
                l.b = if (who.bag.hand(1)) |i| i.sub else 0;
            },
            .creature => |c| {
                l.flags.hidden = c.hidden;
                l.flags.fed = c.fed > 0;
                l.anim = @backingInt(c.state);
                if (e.is(.unoxcyte)) {
                    l.flags.act = c.grip > 0;
                    l.a = std.math.lossyCast(u8, e.half.x);
                    l.b = std.math.lossyCast(u8, e.half.y);
                }
            },
            .shot => |s| {
                l.anim = @intFromBool(s.stuck or s.fuse >= 0);
            },
            .pickup => |k| {
                l.a = k.item;
                l.b = std.math.lossyCast(u8, if (e.pickupKind() == .weapon) k.level else k.count);
            },
            .tally => |n| {
                l.a = @truncate(n);
                l.b = @intCast(n >> 8);
            },
            .boss => |b| {
                l.anim = @backingInt(b.move);
                l.a = b.phase;
                l.b = @as(u8, @intFromBool(b.open)) | @as(u8, @truncate(b.step & 1)) << 1 | @as(u8, @intFromBool(b.t < 1)) << 2;
            },
        }
        return l;
    }

    /// Explosives that can be set off from outside.
    pub fn isOrdnance(e: *const Ent) bool {
        return switch (e.shotKind() orelse return false) {
            .bomb, .mine, .grenade => true,
            else => false,
        };
    }
};

pub const FxKind = enum(u8) {
    muzzle,
    tracer,
    arc,
    beam,
    slash,
    explosion,
    fireball,
    spark,
    blood,
    death,
    steam,
    pulse,
    splash,
    shatter,
    number,
    warn,
    teleport,
    dust,
    deflect,
    heal,
    frost,
    combo,
    thrust,
    scan,

    /// Whether nobody could tell from anything else they see that it happened.
    pub fn matters(k: FxKind) bool {
        return switch (k) {
            .tracer, .arc, .beam, .slash, .explosion, .fireball, .pulse, .teleport, .frost, .death, .scan => true,
            else => false,
        };
    }
};

pub const Combo = enum(u8) { shatter, thermal_shock, cook_off, overcharge, carom, live_wall };

pub const Fx = extern struct { kind: FxKind, p: u8, a: Vec2, b: Vec2 };

/// One pull of a trigger, however many shots came of it.
pub const Fired = struct {
    /// Index into the room's players.
    player: u16,
    weapon: defs.WeaponType,
    /// Where a single bullet really goes, or the middle of a spray.
    angle: f32,
    /// The first of its shots, unless it made none.
    uid: u32,
};

/// Something a player should be told. What to call it is up to the user interface.
pub const Notice = extern struct {
    player: u32,
    kind: Kind_,
    /// Pickup kind and sub id of the item concerned.
    item_kind: u8 = 0,
    item: u8 = 0,
    /// For `gained`, how many.
    /// `scanned` holds the entity's kind and sub instead, and here the item if it is a pickup.
    level: u8 = 0,

    pub const Kind_ = enum(u8) { no_room, took_ability, took_idle_gear, took, took_to_pack, no_other_layout, nearly_broken, broke, boss_awake, boss_open, boss_enraged, gained, locked_in, unlocked, scanned };
};

pub const Event = extern struct {
    kind: enum(u8) { player_died, boss_died, unoxcyte_died },
    who: Ref,
    killer: Ref,
};

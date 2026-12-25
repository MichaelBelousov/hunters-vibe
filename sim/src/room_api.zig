//! C ABI for whole rooms and for the tables behind them. Players are named by the id they entered with.
const std = @import("std");
const sim = @import("sim");
const Room = sim.Room;
const Vec2 = sim.Vec2;

const gpa = std.heap.smp_allocator;

export fn bh_sin(x: f32) f32 {
    return sim.math.sin(x);
}

export fn bh_cos(x: f32) f32 {
    return sim.math.cos(x);
}

export fn bh_atan2(y: f32, x: f32) f32 {
    return sim.math.atan2(y, x);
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

/// Returns null if there is no memory for it.
export fn bh_room_create(g: sim.Grid, gates: [*]const sim.Gate, gate_count: u32, spawns: [*]const Room.Spawn, spawn_count: u32, ring: u32, seed: u64) ?*Room {
    const r = gpa.create(Room) catch return null;
    r.* = Room.init(gpa, .{
        .w = @intCast(g.w),
        .h = @intCast(g.h),
        .cells = g.cells[0..@intCast(g.w * g.h)],
        .gates = gates[0..gate_count],
        .spawns = spawns[0..spawn_count],
        .ring = ring,
        .seed = seed,
        .max_ents = 1024,
    }) catch {
        gpa.destroy(r);
        return null;
    };
    return r;
}

export fn bh_room_destroy(r: *Room) void {
    r.deinit(gpa);
    gpa.destroy(r);
}

export fn bh_room_enter(r: *Room, id: u32, sub: u8, at: *const Vec2, at_home: bool, core_power: bool) bool {
    var t: Room.Traveler = .init(id, sub);
    t.player.at_home = at_home;
    t.player.core_power = core_power;
    Room.refresh(&t.ent, &t.player);
    return r.enter(t, at.*) != null;
}

export fn bh_room_transfer(from: *Room, to: *Room, id: u32, at: *const Vec2) bool {
    const e = from.playerById(id) orelse return false;
    return to.enter(from.leave(e), at.*) != null;
}

/// Returns the kind of fixture the player used, or -1.
export fn bh_room_step(r: *Room, id: u32, input: *const sim.Input) i32 {
    const e = r.playerById(id) orelse return -1;
    return if (r.stepPlayer(e, input.*)) |k| @backingInt(k) else -1;
}

export fn bh_room_command(r: *Room, id: u32, bytes: *const [sim.Command.size]u8) void {
    const e = r.playerById(id) orelse return;
    r.run(e, sim.Command.decode(bytes.*) orelse return);
}

export fn bh_room_conjure(r: *Room, id: u32, kind: u8, sub: u8) void {
    const e = r.playerById(id) orelse return;
    if (sim.command.isItem(kind, sub)) r.conjure(e, @fromBackingInt(@intCast(kind)), sub);
}

export fn bh_room_tick(r: *Room) void {
    r.tick();
}

/// Forgets effects, notices and events, once they have been passed on.
export fn bh_room_clear(r: *Room) void {
    r.fx.len = 0;
    r.notices.len = 0;
    r.events.len = 0;
}

export fn bh_room_cells(r: *const Room) [*]const sim.Cell {
    return r.field.cells.ptr;
}

const Words = struct {
    out: []u32,
    len: usize = 0,

    pub fn word(w: *Words, v: u32) void {
        if (w.len < w.out.len) w.out[w.len] = v;
        w.len += 1;
    }
};

/// Writes as many words as fit, and returns how many there are.
export fn bh_room_dump(r: *Room, out: [*]u32, capacity: u32) u32 {
    var words: Words = .{ .out = out[0..capacity] };
    sim.dump.room(r, &words);
    return @intCast(words.len);
}

//! C ABI for the tests that compare these rules with the C# ones. Players are named by the id they entered with.
const std = @import("std");
const sim = @import("sim");
const Room = sim.Room;
const Vec2 = sim.Vec2;

const gpa = std.heap.smp_allocator;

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

export fn bh_world_create(seed: u64) ?*sim.World {
    const w = gpa.create(sim.World) catch return null;
    w.* = sim.World.init(gpa, seed) catch {
        gpa.destroy(w);
        return null;
    };
    return w;
}

export fn bh_world_destroy(w: *sim.World) void {
    w.deinit(gpa);
    gpa.destroy(w);
}

fn number(v: anytype) u32 {
    return @bitCast(@as(i32, @intCast(v)));
}

/// Writes the graph, and returns how many words it takes.
export fn bh_world_dump(w: *const sim.World, out: [*]u32, capacity: u32) u32 {
    var words: Words = .{ .out = out[0..capacity] };
    words.word(w.drafts);
    for (w.targets) |t| for ([_]sim.World.Pos{ t.portal, t.vault, t.key }) |p| {
        words.word(number(p.x));
        words.word(number(p.y));
    };
    for (w.rooms) |*n| {
        for ([_]i32{ n.x, n.y, n.cw, n.ch, n.ring, @backingInt(n.kind), @backingInt(n.theme), @backingInt(n.reward), n.exit_len }) |v| words.word(number(v));
        for (n.exits()) |e| {
            for ([_]i32{ @backingInt(e.side), e.cell.x, e.cell.y, e.neighbor, @backingInt(e.gate), @intFromBool(e.secret) }) |v| words.word(number(v));
        }
    }
    return @intCast(words.len);
}

export fn bh_builder_create() ?*sim.RoomBuilder {
    return sim.RoomBuilder.create(gpa) catch null;
}

export fn bh_builder_destroy(b: *sim.RoomBuilder) void {
    b.destroy(gpa);
}

/// Builds a room and writes its cells, gates, spawns and hub.
export fn bh_builder_dump(b: *sim.RoomBuilder, w: *const sim.World, room: u32, out: [*]u32, capacity: u32) u32 {
    b.build(w, &w.rooms[room]);
    var words: Words = .{ .out = out[0..capacity] };
    const o = b.options();
    for (o.cells) |c| words.word(std.mem.bytesToValue(u32, std.mem.asBytes(&c)));
    words.word(number(o.gates.len));
    for (o.gates) |g| {
        words.word(@backingInt(g.ability));
        for ([_]f32{ g.x0, g.y0, g.x1, g.y1 }) |v| words.word(@bitCast(v));
    }
    words.word(number(o.spawns.len));
    for (o.spawns) |s| {
        for ([_]u32{ @backingInt(s.kind), s.sub, @intFromBool(s.elite), @bitCast(s.pos.x), @bitCast(s.pos.y) }) |v| words.word(v);
    }
    words.word(@bitCast(b.hub.x));
    words.word(@bitCast(b.hub.y));
    return @intCast(words.len);
}

//! A room's whole state as a list of words, for comparing two copies. tests/core/RoomParityTest.cs writes the same list
//! from the C# room.
const std = @import("std");
const entity = @import("entity.zig");
const Room = @import("Room.zig");
const Bag = @import("Bag.zig");
const Vec2 = @import("Vec2.zig").Vec2;
const Ref = entity.Ref;

/// `sink` needs `word(u32)`.
pub fn room(r: *Room, sink: anytype) void {
    const s: Dump(@TypeOf(sink)) = .{ .sink = sink };
    s.put(.{ r.tick_count, @as(u32, @truncate(r.rng.state)), @as(u32, @truncate(r.rng.state >> 32)) });
    s.put(.{r.fx.len});
    for (r.fx.slice()) |f| s.put(.{ f.kind, f.p, f.a, f.b });
    s.put(.{r.events.len});
    for (r.events.slice()) |e| {
        s.put(.{ e.kind, e.who.sub });
        s.source(e.killer);
    }
    s.put(.{r.notices.len});
    for (r.notices.slice()) |n| s.put(.{ n.player, n.kind });
    s.put(.{r.wounds.len});
    for (r.wounds.slice()) |w| s.put(.{ w.cell, w.due });
    s.put(.{r.walls.len});
    for (r.walls.slice()) |w| {
        s.put(.{ w.cell, w.due });
        s.source(w.owner);
    }
    s.put(.{r.ents().len});
    for (r.ents()) |*e| s.ent(r, e);
}

fn Dump(comptime Sink: type) type {
    return struct {
        sink: Sink,

        const Self = @This();

        fn put(s: Self, fields: anytype) void {
            inline for (fields) |f| s.one(f);
        }

        fn one(s: Self, v: anytype) void {
            switch (@TypeOf(v)) {
                f32 => s.sink.word(@bitCast(v)),
                bool => s.sink.word(@intFromBool(v)),
                Vec2 => s.put(.{ v.x, v.y }),
                else => |T| switch (@typeInfo(T)) {
                    .@"enum" => s.sink.word(@backingInt(v)),
                    .int => |i| s.sink.word(if (i.signedness == .signed) @bitCast(@as(i32, v)) else @intCast(v)),
                    else => comptime unreachable,
                },
            }
        }

        /// Whoever caused something may be gone, so only what it was is comparable.
        fn source(s: Self, who: Ref) void {
            if (who.isNone()) s.put(.{ @as(u32, 255), @as(u32, 0) }) else s.put(.{ who.kind, who.sub });
        }

        fn present(s: Self, r: *Room, who: Ref) void {
            s.put(.{if (r.resolve(who)) |e| e.id else 0});
        }

        fn ent(s: Self, r: *Room, e: *entity.Ent) void {
            s.put(.{ e.id, e.kind, e.sub, e.pos, e.vel, e.half, e.hp, e.max_hp, e.angle });
            s.put(.{ e.burn, e.wet, e.stun, e.invuln, e.age, e.chill, e.frozen, e.chill_proof, e.left, e.elite, e.ground });
            switch (e.data) {
                .none => {},
                .player => s.player(r.playerOf(e).?),
                .creature => |c| {
                    s.put(.{ c.state, c.t, c.hit_cool, c.provoked, c.reveal, c.home, c.hidden, c.shots });
                    s.present(r, c.target);
                },
                .shot => |x| {
                    s.put(.{ x.damage, x.life, x.gravity, x.fuse, x.bounces, x.type, x.stuck, x.alt });
                    s.source(x.owner);
                    s.present(r, x.target);
                },
                .pickup => |p| {
                    s.put(.{ p.item, p.count, p.level, p.condition, p.floating });
                    s.present(r, p.dropped_by);
                },
                .tally => |n| s.put(.{n}),
                .boss => |b| s.put(.{ b.move, b.phase, b.step, b.t, b.open }),
            }
        }

        fn player(s: Self, p: *entity.Player) void {
            const m = &p.move;
            s.put(.{ m.pos, m.vel, m.dash_dir, m.coyote, m.buffer, m.dash_time, m.dash_cool, m.drop_time });
            s.put(.{ m.face, m.wall, m.kicked, m.air_jumps, m.ground, m.climb, @as(u16, @bitCast(m.prev)) });
            s.put(.{ p.abilities, p.kills, p.scoped, p.breath, p.fire_anim });
            s.source(p.last_hit_by);
            for (p.modules) |n| s.put(.{n});
            s.put(.{p.bag.len});
            for (p.bag.items()) |*i| {
                s.put(.{ i.id, i.kind, i.sub, i.count, i.place.zone, i.place.x, i.place.y, i.place.rot });
                if (i.kind != .weapon) continue;
                const w = &i.weapon;
                s.put(.{ w.level, w.mag, w.condition, w.reload, w.cooldown, w.heat, w.hold, w.spin, w.focus, w.focus_id, w.overheated, w.held });
            }
            s.put(.{p.bag.layout});
            for (0..Bag.layouts) |l| for ([2]u1{ 0, 1 }) |h| {
                s.put(.{if (p.bag.byUid(p.bag.inLayout(@intCast(l), h))) |i| i.id else 0});
            };
        }
    };
}

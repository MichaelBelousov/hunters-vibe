//! How much traffic one room makes when everyone in it shoots without pause. The room runs the real rules on one thread
//! and sends every player the trial format of Swarm.zig over real sockets. All rates are per second of game time, so
//! they hold even for a crowd too large to simulate as fast as it plays.
const std = @import("std");
const builtin = @import("builtin");
const sim = @import("sim");
const Udp = @import("udp");
const Swarm = @import("Swarm.zig");
const Audience = @import("Audience.zig");
const Flight = @import("Flight.zig");
const protocol = Udp.protocol;
const linux = std.os.linux;
const Io = std.Io;
const Address = Io.net.IpAddress;
const Vec2 = sim.Vec2;
const WeaponType = sim.defs.WeaponType;

comptime {
    if (builtin.os.tag != .linux) @compileError("the crowd test uses io_uring and epoll, so it only runs on Linux");
}

const usage =
    \\usage: crowd [options]
    \\  --players 100,250,500,1000  how many share the room, one step after another
    \\  --weapons LEFT,RIGHT        what everyone holds, by default the two one-handed weapons that shoot most.
    \\                              `list` shows all that shoot, and how much
    \\  --hz 20                     updates per second to each player: 60 divided by a whole number
    \\  --aim-bits 7                how finely bullets are aimed, from 3 to 16
    \\  --max-shots N               most shots in one update. Any more are left out, evenly
    \\  --room 4x2                  size of the room in screens. The largest ordinary one is 2x2 or 3x1
    \\  --replay yes                also fly every bullet the way a client would, and compare whom it hits. Only means
    \\                              something for weapons that shoot straight
    \\  --seconds 4                 game time to measure at each step
    \\
;

const rate = sim.player.ticks_per_second;
const tick_ns = std.time.ns_per_s / rate;
const cell_w = sim.RoomBuilder.cell_w;
const cell_h = sim.RoomBuilder.cell_h;
/// Enough for the longest-lived bullets to come and go.
const warmup_ticks = rate * 3 / 2;
/// A step gives up after this long, and reports what it has.
const max_wall_ns = 40 * std.time.ns_per_s;
const max_players = 4000;
/// Everything in flight, and everyone.
const max_ents = 60_000;
/// IPv4 and UDP.
const headers = 28;
/// Never dies, so the crowd stays as large as it is.
const immortal = 1e9;

const Options = struct {
    steps_buf: [16]usize = .{ 100, 250, 500, 1000 } ++ @as([12]usize, @splat(0)),
    steps_len: usize = 4,
    weapons: ?[2]WeaponType = null,
    list: bool = false,
    interval: usize = 3,
    aim_bits: u5 = 7,
    snap: bool = true,
    max_shots: usize = std.math.maxInt(usize),
    w: u16 = 4,
    h: u16 = 2,
    seconds: usize = 4,
    replay: bool = false,

    fn parse(args: []const [:0]const u8) !Options {
        var o: Options = .{};
        var i: usize = 1;
        while (i < args.len) : (i += 2) {
            if (i + 1 == args.len) return error.BadArgument;
            const name = args[i];
            const value = args[i + 1];
            if (std.mem.eql(u8, name, "--players")) {
                o.steps_len = 0;
                var parts = std.mem.splitScalar(u8, value, ',');
                while (parts.next()) |p| {
                    const n = try std.fmt.parseInt(usize, p, 10);
                    if (n < 2 or n > max_players or o.steps_len == o.steps_buf.len) return error.BadPlayerCount;
                    o.steps_buf[o.steps_len] = n;
                    o.steps_len += 1;
                }
            } else if (std.mem.eql(u8, name, "--weapons")) {
                if (std.mem.eql(u8, value, "list")) {
                    o.list = true;
                    continue;
                }
                var parts = std.mem.splitScalar(u8, value, ',');
                var pair: [2]WeaponType = undefined;
                for (&pair) |*w| w.* = std.meta.stringToEnum(WeaponType, parts.next() orelse return error.NeedsTwoWeapons) orelse return error.NoSuchWeapon;
                if (parts.next() != null) return error.NeedsTwoWeapons;
                for (pair) |w| if (w.info().hands != 1) return error.NotOneHanded;
                o.weapons = pair;
            } else if (std.mem.eql(u8, name, "--hz")) {
                const hz = try std.fmt.parseInt(usize, value, 10);
                if (hz == 0 or rate % hz != 0) return error.NotAFractionOf60;
                o.interval = rate / hz;
            } else if (std.mem.eql(u8, name, "--snap")) {
                o.snap = std.mem.eql(u8, value, "yes");
            } else if (std.mem.eql(u8, name, "--aim-bits")) {
                o.aim_bits = try std.fmt.parseInt(u5, value, 10);
                if (o.aim_bits < 3 or o.aim_bits > 16) return error.BadArgument;
            } else if (std.mem.eql(u8, name, "--max-shots")) {
                o.max_shots = try std.fmt.parseInt(usize, value, 10);
            } else if (std.mem.eql(u8, name, "--room")) {
                const x = std.mem.findScalar(u8, value, 'x') orelse return error.BadArgument;
                o.w = try std.fmt.parseInt(u16, value[0..x], 10);
                o.h = try std.fmt.parseInt(u16, value[x + 1 ..], 10);
                if (o.w == 0 or o.h == 0 or o.w > 16 or o.h > 16) return error.BadRoomSize;
            } else if (std.mem.eql(u8, name, "--replay")) {
                o.replay = std.mem.eql(u8, value, "yes");
            } else if (std.mem.eql(u8, name, "--seconds")) {
                o.seconds = try std.fmt.parseInt(usize, value, 10);
                if (o.seconds == 0) return error.BadArgument;
            } else return error.BadArgument;
        }
        return o;
    }
};

/// A walled room with rows of platforms.
fn makeRoom(gpa: std.mem.Allocator, w: u16, h: u16, players: usize) !sim.Room {
    const tw = w * cell_w;
    const th = h * cell_h;
    const cells = try gpa.alloc(sim.Cell, @as(usize, tw) * th);
    defer gpa.free(cells);
    for (cells, 0..) |*c, i| {
        const x = i % tw;
        const y = i / tw;
        const wall = x == 0 or y == 0 or x == tw - 1 or y == th - 1;
        c.* = .{ .mat = if (wall) .bedrock else if (y % 9 == 0 and x / 12 % 4 != y / 9 % 4) .platform else .empty };
    }
    return .init(gpa, .{ .w = tw, .h = th, .cells = cells, .seed = 1, .max_ents = max_ents, .max_players = @intCast(players) });
}

/// Plays one of the crowd.
const Bot = struct {
    uid: u32,
    target: usize = 0,
    buttons: sim.Buttons = .{},
    seq: u32 = 0,

    fn think(b: *Bot, random: std.Random, crowd: usize) void {
        if (random.uintLessThan(u8, rate / 4) != 0) return;
        b.target = random.uintLessThan(usize, crowd);
        const r = random.int(u8);
        b.buttons = .{ .left = r & 3 == 0, .right = r & 3 == 1, .jump = r & 4 != 0, .down = r & 56 == 0, .fire_l = true, .fire_r = true };
    }
};

fn arm(r: *sim.Room, e: *sim.entity.Ent, weapons: [2]WeaponType, random: std.Random) !void {
    const p = r.playerOf(e).?;
    p.bag.len = 0;
    for (weapons) |w| {
        if (sim.Room.give(e, p, .weapon, @backingInt(w), .{}) != 0) return error.NoRoomForWeapon;
    }
    for (0..2) |x| {
        const i = p.bag.hand(@intCast(x)) orelse return error.WeaponNotInHand;
        // Anywhere between one reload and the next, so that not everyone reloads at once.
        const info = i.weapon.info();
        const firing = @as(f32, @floatFromInt(info.mag)) * info.cooldown;
        const at = random.float(f32) * (firing + info.reload);
        if (at < firing) {
            i.weapon.mag = @max(1, info.mag - @as(i32, @intFromFloat(at / info.cooldown)));
        } else {
            i.weapon.mag = 0;
            i.weapon.reload = firing + info.reload - at;
        }
    }
    e.hp = immortal;
    e.max_hp = immortal;
}

fn mags(p: *sim.entity.Player) [2]i32 {
    var out: [2]i32 = @splat(0);
    for (&out, 0..) |*m, x| m.* = if (p.bag.hand(@intCast(x))) |i| i.weapon.mag else 0;
    return out;
}

/// Bullets a second from one of these, held down.
fn bulletsPerSecond(gpa: std.mem.Allocator, w: WeaponType) !f64 {
    const seconds = 60;
    var r = try makeRoom(gpa, 1, 1, 1);
    defer r.deinit(gpa);
    const uid = r.enter(.init(1, 1), .init(cell_w * 4, cell_h * 4)).?.uid;
    var prng: std.Random.DefaultPrng = .init(1);
    try arm(&r, r.resolve(.{ .uid = uid }).?, .{ w, w }, prng.random());
    var made: usize = 0;
    for (1..seconds * rate + 1) |seq| {
        const e = r.resolve(.{ .uid = uid }) orelse return error.BotDied;
        e.hp = immortal;
        _ = r.stepPlayer(e, .{ .seq = @intCast(seq), .buttons = .{ .fire_l = true }, .aim = 40_000 });
        for (r.freshEnts()) |*o| made += @intFromBool(o.kind == .shot);
        r.tick();
    }
    return @as(f64, @floatFromInt(made)) / seconds;
}

const Rated = struct {
    weapon: WeaponType,
    bullets: f64,

    fn more(_: void, a: Rated, b: Rated) bool {
        return a.bullets > b.bullets;
    }
};

/// Every one-handed weapon that shoots when held down, busiest first.
fn rateWeapons(gpa: std.mem.Allocator, buf: *[sim.defs.count(WeaponType)]Rated) ![]Rated {
    var n: usize = 0;
    for (1..sim.defs.count(WeaponType)) |i| {
        const w: WeaponType = @fromBackingInt(@intCast(i));
        if (w.info().hands != 1) continue;
        const bullets = try bulletsPerSecond(gpa, w);
        if (bullets == 0) continue;
        buf[n] = .{ .weapon = w, .bullets = bullets };
        n += 1;
    }
    std.mem.sort(Rated, buf[0..n], {}, Rated.more);
    return buf[0..n];
}

const Inbox = struct {
    packets: u64 = 0,
    bytes: u64 = 0,

    pub fn receive(b: *Inbox, _: Address, data: []const u8, _: *Udp) void {
        b.packets += 1;
        b.bytes += data.len + headers;
    }
};

/// What a client makes of the pictures, next to what really happens.
const Replay = struct {
    gpa: std.mem.Allocator,
    shape: Swarm.Shape,
    truth: Flight,
    client: Flight,
    /// Whom each bullet really hit, and whom the client thinks.
    hits: [2]std.ArrayList(u16) = @splat(.empty),
    /// Fired since the last picture.
    fired: std.ArrayList(struct { hand: u1, turn: u8, aim: f32, offset: Vec2, bullet: Flight.Bullet }) = .empty,
    before: []Swarm.Body,
    now: []Swarm.Body,
    between: []Vec2,
    off: std.ArrayList(f32) = .empty,

    const Verdict = struct { bullets: u64 = 0, right: u64 = 0, hit: u64 = 0, mean_off: f32 = 0, worst_off: f32 = 0, lost: f32 = 0 };

    fn init(gpa: std.mem.Allocator, shape: Swarm.Shape, size: Vec2, count: usize) !Replay {
        const blank: Swarm.Body = .{ .pos = .zero, .aim = 0, .health = 1, .anim = 0 };
        var r: Replay = .{
            .gpa = gpa,
            .shape = shape,
            .truth = .{ .size = size, .damage = try gpa.alloc(f32, count) },
            .client = .{ .size = size, .damage = try gpa.alloc(f32, count) },
            .before = try gpa.alloc(Swarm.Body, count),
            .now = try gpa.alloc(Swarm.Body, count),
            .between = try gpa.alloc(Vec2, count),
        };
        for ([_]*Flight{ &r.truth, &r.client }) |f| @memset(f.damage, 0);
        @memset(r.before, blank);
        @memset(r.now, blank);
        return r;
    }

    fn deinit(r: *Replay) void {
        for ([_]*Flight{ &r.truth, &r.client }) |f| {
            r.gpa.free(f.damage);
            f.bullets.deinit(r.gpa);
        }
        for (&r.hits) |*h| h.deinit(r.gpa);
        r.fired.deinit(r.gpa);
        r.off.deinit(r.gpa);
        r.gpa.free(r.before);
        r.gpa.free(r.now);
        r.gpa.free(r.between);
    }

    fn fire(r: *Replay, who: u16, hand: u1, turn: u8, aim: f32, from: Vec2, s: *const sim.entity.Ent) !void {
        const shot = &s.data.shot;
        const bullet: Flight.Bullet = .{
            .id = @intCast(r.hits[0].items.len),
            .owner = who,
            .pos = s.pos,
            .vel = s.vel,
            .half = s.half.x,
            .life = shot.life,
            .gravity = shot.gravity,
            .damage = shot.damage,
        };
        for (&r.hits) |*h| try h.append(r.gpa, Flight.flying);
        try r.fired.append(r.gpa, .{ .hand = hand, .turn = turn, .aim = aim, .offset = s.pos.sub(from), .bullet = bullet });
        try r.truth.bullets.append(r.gpa, bullet);
    }

    /// Lets the client play the time since the last picture, now that the next has come. It knows how many shots each
    /// hand made but not when, so it spreads them out.
    fn show(r: *Replay, swarm: *const Swarm, interval: usize) !void {
        std.mem.swap([]Swarm.Body, &r.before, &r.now);
        @memcpy(r.now, r.before);
        for (0..swarm.len) |i| try Swarm.read(r.shape, swarm.part(i), r.now);
        for (1..interval + 1) |j| {
            const part = @as(f32, @floatFromInt(j)) / @as(f32, @floatFromInt(interval));
            for (r.between, r.before, r.now) |*p, a, b| p.* = a.pos.lerp(b.pos, part);
            r.client.step(r.between, r.hits[1].items);
            for (r.fired.items) |f| {
                const who = &r.now[f.bullet.owner];
                const shots = who.fired[f.hand];
                if (f.turn >= shots or j != (f.turn + 1) * interval / (@as(usize, shots) + 1) + 1) continue;
                var b = f.bullet;
                // The same spread, around the aim that was sent.
                const turn: Vec2 = .polar(who.aim - f.aim);
                b.vel = .init(b.vel.x * turn.x - b.vel.y * turn.y, b.vel.x * turn.y + b.vel.y * turn.x);
                b.pos = r.between[b.owner].add(f.offset);
                try r.client.bullets.append(r.gpa, b);
            }
        }
        r.fired.clearRetainingCapacity();
    }

    /// Notes how far off the client's idea of everyone's health is, as if it was then put right.
    fn correct(r: *Replay, v: *Verdict) !void {
        for (r.truth.damage, r.client.damage) |*a, *b| {
            try r.off.append(r.gpa, @abs(a.* - b.*));
            v.lost += a.*;
            a.* = 0;
            b.* = 0;
        }
    }

    /// Starts counting from here, with everyone's health known.
    fn begin(r: *Replay) void {
        for ([_]*Flight{ &r.truth, &r.client }) |f| @memset(f.damage, 0);
        r.off.clearRetainingCapacity();
    }

    fn judge(r: *Replay, v: *Verdict) void {
        for (r.hits[0].items, r.hits[1].items) |a, b| {
            if (a == Flight.flying or b == Flight.flying) continue;
            v.bullets += 1;
            v.hit += @intFromBool(a != Flight.nobody);
            v.right += @intFromBool(a == b);
        }
        if (r.off.items.len == 0) return;
        std.mem.sort(f32, r.off.items, {}, std.sort.asc(f32));
        var total: f32 = 0;
        for (r.off.items) |o| total += o;
        const n: f32 = @floatFromInt(r.off.items.len);
        v.mean_off = total / n;
        v.lost /= n;
        v.worst_off = r.off.items[r.off.items.len * 99 / 100];
    }
};

const Result = struct {
    ticks: u64 = 0,
    wall_ns: i96 = 0,
    /// Processor time.
    rules_ns: u64 = 0,
    network_ns: u64 = 0,
    bullets: u64 = 0,
    in_flight: u64 = 0,
    shots: u64 = 0,
    shots_told: u64 = 0,
    shots_due: u64 = 0,
    out_packets: u64 = 0,
    out_bytes: u64 = 0,
    bits: u64 = 0,
    bullet_bits: u64 = 0,
    beat_bits: u64 = 0,
    in: Inbox = .{},
    arrived: u64 = 0,
    /// What today's format would send: every bullet in every update, 24 times a second.
    today_bytes: u64 = 0,
    replay: Replay.Verdict = .{},

    fn perSecond(r: *const Result, n: u64) f64 {
        return @as(f64, @floatFromInt(n)) * rate / @as(f64, @floatFromInt(r.ticks));
    }

    fn core(r: *const Result, ns: u64) f64 {
        return 100 * @as(f64, @floatFromInt(ns)) / @as(f64, @floatFromInt(r.ticks * tick_ns));
    }
};

fn threadTime() u64 {
    var ts: linux.timespec = undefined;
    _ = linux.clock_gettime(.THREAD_CPUTIME_ID, &ts);
    return @as(u64, @intCast(ts.sec)) * std.time.ns_per_s + @as(u64, @intCast(ts.nsec));
}

/// Bytes on the wire for this much data.
fn wire(payload: usize) u64 {
    return payload + headers * (std.math.divCeil(usize, payload, protocol.max_packet) catch unreachable);
}

fn play(io: Io, gpa: std.mem.Allocator, o: *const Options, weapons: [2]WeaponType, count: usize) !Result {
    var prng: std.Random.DefaultPrng = .init(count);
    const random = prng.random();
    var room = try makeRoom(gpa, o.w, o.h, count);
    defer room.deinit(gpa);
    const bots = try gpa.alloc(Bot, count);
    defer gpa.free(bots);
    for (bots, 0..) |*b, i| {
        const row: f32 = @floatFromInt(9 * random.intRangeAtMost(u16, 1, o.h * cell_h / 9 - 1));
        const x = 16 + random.float(f32) * (room.width() - 32);
        const e = room.enter(.init(@intCast(i + 1), 1), .init(x, (row - 3) * sim.grid.tile)) orelse return error.RoomFull;
        b.* = .{ .uid = e.uid };
        try arm(&room, e, weapons, random);
    }

    const any: Address = .{ .ip4 = .loopback(0) };
    const socket = try any.bind(io, .{ .mode = .dgram, .protocol = .udp });
    defer socket.close(io);
    const udp = try Udp.create(gpa, socket.handle);
    defer udp.destroy();
    const fds = try gpa.alloc(linux.fd_t, count);
    defer gpa.free(fds);
    const addresses = try gpa.alloc(Address, count);
    defer gpa.free(addresses);
    var ticker: std.atomic.Value(u32) = .init(0);
    var stands: [4]Audience = undefined;
    var threads: [4]std.Thread = undefined;
    var ready: usize = 0;
    var running: usize = 0;
    defer {
        _ = ticker.fetchOr(Audience.over, .release);
        for (threads[0..running]) |t| t.join();
        for (stands[0..ready]) |*a| a.deinit();
    }
    for (&stands, 0..) |*a, i| {
        const from = count * i / stands.len;
        const to = count * (i + 1) / stands.len;
        a.* = try .init(socket.address, fds[from..to], addresses[from..to], &ticker);
        ready += 1;
    }
    for (&stands, &threads) |*a, *t| {
        t.* = try .spawn(.{}, Audience.run, .{a});
        running += 1;
    }

    const positions = try gpa.alloc(sim.Vec2, count);
    defer gpa.free(positions);
    const bodies = try gpa.alloc(Swarm.Body, count);
    defer gpa.free(bodies);
    for (positions) |*p| p.* = .zero;
    const swarm = try gpa.create(Swarm);
    defer gpa.destroy(swarm);
    swarm.len = 0;
    var fastest: f32 = 1;
    for (weapons) |w| fastest = @min(fastest, w.info().cooldown);
    // Rounded so that upgrades which quicken a weapon a little still fit.
    const between_shots = @max(1, @as(usize, @intFromFloat(fastest * rate)));
    const shape: Swarm.Shape = .init(room.width(), room.height(), std.math.divCeil(usize, o.interval, between_shots) catch unreachable, o.aim_bits, rate / o.interval);
    const fired = try gpa.alloc([2]u8, count);
    defer gpa.free(fired);
    @memset(fired, .{ 0, 0 });
    const shot_aim = try gpa.alloc(f32, count);
    defer gpa.free(shot_aim);
    var replay: ?Replay = if (o.replay) try .init(gpa, shape, .init(room.width(), room.height()), count) else null;
    defer if (replay) |*r| r.deinit();

    var res: Result = .{};
    var inbox: Inbox = .{};
    var arrived_before: u64 = 0;
    const began = Io.Timestamp.now(io, .awake).nanoseconds;
    var from = began;
    var next = began;
    for (1..warmup_ticks + o.seconds * rate + 1) |t| {
        if (t == warmup_ticks + 1) {
            res = .{};
            inbox = .{};
            if (replay) |*r| r.begin();
            for (&stands) |*a| arrived_before += a.packets.load(.monotonic);
            from = Io.Timestamp.now(io, .awake).nanoseconds;
        }
        next = @max(next + tick_ns, Io.Timestamp.now(io, .awake).nanoseconds);
        const cpu0 = threadTime();
        try udp.receiveUntil(next, &inbox);
        const cpu1 = threadTime();

        const crowd = room.ents();
        for (crowd) |*e| if (e.data == .player) {
            positions[e.data.player] = e.pos;
        };
        for (crowd) |*e| {
            if (e.data != .player) continue;
            const i = e.data.player;
            const p = room.playerOf(e).?;
            const b = &bots[i];
            b.think(random, count);
            b.seq += 1;
            const exact = positions[b.target].sub(e.pos).add(.init(0.1, 0)).angle();
            const angle = if (o.snap) shape.snap(exact) else exact;
            const before = mags(p);
            const had = room.freshEnts().len;
            const buttons = b.buttons;
            _ = room.stepPlayer(e, .{ .seq = b.seq, .buttons = buttons, .aim = @intFromFloat(@mod(angle / std.math.tau, 1) * 65535) });
            const made = room.freshEnts()[had..];
            const after = mags(p);
            const both = after[0] < before[0] and after[1] < before[1];
            for (made, 0..) |*s, k| {
                if (s.kind != .shot) continue;
                res.bullets += 1;
                const hand: u1 = if (both) @intFromBool(k >= made.len / 2) else @intFromBool(after[1] < before[1]);
                if (replay) |*r| try r.fire(i, hand, fired[i][hand], angle, e.pos, s);
            }
            for (before, after, 0..) |was, is, hand| {
                if (is >= was) continue;
                fired[i][hand] = @min(fired[i][hand] + 1, shape.mostFired());
                shot_aim[i] = angle;
                res.shots += 1;
            }
        }
        room.tick();
        for (room.ents()) |*e| if (e.data == .player) {
            e.hp = immortal;
        };
        res.in_flight += room.ents().len - count;
        const cpu2 = threadTime();

        const group = t % o.interval;
        if (group == 0) {
            var due: usize = 0;
            for (fired) |f| due += @as(usize, f[0]) + f[1];
            // Shots over the limit are left out evenly, by counting up to a whole one.
            var share: usize = 0;
            for (fired) |*f| for (f) |*n| {
                res.shots_due += n.*;
                if (due > o.max_shots) {
                    share += n.* * o.max_shots;
                    n.* = @intCast(share / due);
                    share %= due;
                }
                res.shots_told += n.*;
            };
            for (room.ents()) |*e| {
                const p = room.playerOf(e) orelse continue;
                const i = e.data.player;
                const shoots = fired[i][0] + fired[i][1] > 0;
                bodies[i] = .{ .pos = e.pos, .aim = if (shoots) shot_aim[i] else e.angle, .fired = fired[i], .health = e.hp / e.max_hp, .anim = e.look(p).anim };
            }
            try swarm.write(shape, @intCast(t / o.interval), bodies);
            @memset(fired, .{ 0, 0 });
        }
        // Each picture goes out over the ticks until the next, to an equal part of the crowd in each.
        var i = group;
        if (swarm.len > 0) while (i < count) : (i += o.interval) {
            swarm.address(bots[i].seq, &room.players[i].move, 100, 100);
            for (0..swarm.len) |k| {
                const data = swarm.part(k);
                udp.send(addresses[i], data);
                res.out_packets += 1;
                res.out_bytes += data.len + headers;
            }
            res.bits += swarm.bits;
            res.bullet_bits += swarm.bullet_bits;
            res.beat_bits += swarm.beat_bits;
        };
        udp.flush();
        const cpu3 = threadTime();
        _ = ticker.fetchAdd(1, .release);

        res.rules_ns += cpu2 - cpu1;
        res.network_ns += cpu1 - cpu0 + cpu3 - cpu2;
        if (t % 5 == 0 or t % 5 == 2) res.today_bytes += count * wire(90 + room.ents().len * protocol.ent_size + room.fx.len * protocol.fx_size);
        if (t % 3 == 0) room.fx.len = 0;
        res.ticks += 1;
        if (replay) |*r| {
            for (room.ents()) |*e| if (e.data == .player) {
                positions[e.data.player] = e.pos;
            };
            r.truth.step(positions, r.hits[0].items);
            if (group == 0) try r.show(swarm, o.interval);
            if (t > warmup_ticks and (t - warmup_ticks) % rate == 0) try r.correct(&res.replay);
        }
        if (t > warmup_ticks and Io.Timestamp.now(io, .awake).nanoseconds - began > max_wall_ns) break;
    }
    // Lets the last packets arrive.
    try io.sleep(.fromMilliseconds(50), .awake);
    res.wall_ns = Io.Timestamp.now(io, .awake).nanoseconds - from;
    res.in = inbox;
    for (&stands) |*a| {
        res.arrived += a.packets.load(.monotonic);
        if (a.failure) |e| std.log.warn("a player could not send: {t}", .{e});
    }
    res.arrived -= arrived_before;
    if (replay) |*r| r.judge(&res.replay);
    return res;
}

const header =
    \\          each player  bullets           to each player, KB/s             server, Mbit/s     today's   of one core
    \\players     shots/s  in flight  positions  bullets  health  in all        out       in  format, out  rules  network  arrived
    \\
;

fn mbit(bytes: f64) f64 {
    return bytes * 8 / 1e6;
}

fn print(players: usize, r: *const Result) void {
    const each: f64 = @floatFromInt(players);
    const out = r.perSecond(r.out_bytes);
    std.debug.print("{d:>7} {d:>11.1} {d:>10.0} {d:>10.1} {d:>8.1} {d:>7.1} {d:>7.1} {d:>10.0} {d:>8.1} {d:>12.0} {d:>5.0}% {d:>7.0}% {d:>7.1}%\n", .{
        players,
        r.perSecond(r.bullets) / each,
        r.perSecond(r.in_flight) / rate,
        r.perSecond(r.bits - r.bullet_bits - r.beat_bits) / each / 8000,
        r.perSecond(r.bullet_bits) / each / 8000,
        r.perSecond(r.beat_bits) / each / 8000,
        out / each / 1000,
        mbit(out),
        mbit(r.perSecond(r.in.bytes)),
        mbit(r.perSecond(r.today_bytes)),
        r.core(r.rules_ns),
        r.core(r.network_ns),
        100 * @as(f64, @floatFromInt(r.arrived)) / @as(f64, @floatFromInt(@max(1, r.out_packets))),
    });
    const v = &r.replay;
    if (v.bullets > 0) std.debug.print("        client is right about {d:.1}% of bullets, of which {d:.0}% hit someone. After a second, health is off by {d:.1} on average and {d:.0} at worst (1 in 100), of {d:.0} lost\n", .{
        100 * @as(f64, @floatFromInt(v.right)) / @as(f64, @floatFromInt(v.bullets)),
        100 * @as(f64, @floatFromInt(v.hit)) / @as(f64, @floatFromInt(v.bullets)),
        v.mean_off,
        v.worst_off,
        v.lost,
    });
    if (r.shots_told < r.shots_due) std.debug.print("        {d:.0}% of shots left out\n", .{100 - 100 * @as(f64, @floatFromInt(r.shots_told)) / @as(f64, @floatFromInt(r.shots_due))});
}

pub fn main(init: std.process.Init) !u8 {
    const gpa = std.heap.smp_allocator;
    const options = Options.parse(try init.minimal.args.toSlice(init.arena.allocator())) catch |err| {
        std.debug.print("{t}\n{s}", .{ err, usage });
        return 2;
    };
    var buf: [sim.defs.count(WeaponType)]Rated = undefined;
    const rated = try rateWeapons(gpa, &buf);
    if (options.list) {
        std.debug.print("bullets a second, held down, with reloading\n", .{});
        for (rated) |w| std.debug.print("{d:>5.1}  {t}\n", .{ w.bullets, w.weapon });
        return 0;
    }
    const weapons = options.weapons orelse .{ rated[0].weapon, rated[1].weapon };
    std.debug.print("everyone fires a {t} and a {t} in a room of {d}x{d} screens, updated {d} times a second\n\n{s}", .{
        weapons[0], weapons[1], options.w, options.h, rate / options.interval, header,
    });
    var most: usize = 0;
    var last: f64 = 0;
    for (options.steps_buf[0..options.steps_len]) |players| {
        const r = try play(init.io, gpa, &options, weapons, players);
        print(players, &r);
        if (players > most) {
            most = players;
            last = r.perSecond(r.out_bytes) * 8;
        }
    }
    std.debug.print("\ngoing by {d} players, and traffic growing with the square of the crowd, a link carries about:\n", .{most});
    for ([_]f64{ 1, 2.5, 10, 25 }) |gbit| {
        std.debug.print("{d:>6} Gbit/s {d:>7.0} players in one room\n", .{ gbit, @as(f64, @floatFromInt(most)) * @sqrt(gbit * 1e9 / last) });
    }
    return 0;
}

test {
    _ = Swarm;
    _ = Flight;
}

test "options" {
    const o = try Options.parse(&.{ "crowd", "--weapons", "smg,sidearm", "--hz", "30", "--room", "3x1", "--players", "5,9" });
    try std.testing.expectEqual([2]WeaponType{ .smg, .sidearm }, o.weapons.?);
    try std.testing.expectEqual(2, o.interval);
    try std.testing.expectEqual(3, o.w);
    try std.testing.expectEqual(2, o.steps_len);
    try std.testing.expectError(error.NotOneHanded, Options.parse(&.{ "crowd", "--weapons", "smg,sniper" }));
    try std.testing.expectError(error.NoSuchWeapon, Options.parse(&.{ "crowd", "--weapons", "smg,spoon" }));
    try std.testing.expectError(error.NotAFractionOf60, Options.parse(&.{ "crowd", "--hz", "25" }));
}

test "the busiest weapons come first, and those without bullets not at all" {
    var buf: [sim.defs.count(WeaponType)]Rated = undefined;
    const rated = try rateWeapons(std.testing.allocator, &buf);
    try std.testing.expect(rated.len > 4);
    for (rated[1..], rated[0 .. rated.len - 1]) |b, a| try std.testing.expect(a.bullets >= b.bullets);
    for (rated) |w| try std.testing.expect(w.weapon != .saber and w.weapon != .laser_pistol);
}

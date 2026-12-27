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
const Stats = @import("Stats.zig");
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
    \\                              `list` shows all that shoot, and how much, and
    \\                              `mixed` gives everyone two of those at random
    \\  --hz 20                     updates per second to each player: 60 divided by a whole number
    \\  --max-shots N               most shots in one update. Any more are left out, evenly
    \\  --room 4x2                  size of the room in screens. The largest ordinary one is 2x2 or 3x1
    \\  --replay yes                also fly every bullet the way a client would, and compare whom it hits. Only means
    \\                              something for weapons that shoot straight
    \\  --loss 2                    how many of a hundred packets to the players get lost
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
const headers = Stats.Traffic.headers;
/// What the room thinks everyone has. Health is kept here instead, so that the dead can start over at once and the crowd
/// stays as large as it is.
const immortal = 1e5;
const full_health = 100;
const max_tiles = 4096;

const Options = struct {
    steps_buf: [16]usize = .{ 100, 250, 500, 1000 } ++ @as([12]usize, @splat(0)),
    steps_len: usize = 4,
    weapons: ?[2]WeaponType = null,
    list: bool = false,
    mixed: bool = false,
    interval: usize = 3,
    max_shots: usize = std.math.maxInt(usize),
    w: u16 = 4,
    h: u16 = 2,
    seconds: usize = 4,
    replay: bool = false,
    loss: f32 = 0,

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
                if (std.mem.eql(u8, value, "mixed")) {
                    o.mixed = true;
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
            } else if (std.mem.eql(u8, name, "--max-shots")) {
                o.max_shots = try std.fmt.parseInt(usize, value, 10);
            } else if (std.mem.eql(u8, name, "--room")) {
                const x = std.mem.findScalar(u8, value, 'x') orelse return error.BadArgument;
                o.w = try std.fmt.parseInt(u16, value[0..x], 10);
                o.h = try std.fmt.parseInt(u16, value[x + 1 ..], 10);
                if (o.w == 0 or o.h == 0 or o.w > 16 or o.h > 16) return error.BadRoomSize;
            } else if (std.mem.eql(u8, name, "--replay")) {
                o.replay = std.mem.eql(u8, value, "yes");
            } else if (std.mem.eql(u8, name, "--loss")) {
                o.loss = try std.fmt.parseFloat(f32, value) / 100;
                if (!(o.loss >= 0 and o.loss <= 0.5)) return error.BadArgument;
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
        b.buttons = .{ .left = r & 3 == 0, .right = r & 3 == 1, .jump = r & 4 != 0, .down = r & 56 == 0, .dash = r & 192 == 0, .fire_l = true, .fire_r = true };
    }
};

fn arm(r: *sim.Room, e: *sim.entity.Ent, weapons: [2]WeaponType, random: std.Random) !void {
    const p = r.playerOf(e).?;
    p.bag.len = 0;
    _ = sim.Room.give(e, p, .ability, @backingInt(sim.Ability.phase_dash), .{});
    if (!p.has(.phase_dash)) return error.CannotDash;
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
    // Room for health to come back.
    e.max_hp = 2 * immortal;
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
    traffic: Stats.Traffic = .{},

    pub fn receive(b: *Inbox, _: Address, data: []const u8, _: *Udp) void {
        b.traffic.add(data.len);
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
    fired: std.ArrayList(struct { shot: Swarm.Shot, offset: Vec2, bullet: Flight.Bullet, turn: ?u8 = null }) = .empty,
    /// How many shots of each player the client was told of with this picture.
    heard: []u8,
    known: Swarm.Guns = .{},
    /// News of more guns, and the picture it arrives with.
    coming: ?struct { guns: Swarm.Guns, due: u32 } = null,
    before: []Swarm.Body,
    now: []Swarm.Body,
    /// How far everyone went between the last two pictures, for when the next one is lost.
    pace: []Vec2,
    between: []Vec2,
    /// What the client thinks is left of everyone, and whether that is nothing. It shows a little until the server says
    /// they are dead.
    health: []f32,
    finished: []bool,
    dash_left: []f32,
    safe: []bool,
    /// Whose health came with this picture.
    beats: std.ArrayList(u16) = .empty,
    /// Deaths on their way, and the picture they arrive with.
    deaths: std.ArrayList(struct { who: u16, due: u32 }) = .empty,
    due: u32 = 0,
    off: std.ArrayList(f32) = .empty,
    loss: f32,
    prng: std.Random.DefaultPrng = .init(11),

    const Verdict = struct {
        bullets: u64 = 0,
        right: u64 = 0,
        hit: u64 = 0,
        unseen: u64 = 0,
        mean_off: f32 = 0,
        worst_off: f32 = 0,
        deaths: u64 = 0,
        /// Deaths that the client saw coming, and those it expected but that did not happen.
        expected: u64 = 0,
        mistaken: u64 = 0,
    };

    fn init(gpa: std.mem.Allocator, shape: Swarm.Shape, size: Vec2, count: usize, loss: f32) !Replay {
        const r: Replay = .{
            .gpa = gpa,
            .shape = shape,
            .truth = .{ .size = size, .damage = try gpa.alloc(f32, count) },
            .client = .{ .size = size, .damage = try gpa.alloc(f32, count) },
            .before = try gpa.alloc(Swarm.Body, count),
            .now = try gpa.alloc(Swarm.Body, count),
            .pace = try gpa.alloc(Vec2, count),
            .between = try gpa.alloc(Vec2, count),
            .health = try gpa.alloc(f32, count),
            .finished = try gpa.alloc(bool, count),
            .dash_left = try gpa.alloc(f32, count),
            .safe = try gpa.alloc(bool, count),
            .heard = try gpa.alloc(u8, count),
            .loss = loss,
        };
        for ([_][]f32{ r.truth.damage, r.client.damage, r.dash_left }) |f| @memset(f, 0);
        @memset(r.now, .{ .pos = .zero, .aim = 0, .health = 1, .anim = 0 });
        @memset(r.pace, .zero);
        @memset(r.health, full_health);
        @memset(r.finished, false);
        return r;
    }

    fn fire(r: *Replay, by: Swarm.Shot, from: Vec2, s: *const sim.entity.Ent) !void {
        const o = &s.data.shot;
        const bullet: Flight.Bullet = .{
            .id = @intCast(r.hits[0].items.len),
            .owner = by.player,
            .pos = s.pos,
            .vel = s.vel,
            .half = s.half.x,
            .life = o.life,
            .gravity = o.gravity,
            .damage = o.damage,
        };
        for (&r.hits) |*h| try h.append(r.gpa, Flight.flying);
        try r.fired.append(r.gpa, .{ .shot = by, .offset = s.pos.sub(from), .bullet = bullet });
        try r.truth.bullets.append(r.gpa, bullet);
    }

    fn isLost(r: *Replay) bool {
        return r.prng.random().float(f32) < r.loss;
    }

    pub fn beat(r: *Replay, who: u16) !void {
        try r.beats.append(r.gpa, who);
    }

    pub fn shot(r: *Replay, s: Swarm.Shot) !void {
        for (r.fired.items) |*f| {
            if (f.shot.player == s.player and f.shot.weapon == s.weapon and @abs(f.shot.angle - s.angle) < 0.001) f.turn = r.heard[s.player];
        }
        r.heard[s.player] += 1;
    }

    pub fn guns(r: *Replay, g: Swarm.Guns) !void {
        r.coming = .{ .guns = g, .due = r.due };
    }

    pub fn event(r: *Replay, e: Swarm.Event) !void {
        switch (e) {
            .dash => |d| r.dash_left[d.who] = sim.player.dash_length,
            .status => |c| r.now[c.who].status = c.now,
            // Only to look at. What they do to anyone's health comes with the next correction.
            else => {},
        }
    }

    pub fn died(r: *Replay, who: u16) !void {
        try r.deaths.append(r.gpa, .{ .who = who, .due = r.due });
    }

    pub fn tile(_: *Replay, _: Swarm.Tile) !void {}

    /// Lets the client play the time since the last picture, now that the next has come. It knows how many shots
    /// everyone made but not when, so it spreads them out. Whoever is missing from it goes on as before and does not shoot.
    fn show(r: *Replay, swarm: *const Swarm, news: usize, picture: u32, interval: usize, v: *Verdict) !void {
        std.mem.swap([]Swarm.Body, &r.before, &r.now);
        for (r.now, r.before, r.pace) |*n, b, pace| {
            n.* = b;
            n.pos = b.pos.add(pace);
        }
        for (0..news) |i| {
            r.due = picture;
            // Sent again with every picture until it arrives.
            for (0..16) |_| {
                if (!r.isLost()) break;
                r.due += 1;
            }
            try Swarm.readNews(r.shape, swarm.newsPart(i), r);
        }
        if (r.coming) |c| if (c.due <= picture) {
            r.known = c.guns;
            r.coming = null;
        };
        @memset(r.heard, 0);
        for (0..swarm.len) |i| {
            if (!r.isLost()) try Swarm.read(r.shape, swarm.part(i), r.now, &r.known, r);
        }
        for (r.pace, r.before, r.now) |*pace, a, *b| {
            pace.* = b.pos.sub(a.pos);
            if (pace.len() > 64) pace.* = .zero;
        }
        for (1..interval + 1) |j| {
            const left = 1 - @as(f32, @floatFromInt(j)) / @as(f32, @floatFromInt(interval));
            for (r.between, r.now, r.pace) |*p, b, pace| p.* = b.pos.sub(pace.scale(left));
            for (r.safe, r.dash_left) |*s, *d| {
                s.* = d.* > 0;
                d.* -= sim.player.dt;
            }
            r.client.step(r.between, r.safe, r.hits[1].items);
            for (r.health, r.client.damage, r.now, r.safe, r.finished) |*h, *lost, *b, safe, *finished| {
                h.* -= lost.*;
                lost.* = 0;
                if (b.status.burning and !safe) h.* -= sim.Room.burn_damage * sim.player.dt;
                if (h.* > 0) continue;
                h.* = 1;
                finished.* = true;
            }
            for (r.fired.items) |f| {
                const turn = f.turn orelse continue;
                if (j != (turn + 1) * interval / (@as(usize, r.heard[f.shot.player]) + 1) + 1) continue;
                var b = f.bullet;
                b.pos = r.between[b.owner].add(f.offset);
                try r.client.bullets.append(r.gpa, b);
            }
        }
        for (r.fired.items) |f| {
            if (f.turn == null) r.hits[1].items[f.bullet.id] = Flight.unseen;
        }
        r.fired.clearRetainingCapacity();
        var i: usize = 0;
        while (i < r.deaths.items.len) {
            const d = r.deaths.items[i];
            if (d.due > picture) {
                i += 1;
                continue;
            }
            v.deaths += 1;
            v.expected += @intFromBool(r.finished[d.who]);
            r.finished[d.who] = false;
            r.health[d.who] = full_health;
            _ = r.deaths.swapRemove(i);
        }
        for (r.beats.items) |who| {
            const real = r.now[who].health * full_health;
            try r.off.append(r.gpa, @abs(real - r.health[who]));
            v.mistaken += @intFromBool(r.finished[who]);
            r.finished[who] = false;
            r.health[who] = real;
        }
        r.beats.clearRetainingCapacity();
    }

    fn judge(r: *Replay, v: *Verdict) void {
        for (r.hits[0].items, r.hits[1].items) |a, b| {
            if (a == Flight.flying or b == Flight.flying) continue;
            v.bullets += 1;
            v.hit += @intFromBool(a != Flight.nobody);
            v.right += @intFromBool(a == b);
            v.unseen += @intFromBool(b == Flight.unseen);
        }
        if (r.off.items.len == 0) return;
        std.mem.sort(f32, r.off.items, {}, std.sort.asc(f32));
        var total: f32 = 0;
        for (r.off.items) |o| total += o;
        v.mean_off = total / @as(f32, @floatFromInt(r.off.items.len));
        v.worst_off = r.off.items[r.off.items.len * 99 / 100];
    }
};

/// News of the last pictures, for those who have not got it yet.
const Archive = struct {
    kept: [span]Issue = @splat(.{}),
    /// The pictures whose news each player lacks.
    missing: []u16,
    /// Never arrived.
    dropped: u64 = 0,

    const span = 16;
    const Issue = struct { parts: usize = 0, lens: [Swarm.max_news_parts]usize = undefined, data: [Swarm.max_news_parts][protocol.max_packet]u8 = undefined };

    fn add(a: *Archive, picture: usize, swarm: *const Swarm, parts: usize) void {
        const slot: u4 = @intCast(picture % span);
        const bit = @as(u16, 1) << slot;
        const issue = &a.kept[slot];
        issue.parts = parts;
        for (0..parts) |i| {
            const data = swarm.newsPart(i);
            issue.lens[i] = data.len;
            @memcpy(issue.data[i][0..data.len], data);
        }
        for (a.missing) |*m| {
            a.dropped += @intFromBool(m.* & bit != 0);
            m.* = if (parts > 0) m.* | bit else m.* & ~bit;
        }
    }
};

/// Notes what the room showed since last time, except for what clients can tell themselves. Beams last, so they are only
/// told of when `steady`.
fn collect(gpa: std.mem.Allocator, room: *sim.Room, steady: bool, events: *std.ArrayList(Swarm.Event)) !usize {
    for (room.fx.slice()) |f| {
        const circle: Swarm.Circle = .{ .at = f.a, .radius = f.b.x };
        const line: Swarm.Line = .{ .from = f.a, .to = f.b };
        try events.append(gpa, switch (f.kind) {
            .explosion => .{ .explosion = circle },
            .fireball => .{ .fireball = circle },
            .pulse => .{ .pulse = circle },
            .tracer => .{ .tracer = line },
            .arc => .{ .arc = line },
            .beam => if (steady) .{ .beam = line } else continue,
            .frost => if (steady) .{ .frost = line } else continue,
            .slash => .{ .slash = .{ .from = f.a, .to = f.a.add(f.b) } },
            .teleport => .{ .teleport = f.a },
            else => continue,
        });
    }
    defer room.fx.len = 0;
    return room.fx.len;
}

fn statusOf(e: *const sim.entity.Ent) Swarm.Status {
    return .{ .burning = e.burn > 0, .wet = e.wet > 0, .stunned = e.stun > 0, .frozen = e.frozen > 0 };
}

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
    out: Stats.Traffic = .{},
    bits: u64 = 0,
    bullet_bits: u64 = 0,
    beat_bits: u64 = 0,
    event_bits: u64 = 0,
    news_bytes: u64 = 0,
    news_dropped: u64 = 0,
    deaths: u64 = 0,
    health_lost: f64 = 0,
    in: Stats.Traffic = .{},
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

/// The network between the room and the players.
const Post = struct {
    udp: *Udp,
    loss: f32,
    prng: std.Random.DefaultPrng = .init(5),

    /// Returns whether it arrives.
    fn send(p: *Post, to: Address, data: []const u8, res: *Result) bool {
        res.out.add(data.len);
        if (p.loss > 0 and p.prng.random().float(f32) < p.loss) return false;
        p.udp.send(to, data);
        return true;
    }
};

/// Bytes on the wire for this much data.
fn wire(payload: usize) u64 {
    return payload + headers * (std.math.divCeil(usize, payload, protocol.max_packet) catch unreachable);
}

/// Above one of the rows of platforms.
fn somewhere(random: std.Random, o: *const Options) Vec2 {
    const row: f32 = @floatFromInt(9 * random.intRangeAtMost(u16, 1, o.h * cell_h / 9 - 1));
    const width: f32 = @floatFromInt(o.w * cell_w * sim.grid.tile);
    return .init(16 + random.float(f32) * (width - 32), (row - 3) * sim.grid.tile);
}

fn play(io: Io, parent: std.mem.Allocator, o: *const Options, weapons: ?[2]WeaponType, rated: []const Rated, count: usize) !Result {
    var arena: std.heap.ArenaAllocator = .init(parent);
    defer arena.deinit();
    const gpa = arena.allocator();
    var prng: std.Random.DefaultPrng = .init(count);
    const random = prng.random();
    var room = try makeRoom(gpa, o.w, o.h, count);
    const bots = try gpa.alloc(Bot, count);
    for (bots, 0..) |*b, i| {
        const e = room.enter(.init(@intCast(i + 1), 1), somewhere(random, o)) orelse return error.RoomFull;
        b.* = .{ .uid = e.uid };
        try arm(&room, e, weapons orelse .{ rated[random.uintLessThan(usize, rated.len)].weapon, rated[random.uintLessThan(usize, rated.len)].weapon }, random);
    }

    const any: Address = .{ .ip4 = .loopback(0) };
    const socket = try any.bind(io, .{ .mode = .dgram, .protocol = .udp });
    defer socket.close(io);
    const udp = try Udp.create(gpa, socket.handle);
    defer udp.destroy();
    const fds = try gpa.alloc(linux.fd_t, count);
    const addresses = try gpa.alloc(Address, count);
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
    const bodies = try gpa.alloc(Swarm.Body, count);
    for (positions) |*p| p.* = .zero;
    const swarm = try gpa.create(Swarm);
    swarm.len = 0;
    const shape: Swarm.Shape = .init(room.width(), room.height(), count, rate / o.interval);
    var shots: std.ArrayList(Swarm.Shot) = .empty;
    var guns: Swarm.Guns = .{};
    var new_guns = false;
    var replay: ?Replay = if (o.replay) try .init(gpa, shape, .init(room.width(), room.height()), count, o.loss) else null;

    const safe = try gpa.alloc(bool, count);
    const health = try gpa.alloc(f32, count);
    @memset(health, full_health);
    const told = try gpa.alloc(Swarm.Status, count);
    @memset(told, .{});
    var events: std.ArrayList(Swarm.Event) = .empty;
    var deaths: std.ArrayList(u16) = .empty;
    const archive = try gpa.create(Archive);
    archive.* = .{ .missing = try gpa.alloc(u16, count) };
    @memset(archive.missing, 0);
    var post: Post = .{ .udp = udp, .loss = o.loss };
    var fx_waiting: usize = 0;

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
            archive.dropped = 0;
            if (replay) |*r| r.off.clearRetainingCapacity();
            for (&stands) |*a| arrived_before += a.packets.load(.monotonic);
            from = Io.Timestamp.now(io, .awake).nanoseconds;
        }
        next = @max(next + tick_ns, Io.Timestamp.now(io, .awake).nanoseconds);
        const cpu0 = threadTime();
        try udp.receiveUntil(next, &inbox);
        const cpu1 = threadTime();
        const group = t % o.interval;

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
            const angle = positions[b.target].sub(e.pos).add(.init(0.1, 0)).angle();
            const had = room.freshEnts().len;
            const dashing = p.move.dash_time > 0;
            const buttons = b.buttons;
            _ = room.stepPlayer(e, .{ .seq = b.seq, .buttons = buttons, .aim = @intFromFloat(@mod(angle / std.math.tau, 1) * 65535) });
            if (!dashing and p.move.dash_time > 0) {
                const way = @round(@mod(p.move.dash_dir.angle() / std.math.tau, 1) * 8);
                try events.append(gpa, .{ .dash = .{ .who = i, .way = @truncate(@as(u32, @intFromFloat(way))) } });
            }
            fx_waiting += try collect(gpa, &room, group == 0, &events);
            const made = room.freshEnts()[had..];
            for (room.fired.slice(), 1..) |f, k| {
                const s: Swarm.Shot = .{ .player = i, .weapon = f.weapon, .angle = f.angle };
                try shots.append(gpa, s);
                if (guns.add(f.weapon)) new_guns = true;
                const end = if (k < room.fired.len) room.fired.slice()[k].uid else room.next_uid;
                for (made) |*m| {
                    if (m.kind != .shot or m.uid < f.uid or m.uid >= end) continue;
                    res.bullets += 1;
                    if (replay) |*r| try r.fire(s, e.pos, m);
                }
            }
            res.shots += room.fired.len;
            room.fired.len = 0;
        }
        // Whatever a player fired has a lower number.
        const first_new = room.next_uid;
        room.tick();
        for (room.ents()) |*e| {
            if (e.kind == .shot and e.uid >= first_new) try events.append(gpa, .{ .shot = .{ .at = e.pos, .kind = e.shotKind().?, .angle = e.vel.angle(), .speed = e.vel.len() } });
        }
        fx_waiting += try collect(gpa, &room, group == 0, &events);
        for (room.ents()) |*e| {
            const p = room.playerOf(e) orelse continue;
            const h = &health[e.data.player];
            const change = e.hp - immortal;
            e.hp = immortal;
            res.health_lost += @max(0, -change);
            h.* = @min(full_health, h.* + change);
            if (h.* > 0) continue;
            h.* = full_health;
            res.deaths += 1;
            try deaths.append(gpa, e.data.player);
            e.pos = somewhere(random, o);
            p.move.pos = e.pos;
            p.move.vel = .zero;
            e.burn = 0;
        }
        res.in_flight += room.ents().len - count;
        const cpu2 = threadTime();

        var news: usize = 0;
        const picture = t / o.interval;
        if (group == 0) {
            std.mem.sort(Swarm.Shot, shots.items, {}, Swarm.Shot.before);
            // Shots over the limit are left out evenly, by counting up to a whole one.
            const due = shots.items.len;
            const most = @min(due, o.max_shots);
            var kept: usize = 0;
            var share: usize = 0;
            for (shots.items) |s| {
                share += most;
                if (share < due) continue;
                share -= due;
                shots.items[kept] = s;
                kept += 1;
            }
            res.shots_due += due;
            res.shots_told += kept;
            for (room.ents()) |*e| {
                const p = room.playerOf(e) orelse continue;
                const i = e.data.player;
                const status = statusOf(e);
                if (status != told[i]) try events.append(gpa, .{ .status = .{ .who = i, .now = status } });
                told[i] = status;
                bodies[i] = .{ .pos = e.pos, .aim = e.angle, .health = health[i] / full_health, .anim = e.look(p).anim, .status = status };
            }
            try swarm.write(shape, @intCast(picture), bodies, shots.items[0..kept], &guns, events.items);
            shots.clearRetainingCapacity();
            events.clearRetainingCapacity();
            const changed = room.field.changed();
            var tiles: [max_tiles]Swarm.Tile = undefined;
            const some = @min(changed.len, max_tiles);
            for (tiles[0..some], changed[0..some]) |*out, at| out.* = .{ .at = at, .cell = protocol.tileBits(room.field.cells[at]) };
            news = try swarm.writeNews(shape, @intCast(picture), if (new_guns) guns.slice() else &.{}, deaths.items, tiles[0..some]);
            room.field.settle(some);
            res.today_bytes += count * some * protocol.tile_size * 2;
            new_guns = false;
            deaths.clearRetainingCapacity();
            archive.add(picture, swarm, news);
            room.volley = @intCast(picture);
        }
        // Each picture goes out over the ticks until the next, to an equal part of the crowd in each.
        var i = group;
        if (swarm.len > 0) while (i < count) : (i += o.interval) {
            swarm.address(bots[i].seq, &room.players[i].move, 100, 100);
            for (0..swarm.len) |k| {
                _ = post.send(addresses[i], swarm.part(k), &res);
            }
            for (&archive.kept, 0..) |*issue, slot| {
                const bit = @as(u16, 1) << @intCast(slot);
                if (archive.missing[i] & bit == 0) continue;
                var whole = true;
                for (issue.data[0..issue.parts], issue.lens[0..issue.parts]) |*data, len| {
                    whole = post.send(addresses[i], data[0..len], &res) and whole;
                    res.news_bytes += len;
                }
                if (whole) archive.missing[i] &= ~bit;
            }
            res.bits += swarm.bits;
            res.bullet_bits += swarm.bullet_bits;
            res.beat_bits += swarm.beat_bits;
            res.event_bits += swarm.event_bits;
        };
        udp.flush();
        const cpu3 = threadTime();
        _ = ticker.fetchAdd(1, .release);

        res.rules_ns += cpu2 - cpu1;
        res.network_ns += cpu1 - cpu0 + cpu3 - cpu2;
        const fx_shown: usize = @min(fx_waiting, sim.Room.max_fx);
        if (t % 5 == 0 or t % 5 == 2) res.today_bytes += count * wire(90 + room.ents().len * protocol.ent_size + fx_shown * protocol.fx_size);
        if (t % 3 == 0) fx_waiting = 0;
        res.ticks += 1;
        if (replay) |*r| {
            for (room.ents()) |*e| if (e.data == .player) {
                positions[e.data.player] = e.pos;
                safe[e.data.player] = room.playerOf(e).?.move.dash_time > 0;
            };
            r.truth.step(positions, safe, r.hits[0].items);
            if (group == 0) try r.show(swarm, news, @intCast(picture), o.interval, &res.replay);
        }
        if (t > warmup_ticks and Io.Timestamp.now(io, .awake).nanoseconds - began > max_wall_ns) break;
    }
    // Lets the last packets arrive.
    try io.sleep(.fromMilliseconds(50), .awake);
    res.wall_ns = Io.Timestamp.now(io, .awake).nanoseconds - from;
    res.in = inbox.traffic;
    res.news_dropped = archive.dropped;
    for (&stands) |*a| {
        res.arrived += a.packets.load(.monotonic);
        if (a.failure) |e| std.log.warn("a player could not send: {t}", .{e});
    }
    res.arrived -= arrived_before;
    if (replay) |*r| r.judge(&res.replay);
    return res;
}

const header =
    \\          each player  bullets                   to each player, KB/s                    server, Mbit/s     today's   of one core
    \\players     shots/s  in flight  positions  bullets  health  events    news  in all        out       in  format, out  rules  network  arrived
    \\
;

fn percent(part: u64, all: u64) f64 {
    return 100 * @as(f64, @floatFromInt(part)) / @as(f64, @floatFromInt(@max(1, all)));
}

fn mbit(bytes: f64) f64 {
    return bytes * 8 / 1e6;
}

fn print(players: usize, r: *const Result) void {
    const each: f64 = @floatFromInt(players);
    const out = r.perSecond(r.out.bytes);
    std.debug.print("{d:>7} {d:>11.1} {d:>10.0} {d:>10.1} {d:>8.1} {d:>7.1} {d:>7.1} {d:>7.1} {d:>7.1} {d:>10.0} {d:>8.1} {d:>12.0} {d:>5.0}% {d:>7.0}% {d:>7.1}%\n", .{
        players,
        r.perSecond(r.bullets) / each,
        r.perSecond(r.in_flight) / rate,
        r.perSecond(r.bits - r.bullet_bits - r.beat_bits - r.event_bits) / each / 8000,
        r.perSecond(r.bullet_bits) / each / 8000,
        r.perSecond(r.beat_bits) / each / 8000,
        r.perSecond(r.event_bits) / each / 8000,
        r.perSecond(r.news_bytes) / each / 1000,
        out / each / 1000,
        mbit(out),
        mbit(r.perSecond(r.in.bytes)),
        mbit(r.perSecond(r.today_bytes)),
        r.core(r.rules_ns),
        r.core(r.network_ns),
        percent(r.arrived, r.out.packets),
    });
    std.debug.print("        each player loses {d:.0} health and dies {d:.2} times a second\n", .{ r.health_lost * rate / @as(f64, @floatFromInt(r.ticks)) / each, r.perSecond(r.deaths) / each });
    const v = &r.replay;
    if (v.bullets > 0) std.debug.print("        client is right about {d:.1}% of bullets, of which {d:.0}% hit someone, and never hears of {d:.1}%. Corrections of health are {d:.1} on average and {d:.0} at worst (1 in 100)\n        client foresees {d:.0}% of {d} deaths, and is mistaken about {d} others\n", .{
        percent(v.right, v.bullets),
        percent(v.hit, v.bullets),
        percent(v.unseen, v.bullets),
        v.mean_off,
        v.worst_off,
        percent(v.expected, v.deaths),
        v.deaths,
        v.mistaken,
    });
    if (r.news_dropped > 0) std.debug.print("        {d} pieces of news never arrived\n", .{r.news_dropped});
    if (r.shots_told < r.shots_due) std.debug.print("        {d:.0}% of shots left out\n", .{percent(r.shots_due - r.shots_told, r.shots_due)});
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
    const weapons: ?[2]WeaponType = if (options.mixed) null else options.weapons orelse .{ rated[0].weapon, rated[1].weapon };
    if (weapons) |w| std.debug.print("everyone fires a {t} and a {t}", .{ w[0], w[1] }) else std.debug.print("everyone fires any two guns", .{});
    std.debug.print(" in a room of {d}x{d} screens, updated {d} times a second\n\n{s}", .{
        options.w, options.h, rate / options.interval, header,
    });
    var most: usize = 0;
    var last: f64 = 0;
    for (options.steps_buf[0..options.steps_len]) |players| {
        const r = try play(init.io, gpa, &options, weapons, rated, players);
        print(players, &r);
        if (players > most) {
            most = players;
            last = r.perSecond(r.out.bytes) * 8;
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
    const o = try Options.parse(&.{ "crowd", "--weapons", "smg,sidearm", "--hz", "30", "--room", "3x1", "--players", "5,9", "--loss", "2" });
    try std.testing.expectEqual(0.02, o.loss);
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

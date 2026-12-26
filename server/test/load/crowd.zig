//! How much traffic one room makes when everyone in it shoots without pause. The room runs the real rules on one thread
//! and sends every player the trial format of Swarm.zig over real sockets. All rates are per second of game time, so
//! they hold even for a crowd too large to simulate as fast as it plays.
const std = @import("std");
const builtin = @import("builtin");
const sim = @import("sim");
const Udp = @import("udp");
const Swarm = @import("Swarm.zig");
const Audience = @import("Audience.zig");
const protocol = Udp.protocol;
const linux = std.os.linux;
const Io = std.Io;
const Address = Io.net.IpAddress;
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
    \\  --max-shots N               most shots in one update. Any more are left out, evenly
    \\  --room 4x2                  size of the room in screens. The largest ordinary one is 2x2 or 3x1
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
    max_shots: usize = std.math.maxInt(usize),
    w: u16 = 4,
    h: u16 = 2,
    seconds: usize = 4,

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
            } else if (std.mem.eql(u8, name, "--max-shots")) {
                o.max_shots = try std.fmt.parseInt(usize, value, 10);
            } else if (std.mem.eql(u8, name, "--room")) {
                const x = std.mem.findScalar(u8, value, 'x') orelse return error.BadArgument;
                o.w = try std.fmt.parseInt(u16, value[0..x], 10);
                o.h = try std.fmt.parseInt(u16, value[x + 1 ..], 10);
                if (o.w == 0 or o.h == 0 or o.w > 16 or o.h > 16) return error.BadRoomSize;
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
    body_bits: u64 = 0,
    shot_bits: u64 = 0,
    in: Inbox = .{},
    arrived: u64 = 0,
    /// What today's format would send: every bullet in every update, 24 times a second.
    today_bytes: u64 = 0,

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
    // One list of shots for each tick an update covers.
    var recent: [rate]std.ArrayList(Swarm.Shot) = @splat(.empty);
    defer for (&recent) |*l| l.deinit(gpa);
    var telling: std.ArrayList(Swarm.Shot) = .empty;
    defer telling.deinit(gpa);
    const swarm = try gpa.create(Swarm);
    defer gpa.destroy(swarm);
    const shape: Swarm.Shape = .init(room.width(), room.height(), count, o.interval);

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
            for (&stands) |*a| arrived_before += a.packets.load(.monotonic);
            from = Io.Timestamp.now(io, .awake).nanoseconds;
        }
        next = @max(next + tick_ns, Io.Timestamp.now(io, .awake).nanoseconds);
        const cpu0 = threadTime();
        try udp.receiveUntil(next, &inbox);
        const cpu1 = threadTime();

        const fired = &recent[t % o.interval];
        fired.clearRetainingCapacity();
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
            const before = mags(p);
            const had = room.freshEnts().len;
            const buttons = b.buttons;
            _ = room.stepPlayer(e, .{ .seq = b.seq, .buttons = buttons, .aim = @intFromFloat(@mod(angle / std.math.tau, 1) * 65535) });
            for (room.freshEnts()[had..]) |*s| res.bullets += @intFromBool(s.kind == .shot);
            for (before, mags(p), 0..) |was, is, hand| {
                if (is < was) try fired.append(gpa, .{ .who = i, .hand = @intCast(hand), .ago = 0, .pos = e.pos, .angle = angle });
            }
        }
        room.tick();
        for (room.ents()) |*e| if (e.data == .player) {
            e.hp = immortal;
        };
        res.shots += fired.items.len;
        res.in_flight += room.ents().len - count;
        const cpu2 = threadTime();

        // Each update goes to one part of the crowd in each tick it covers.
        const group = t % o.interval;
        for (room.ents()) |*e| {
            const p = room.playerOf(e) orelse continue;
            bodies[e.data.player] = .{ .pos = e.pos, .aim = e.angle, .anim = e.look(p).anim, .health = e.hp / e.max_hp };
        }
        telling.clearRetainingCapacity();
        for (0..@min(t, o.interval)) |ago| for (recent[(t - ago) % o.interval].items) |s| {
            var told = s;
            told.ago = @intCast(ago);
            try telling.append(gpa, told);
        };
        const due = telling.items.len;
        if (due > o.max_shots) {
            for (0..o.max_shots) |i| telling.items[i] = telling.items[i * due / o.max_shots];
            telling.shrinkRetainingCapacity(o.max_shots);
        }
        res.shots_due += due;
        res.shots_told += telling.items.len;
        try swarm.write(shape, @intCast(t), bodies, telling.items);
        var i = group;
        while (i < count) : (i += o.interval) {
            swarm.address(bots[i].seq, &room.players[i].move, 100, 100);
            for (0..swarm.len) |k| {
                const data = swarm.part(k);
                udp.send(addresses[i], data);
                res.out_packets += 1;
                res.out_bytes += data.len + headers;
            }
            res.body_bits += count * shape.bodyBits();
            res.shot_bits += telling.items.len * shape.shotBits();
        }
        udp.flush();
        const cpu3 = threadTime();
        _ = ticker.fetchAdd(1, .release);

        res.rules_ns += cpu2 - cpu1;
        res.network_ns += cpu1 - cpu0 + cpu3 - cpu2;
        if (t % 5 == 0 or t % 5 == 2) res.today_bytes += count * wire(90 + room.ents().len * protocol.ent_size + room.fx.len * protocol.fx_size);
        if (t % 3 == 0) room.fx.len = 0;
        res.ticks += 1;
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
    return res;
}

const header =
    \\          each player  bullets       to each player, KB/s     server, Mbit/s     today's   of one core    
    \\players     shots/s  in flight  positions  shots  in all        out       in  format, out  rules  network  arrived
    \\
;

fn mbit(bytes: f64) f64 {
    return bytes * 8 / 1e6;
}

fn print(players: usize, r: *const Result) void {
    const each: f64 = @floatFromInt(players);
    const out = r.perSecond(r.out_bytes);
    std.debug.print("{d:>7} {d:>11.1} {d:>10.0} {d:>10.1} {d:>6.1} {d:>7.1} {d:>10.0} {d:>8.1} {d:>12.0} {d:>5.0}% {d:>7.0}% {d:>7.1}%\n", .{
        players,
        r.perSecond(r.bullets) / each,
        r.perSecond(r.in_flight) / rate,
        r.perSecond(r.body_bits) / each / 8000,
        r.perSecond(r.shot_bits) / each / 8000,
        out / each / 1000,
        mbit(out),
        mbit(r.perSecond(r.in.bytes)),
        mbit(r.perSecond(r.today_bytes)),
        r.core(r.rules_ns),
        r.core(r.network_ns),
        100 * @as(f64, @floatFromInt(r.arrived)) / @as(f64, @floatFromInt(@max(1, r.out_packets))),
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

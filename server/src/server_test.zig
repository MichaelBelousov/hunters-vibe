const std = @import("std");
const sim = @import("sim");
const protocol = @import("protocol.zig");
const Server = @import("Server.zig");
const Match = Server.Match;
const Records = @import("Records.zig");
const World = sim.World;
const Vec2 = sim.Vec2;
const Ent = sim.entity.Ent;
const Address = std.Io.net.IpAddress;
const testing = std.testing;
const gpa = testing.allocator;

const kinds = @typeInfo(protocol.Message).@"enum".field_names.len;
const none: u16 = 0xffff;

/// The far end of the protocol, as far as the tests need it.
const Client = struct {
    server: *Server,
    address: Address,
    nonce: u64,
    cookie: u64 = 0,
    name: []const u8,
    refused: ?u8 = null,
    slot: ?u32 = null,
    key: u64 = 0,
    spray_seed: u32 = 0,
    seq: u32 = 0,
    command_seq: u16 = 0,
    held: sim.Buttons = .{},

    have: u32 = 0,
    buf: std.ArrayList(u8) = .empty,
    counts: [kinds]usize = @splat(0),
    last: [kinds]std.ArrayList(u8) = @splat(.empty),
    texts: std.ArrayList(u8) = .empty,

    serial: u16 = 0,
    land: u16 = 0,
    room: u16 = 0,
    tiles: [sim.RoomBuilder.max_tiles]u16 = undefined,
    tiles_len: usize = 0,
    /// Doors shown on the map for each room known, by world.
    map: std.AutoArrayHashMapUnmanaged([2]u16, u8) = .empty,

    states: usize = 0,
    ack: u32 = 0,
    command_ack: u16 = 0,
    pos: Vec2 = .zero,
    /// Entities of the update being received.
    kinds_seen: [16]usize = @splat(0),
    portal_tally: u8 = 0,
    token: [protocol.token_size]u8 = @splat(0),

    fn deinit(c: *Client) void {
        c.buf.deinit(gpa);
        for (&c.last) |*l| l.deinit(gpa);
        c.texts.deinit(gpa);
        c.map.deinit(gpa);
    }

    fn hello(c: *Client, out: anytype) void {
        var buf: [protocol.hello_size]u8 = @splat(0);
        var w: protocol.Writer = .{ .buf = &buf };
        w.tag(protocol.Ask.hello);
        w.int(u16, protocol.version);
        w.int(u64, c.nonce);
        w.int(u64, c.cookie);
        for (c.token) |b| w.int(u8, b);
        w.text(c.name);
        c.server.receive(c.address, &buf, out);
    }

    fn begin(c: *const Client, buf: []u8, ask: protocol.Ask) protocol.Writer {
        var w: protocol.Writer = .{ .buf = buf };
        w.tag(ask);
        w.int(u32, c.slot.?);
        w.int(u64, c.key);
        return w;
    }

    /// Sends the next `n` inputs in one packet.
    fn press(c: *Client, n: u8, out: anytype) void {
        var buf: [256]u8 = undefined;
        var w = c.begin(&buf, .input);
        w.int(u32, c.have);
        w.int(u8, n);
        for (0..n) |_| {
            c.seq += 1;
            w.int(u32, c.seq);
            w.int(u16, @bitCast(c.held));
            w.int(u16, 0);
        }
        c.server.receive(c.address, w.written(), out);
    }

    fn command(c: *Client, bytes: [sim.Command.size]u8, out: anytype) void {
        c.command_seq +%= 1;
        c.repeat(bytes, out);
    }

    fn repeat(c: *Client, bytes: [sim.Command.size]u8, out: anytype) void {
        var buf: [64]u8 = undefined;
        var w = c.begin(&buf, .command);
        w.int(u16, c.command_seq);
        w.int(u8, 1);
        for (bytes) |b| w.int(u8, b);
        c.server.receive(c.address, w.written(), out);
    }

    fn leave(c: *Client, out: anytype) void {
        var buf: [16]u8 = undefined;
        const w = c.begin(&buf, .leave);
        c.server.receive(c.address, w.written(), out);
        c.slot = null;
    }

    fn receive(c: *Client, data: []const u8) !void {
        try testing.expect(data.len <= protocol.max_packet);
        var r: protocol.Reader = .{ .data = data };
        switch (@as(protocol.Tell, @fromBackingInt(@intCast(try r.int(u8))))) {
            .challenge => {
                try testing.expectEqual(c.nonce, try r.int(u64));
                c.cookie = try r.int(u64);
            },
            .refused => {
                _ = try r.int(u64);
                c.refused = try r.int(u8);
            },
            .welcome => {
                _ = try r.int(u64);
                c.slot = try r.int(u32);
                c.key = try r.int(u64);
                _ = try r.int(u8);
                c.spray_seed = try r.int(u32);
            },
            .state => try c.readState(&r),
            .stream => {
                const at = try r.int(u32);
                const skip = c.have -% at;
                if (skip >= r.data.len) return;
                try c.buf.appendSlice(gpa, r.data[skip..]);
                c.have +%= @intCast(r.data.len - skip);
                for (0..10_000) |_| {
                    if (c.buf.items.len < 2) return;
                    const len = std.mem.readInt(u16, c.buf.items[0..2], .little);
                    if (c.buf.items.len < @as(usize, len) + 2) return;
                    try c.read(c.buf.items[2..][0..len]);
                    c.buf.replaceRangeAssumeCapacity(0, @as(usize, len) + 2, &.{});
                }
            },
        }
    }

    fn read(c: *Client, data: []const u8) !void {
        const kind = data[0];
        c.counts[kind] += 1;
        c.last[kind].clearRetainingCapacity();
        try c.last[kind].appendSlice(gpa, data[1..]);
        var r: protocol.Reader = .{ .data = data[1..] };
        switch (@as(protocol.Message, @fromBackingInt(@intCast(kind)))) {
            .new_run => c.map.clearRetainingCapacity(),
            .text => {
                try c.texts.appendSlice(gpa, try r.text());
                try c.texts.append(gpa, '\n');
            },
            .room => {
                c.serial = try r.int(u16);
                c.land = try r.int(u16);
                c.room = try r.int(u16);
                _ = try r.bytes(5);
                c.tiles_len = @as(usize, try r.int(u16)) * try r.int(u16);
                _ = try r.bytes(@as(usize, try r.int(u8)) * 17);
                var i: usize = 0;
                while (i < c.tiles_len) {
                    const n = try r.int(u8);
                    @memset(c.tiles[i..][0..n], try r.int(u16));
                    i += n;
                }
                try testing.expectEqual(0, r.data.len);
            },
            .tiles => {
                if (try r.int(u16) != c.serial) return error.WrongRoom;
                for (0..try r.int(u16)) |_| c.tiles[try r.int(u16)] = try r.int(u16);
            },
            .map => {
                const land = try r.int(u16);
                for (0..try r.int(u8)) |_| {
                    const id = try r.int(u16);
                    _ = try r.bytes(7);
                    const doors = try r.int(u8);
                    _ = try r.bytes(@as(usize, doors) * 5);
                    try c.map.put(gpa, .{ land, id }, doors);
                }
                try testing.expectEqual(0, r.data.len);
            },
            else => {},
        }
    }

    fn readState(c: *Client, r: *protocol.Reader) !void {
        const serial = try r.int(u16);
        _ = try r.int(u32);
        const part = try r.int(u8);
        try testing.expect(part < try r.int(u8));
        if (serial != c.serial) return;
        if (part == 0) {
            c.states += 1;
            c.kinds_seen = @splat(0);
            c.ack = try r.int(u32);
            c.command_ack = try r.int(u16);
            c.pos = .init(@bitCast(try r.int(u32)), @bitCast(try r.int(u32)));
            _ = try r.bytes(10 * 4 + 3 + 1 + 1 + 1 + 1 + 1 + 2 + 4 + 4 + 3 + 8);
        }
        for (0..try r.int(u8)) |_| {
            const e = try r.bytes(protocol.ent_size);
            c.kinds_seen[e[2]] += 1;
            if (e[2] == @backingInt(sim.entity.Kind.portal)) c.portal_tally = e[13];
        }
        _ = try r.bytes(@as(usize, try r.int(u8)) * protocol.fx_size);
        try testing.expectEqual(0, r.data.len);
    }

    fn said(c: *const Client, part: []const u8) bool {
        return std.mem.find(u8, c.texts.items, part) != null;
    }

    fn count(c: *const Client, kind: protocol.Message) usize {
        return c.counts[@backingInt(kind)];
    }
};

/// A server and the clients that talk to it. Client `i` has port `i + 1`.
const Rig = struct {
    prng: std.Random.DefaultPrng,
    server: Server,
    clients: []Client,
    loss: f32 = 0,
    /// Bytes sent to addresses that no client has.
    stray: usize = 0,
    failure: ?anyerror = null,

    const Options = struct { capacity: u32 = 16, match: Match.Config = .{ .seed = 9, .respawn_ticks = 30, .grace_ticks = 0 }, loss: f32 = 0, keys: u64 = 7 };

    fn create(clients: usize, o: Options) !*Rig {
        const g = try gpa.create(Rig);
        errdefer gpa.destroy(g);
        g.* = .{ .prng = .init(o.keys), .server = undefined, .clients = undefined, .loss = o.loss };
        g.server = try .init(gpa, .{ .capacity = o.capacity, .match = o.match }, g.prng.random());
        errdefer g.server.deinit();
        g.clients = try gpa.alloc(Client, clients);
        for (g.clients, 0..) |*c, i| c.* = .{ .server = &g.server, .address = addressOf(i), .nonce = i + 100, .name = names[i % names.len] };
        errdefer g.destroyClients();
        // One at a time, so that slots are handed out in order.
        for (g.clients) |*c| for (0..100) |_| {
            if (c.slot != null or c.refused != null) break;
            c.hello(g);
            g.server.tick(g);
        };
        try g.run(if (o.loss > 0) 200 else 20);
        return g;
    }

    const names = [_][]const u8{ "p0", "p1", "p2", "p3" };

    fn addressOf(i: usize) Address {
        return .{ .ip4 = .loopback(@intCast(i + 1)) };
    }

    fn destroyClients(g: *Rig) void {
        for (g.clients) |*c| c.deinit();
        gpa.free(g.clients);
    }

    fn destroy(g: *Rig) void {
        g.destroyClients();
        g.server.deinit();
        gpa.destroy(g);
    }

    pub fn send(g: *Rig, to: Address, data: []const u8) void {
        if (g.loss > 0 and g.prng.random().float(f32) < g.loss) return;
        const i = to.ip4.port - 1;
        if (i >= g.clients.len) {
            g.stray += data.len;
            return;
        }
        g.clients[i].receive(data) catch |err| {
            g.failure = g.failure orelse err;
        };
    }

    fn run(g: *Rig, ticks: usize) !void {
        for (0..ticks) |_| {
            for (g.clients) |*c| if (c.slot != null) c.press(1, g);
            g.server.tick(g);
            if (g.failure) |f| return f;
        }
    }

    fn match(g: *Rig) *Match {
        return g.server.matches[0].?;
    }

    fn seat(g: *Rig, i: usize) *Match.Seat {
        return g.server.seatOf(g.clients[i].slot.?);
    }

    fn room(g: *Rig, i: usize) *sim.Room {
        return g.match().roomOf(g.seat(i)).?;
    }

    fn ent(g: *Rig, i: usize) *Ent {
        return g.match().entOf(g.seat(i)).?;
    }

    fn body(g: *Rig, i: usize) *sim.entity.Player {
        return g.room(i).playerOf(g.ent(i)).?;
    }

    fn node(g: *Rig, i: usize) *const World.Node {
        const s = g.seat(i);
        return &s.land.world.rooms[s.room.?];
    }

    fn give(g: *Rig, i: usize, kind: sim.Bag.PickupKind, sub: u8) void {
        _ = sim.Room.give(g.ent(i), g.body(i), kind, sub, .{});
        g.body(i).bag_changed = true;
    }

    fn warp(g: *Rig, i: usize, at: Vec2) void {
        g.ent(i).pos = at;
        g.body(i).move.pos = at;
        g.body(i).move.vel = .zero;
    }

    fn fixture(g: *Rig, i: usize, kind: sim.entity.Kind) *Ent {
        for (g.room(i).ents()) |*e| {
            if (e.kind == kind) return e;
        }
        unreachable;
    }

    const Look = enum(u8) { off, searching, open, used, spent };

    fn portal(g: *Rig, i: usize) Look {
        return @fromBackingInt(@intCast(g.fixture(i, .portal).sub));
    }

    /// Takes a player to a portal of the world they are in, counting from 0.
    fn toPortal(g: *Rig, i: usize, n: usize) !void {
        const l = g.seat(i).land;
        try g.place(i, l, l.portals()[n].room, null);
        try g.run(5);
    }

    /// Opens a portal for a player and takes them through.
    fn invade(g: *Rig, i: usize) !void {
        try g.toPortal(i, 0);
        try testing.expect(try g.match().forcePortal(g.seat(i)));
        try g.through(i);
        g.ent(i).invuln = 0;
    }

    /// Has the first player invade the second, who waits at the portal.
    fn meet(g: *Rig) !void {
        try g.invade(0);
        try testing.expectEqual(g.seat(1).home, g.seat(0).land.id);
        try g.place(1, g.seat(0).land, g.seat(0).room.?, null);
        g.ent(1).invuln = 0;
        try g.run(5);
    }

    fn use(g: *Rig, i: usize) !void {
        g.clients[i].held = .{ .interact = true };
        try g.run(10);
        g.clients[i].held = .{};
        try g.run(20);
    }

    fn through(g: *Rig, i: usize) !void {
        g.warp(i, g.fixture(i, .portal).pos);
        try g.use(i);
    }

    fn powerAll(g: *Rig) void {
        for (0..g.clients.len) |i| g.match().powerOn(g.seat(i).land);
    }

    fn place(g: *Rig, i: usize, land: *Match.Land, id: u16, at: ?Vec2) !void {
        try testing.expect(g.match().place(g.seat(i), land, id, at));
    }

    /// Leaves nothing alive in the room but players.
    fn clear(g: *Rig, i: usize) void {
        const r = g.room(i);
        for (r.ents()) |*e| {
            if (e.kind == .creature or e.kind == .shot) e.dead = true;
        }
        r.flush();
    }

    fn kill(g: *Rig, i: usize) !void {
        g.ent(i).invuln = 0;
        _ = g.room(i).hurt(g.ent(i), 9999, .blast, .none, .zero);
        try g.run(60);
    }
};

fn roomOfKind(w: *const World, kind: World.Kind, ring: ?u8) u16 {
    for (w.rooms) |*n| {
        if (n.kind == kind and (ring == null or n.ring == ring.?)) return n.id;
    }
    unreachable;
}

fn press(side: World.Side) sim.Buttons {
    return switch (side) {
        .left => .{ .left = true },
        .right => .{ .right = true },
        .up => .{ .up = true },
        .down => .{ .down = true },
    };
}

/// Pixels, from a tile and an offset within the room.
fn px(x: i32, dx: f32) f32 {
    return sim.math.float(x) * sim.grid.tile + dx;
}

test "each player starts in their own world" {
    const g = try Rig.create(3, .{});
    defer g.destroy();
    for (0..3) |i| {
        try testing.expectEqual(.gate, g.node(i).kind);
        try testing.expectEqual(g.seat(i).home, g.clients[i].land);
        for (0..i) |k| try testing.expect(g.clients[i].land != g.clients[k].land);
        try testing.expectEqual(3, g.clients[i].last[@backingInt(protocol.Message.roster)].items[0]);
        try testing.expect(g.clients[i].states > 0);
    }
    try testing.expectEqualStrings("P1", g.seat(1).name());
}

test "nothing is kept or spent on an address that has not answered the challenge" {
    const g = try Rig.create(1, .{});
    defer g.destroy();
    var liar: Client = .{ .server = &g.server, .address = Rig.addressOf(50), .nonce = 5, .name = "x", .cookie = 1234 };
    defer liar.deinit();
    for (0..100) |_| liar.hello(g);
    try testing.expectEqual(1, g.server.online());
    try testing.expect(g.stray <= 100 * protocol.hello_size);
    // Another client's cookie does not work either.
    liar.cookie = g.clients[0].cookie;
    liar.nonce = g.clients[0].nonce;
    liar.hello(g);
    try testing.expectEqual(1, g.server.online());
    // Too short to be worth an answer.
    const before = g.stray;
    g.server.receive(liar.address, &.{ 0, protocol.version, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, g);
    try testing.expectEqual(before, g.stray);
}

test "a repeated hello gets the same seat, a wrong version and a full server get an answer" {
    const g = try Rig.create(2, .{ .capacity = 1 });
    defer g.destroy();
    const c = &g.clients[0];
    const slot = c.slot.?;
    const key = c.key;
    c.hello(g);
    try testing.expectEqual(slot, c.slot.?);
    try testing.expectEqual(key, c.key);
    try testing.expectEqual(1, g.server.online());
    try testing.expectEqual(@backingInt(protocol.Refusal.full), g.clients[1].refused.?);
    var old: [protocol.hello_size]u8 = @splat(0);
    old[1] = protocol.version + 1;
    g.server.receive(g.clients[1].address, &old, g);
    try testing.expectEqual(@backingInt(protocol.Refusal.version), g.clients[1].refused.?);
}

test "everything needed arrives over a bad connection" {
    const g = try Rig.create(3, .{ .loss = 0.3 });
    defer g.destroy();
    try g.meet();
    g.room(0).field.setMat(30, 15, .ice);
    try g.run(400);
    for (g.clients, 0..) |*c, i| {
        try testing.expectEqual(g.seat(i).land.id, c.land);
        try testing.expectEqual(g.seat(i).room.?, c.room);
        try testing.expectEqual(1, c.count(.new_run));
    }
}

test "terrain changes reach everyone in the room" {
    const g = try Rig.create(2, .{});
    defer g.destroy();
    try g.meet();
    const field = &g.room(1).field;
    field.setMat(30, 15, .ice);
    field.setFluid(33, 26, .water, 8);
    try g.run(200);
    for (g.clients) |*c| {
        try testing.expectEqual(field.cells.len, c.tiles_len);
        for (field.cells, c.tiles[0..c.tiles_len]) |cell, t| {
            var buf: [2]u8 = undefined;
            var w: protocol.Writer = .{ .buf = &buf };
            w.tile(cell);
            try testing.expectEqual(std.mem.readInt(u16, &buf, .little), t);
        }
    }
}

test "someone alone with nothing moving hears less often" {
    const g = try Rig.create(1, .{});
    defer g.destroy();
    g.clear(0);
    try g.run(180);
    const before = g.clients[0].states;
    try g.run(120);
    const quiet = g.clients[0].states - before;
    try testing.expect(quiet >= 3 and quiet <= 5);
    g.clients[0].held = .{ .right = true };
    try g.run(60);
    try testing.expectApproxEqAbs(24, @as(f32, @floatFromInt(g.clients[0].states - before - quiet)), 1);
}

test "sending input faster does not move a player faster" {
    const g = try Rig.create(2, .{});
    defer g.destroy();
    try g.place(1, g.seat(0).land, 0, null);
    try g.place(0, g.seat(0).land, 0, null);
    g.clear(0);
    try g.run(30);
    const starts = [2]f32{ g.ent(0).pos.x, g.ent(1).pos.x };
    for (g.clients) |*c| c.held = .{ .right = true };
    for (0..30) |_| {
        g.clients[0].press(1, g);
        g.clients[1].press(3, g);
        g.server.tick(g);
    }
    const honest = g.ent(0).pos.x - starts[0];
    try testing.expect(honest > 10);
    // Whoever was behind may catch up a little, but not run away.
    try testing.expect(g.ent(1).pos.x - starts[1] < honest * 1.5);
}

test "portals join two worlds, keep a tally and look used for a while" {
    const g = try Rig.create(2, .{});
    defer g.destroy();
    try g.meet();
    try testing.expectEqual(g.seat(1).home, g.clients[0].land);
    try testing.expectEqual(g.room(0), g.room(1));
    try testing.expectEqual(.used, g.portal(0));
    try g.run(10);
    for (g.clients) |*c| {
        try testing.expectEqual(1, c.portal_tally);
        try testing.expectEqual(2, c.kinds_seen[@backingInt(sim.entity.Kind.player)]);
        // Nobody is told who came or where.
        try testing.expect(!c.said("P0'S") and !c.said("PORTAL"));
    }
    try g.through(0);
    try testing.expectEqual(g.seat(0).home, g.clients[0].land);
    try testing.expectEqual(.used, g.portal(0));
    try testing.expectEqual(.used, g.portal(1));
    try testing.expectEqual(2, g.seat(1).land.portalIn(g.seat(1).room.?).?.tally);
    for (0..2) |i| g.ent(i).invuln = 1e6;
    try g.run(151 * 60);
    try testing.expectEqual(.open, g.portal(0));
    try testing.expectEqual(.open, g.portal(1));
}

test "a portal that is switched on searches for a while and opens a few rooms from someone" {
    for (1..7) |seed| {
        const g = try Rig.create(2, .{ .match = .{ .seed = seed, .respawn_ticks = 30, .grace_ticks = 0 } });
        defer g.destroy();
        for (0..2) |i| g.ent(i).invuln = 1e6;
        try g.toPortal(0, 0);
        g.ent(0).invuln = 1e6;
        try testing.expectEqual(.off, g.portal(0));
        try g.through(0);
        try testing.expectEqual(.searching, g.portal(0));
        try g.run(200);
        try testing.expectEqual(.searching, g.portal(0));
        try testing.expect(!g.seat(0).tracker);
        try g.run(200);
        try testing.expectEqual(.open, g.portal(0));
        try testing.expect(g.seat(0).tracker and !g.seat(1).tracker);
        try testing.expectEqual(g.seat(0).home, g.seat(0).land.id);
        try g.through(0);
        try testing.expectEqual(g.seat(1).home, g.seat(0).land.id);
        var walk: World.Walk = undefined;
        World.route(g.seat(1).land.world.rooms, g.seat(1).room.?, g.seat(0).room.?, &walk);
        try testing.expect(walk.hops() >= 2 and walk.hops() <= 7);
    }
}

test "someone who just started is left alone at first" {
    const g = try Rig.create(2, .{ .match = .{ .seed = 9, .respawn_ticks = 30, .grace_ticks = 1000 } });
    defer g.destroy();
    try g.toPortal(0, 0);
    g.ent(0).invuln = 1e6;
    try g.through(0);
    try g.run(700);
    try testing.expectEqual(.searching, g.portal(0));
    try g.run(300);
    try testing.expectEqual(.open, g.portal(0));
}

test "hunters see where the owner of a world is, and by which portal they left" {
    const g = try Rig.create(2, .{});
    defer g.destroy();
    const blips = &g.clients[0].last[@backingInt(protocol.Message.radar)];
    try g.invade(0);
    for (0..2) |i| g.ent(i).invuln = 1e6;
    const land = g.seat(0).land;
    for ([_]World.Kind{ .vault, .generator }) |kind| {
        const room = roomOfKind(&land.world, kind, null);
        try g.place(1, land, room, null);
        try g.run(30);
        try testing.expectEqualSlices(u8, &.{ 1, 2 }, blips.items[0..2]);
        const n = &land.world.rooms[room];
        try testing.expectEqual(n.x, @divFloor(std.mem.readInt(i16, blips.items[2..4], .little), 32));
        try testing.expectEqual(n.y, @divFloor(std.mem.readInt(i16, blips.items[4..6], .little), 32));
    }
    try testing.expectEqual(0, g.clients[1].count(.radar));

    const door = land.world.rooms[g.seat(0).room.?];
    try g.place(1, land, door.id, null);
    try g.run(5);
    try g.through(1);
    try testing.expectEqual(g.seat(0).home, g.seat(1).land.id);
    try g.run(30);
    try testing.expectEqual(door.x, @divFloor(std.mem.readInt(i16, blips.items[2..4], .little), 32));
    // Following them did not take a portal of their own, so they see nobody.
    try testing.expectEqual(0, g.clients[1].count(.radar));
    try g.through(0);
    try g.run(30);
    try testing.expectEqual(0, blips.items[0]);
}

test "hunters spread over the worlds of others" {
    const g = try Rig.create(4, .{});
    defer g.destroy();
    var seen: std.StaticBitSet(4) = .empty;
    for (0..3) |i| {
        try g.toPortal(i, 0);
        _ = try g.match().forcePortal(g.seat(i));
        try g.through(i);
        const owner = g.match().ownerOf(g.seat(i).land).?;
        try testing.expect(owner != g.seat(i));
        seen.set(owner - &g.match().seat[0]);
    }
    try testing.expectEqual(3, seen.count());
}

test "lifetime kills and deaths are kept for whoever has the same secret" {
    const g = try Rig.create(0, .{});
    defer g.destroy();
    var why: [256]u8 = undefined;
    g.server.tools.records = try .open(":memory:", g.prng.random(), &why);
    const records = &g.server.tools.records.?;
    gpa.free(g.clients);
    g.clients = try gpa.alloc(Client, 3);
    for (g.clients, 0..) |*c, i| c.* = .{ .server = &g.server, .address = Rig.addressOf(i), .nonce = i + 100, .name = "SAME", .token = @splat(@intCast(i)) };
    for (g.clients) |*c| for (0..3) |_| {
        c.hello(g);
        g.server.tick(g);
    };
    try g.run(20);
    try testing.expectEqual(null, g.seat(0).record);
    const ids = [2]Records.Id{ g.seat(1).record.?, g.seat(2).record.? };
    try testing.expect(!std.mem.eql(u8, &ids[0], &g.clients[1].token));
    try testing.expectEqual(Records.Score{}, records.find(&ids[0]));
    for (0..2) |_| {
        try g.place(2, g.seat(1).land, g.seat(1).room.?, null);
        g.ent(2).invuln = 0;
        _ = g.room(2).hurt(g.ent(2), 999, .kinetic, g.ent(1).ref(), .zero);
        try g.run(60);
    }
    try g.kill(1);
    try g.kill(0);
    try testing.expectEqual(Records.Score{ .kills = 2, .deaths = 1 }, records.find(&ids[0]));
    try testing.expectEqual(Records.Score{ .deaths = 2 }, records.find(&ids[1]));
    const c = &g.clients[2];
    c.leave(g);
    c.nonce = 7;
    for (0..3) |_| {
        c.hello(g);
        g.server.tick(g);
    }
    try testing.expectEqual(ids[1], g.seat(2).record.?);
    try testing.expectEqual(Records.Score{ .deaths = 2 }, g.seat(2).score);
    try testing.expectEqual(Records.Score{ .deaths = 1 }, g.seat(0).score);
}

test "the generator powers the world" {
    const g = try Rig.create(1, .{});
    defer g.destroy();
    const l = g.seat(0).land;
    try g.place(0, l, roomOfKind(&l.world, .generator, null), null);
    g.clear(0);
    g.warp(0, g.fixture(0, .generator).pos);
    try g.use(0);
    try testing.expect(l.powered);
}

test "the survey terminal marks the vault" {
    const g = try Rig.create(1, .{});
    defer g.destroy();
    g.warp(0, g.fixture(0, .terminal).pos);
    try g.use(0);
    try testing.expect(g.clients[0].said("SURVEY"));
    try testing.expect(g.clients[0].count(.marker) >= 1);
}

test "the core door needs the generator and the last keycard" {
    for (1..5) |seed| {
        const g = try Rig.create(1, .{ .match = .{ .seed = seed, .respawn_ticks = 30 } });
        defer g.destroy();
        const w = &g.seat(0).land.world;
        const core = roomOfKind(w, .core, null);
        const hall = &w.rooms[w.rooms[core].exits()[0].neighbor];
        const card = @backingInt(sim.Ability.white_key);
        if (seed % 2 == 0) g.powerAll() else g.give(0, .ability, card);
        for ([_]u16{ hall.id, core }) |expected| {
            const door = for (hall.exits()) |e| {
                if (e.neighbor == core) break e;
            } else unreachable;
            const tile = sim.RoomBuilder.doorTile(hall, door);
            const x = tile.x;
            const y = tile.y;
            try g.place(0, g.seat(0).land, hall.id, .init(px(x, if (door.side == .left) 56 else -56), px(y + 1, -10)));
            g.clear(0);
            g.clients[0].held = press(door.side);
            try g.run(60);
            g.clients[0].held = .{};
            try g.run(5);
            try testing.expectEqual(expected, g.seat(0).room.?);
            try testing.expectEqual(expected, g.clients[0].room);
            g.powerAll();
            g.give(0, .ability, card);
        }
        try g.kill(0);
        try testing.expect(!g.body(0).core_power);
    }
}

test "a long way home stays open" {
    // Player 0 goes through two worlds whose owners then die: both must survive until they are home again.
    const g = try Rig.create(3, .{});
    defer g.destroy();
    const m = g.match();
    try g.invade(0);
    var lost: [2]u16 = undefined;
    var doors: [2]u16 = undefined;
    lost[0] = g.seat(0).land.id;
    doors[0] = g.seat(0).room.?;
    // Another portal than the one they came by.
    const n: usize = @intFromBool(g.seat(0).land.portals()[0].to != null);
    try g.toPortal(0, n);
    try testing.expect(try m.forcePortal(g.seat(0)));
    doors[1] = g.seat(0).room.?;
    try g.through(0);
    lost[1] = g.seat(0).land.id;
    try testing.expect(lost[1] != lost[0] and lost[1] != g.seat(0).home);
    g.ent(0).invuln = 1e6;
    try g.kill(1);
    try g.kill(2);
    try testing.expectEqual(5, m.lands.items.len);
    try g.through(0);
    try testing.expectEqual(lost[0], g.seat(0).land.id);
    try g.place(0, g.seat(0).land, doors[0], null);
    try g.run(5);
    try g.through(0);
    try testing.expectEqual(g.seat(0).home, g.seat(0).land.id);
    try testing.expectEqual(3, m.lands.items.len);
    for (lost) |id| try testing.expectEqual(null, m.landById(id));
}

test "a visitor keeps an abandoned world alive and can go home, where the portal is spent" {
    const g = try Rig.create(2, .{});
    defer g.destroy();
    const lost = g.seat(1).home;
    try g.meet();
    try g.kill(1);
    try testing.expectEqual(lost, g.seat(0).land.id);
    try testing.expect(g.seat(1).home != lost);
    try testing.expectEqual(null, g.match().ownerOf(g.seat(0).land));
    try g.through(0);
    try testing.expectEqual(g.seat(0).home, g.seat(0).land.id);
    try testing.expectEqual(null, g.match().landById(lost));
    try testing.expectEqual(.spent, g.portal(0));
    try g.through(0);
    try testing.expectEqual(.searching, g.portal(0));
}

test "death starts over in a new world, and the killer gets the credit" {
    const g = try Rig.create(2, .{});
    defer g.destroy();
    try g.meet();
    g.give(0, .ability, @backingInt(sim.Ability.phase_dash));
    g.give(0, .weapon, @backingInt(sim.defs.WeaponType.saber));
    const lost = g.seat(0).home;
    const life = g.seat(0).life;
    g.ent(0).invuln = 0;
    _ = g.room(0).hurt(g.ent(0), 999, .kinetic, g.ent(1).ref(), .zero);
    try g.run(5);
    try testing.expectEqual(null, g.seat(0).room);
    var r: protocol.Reader = .{ .data = g.clients[0].last[@backingInt(protocol.Message.died)].items };
    try testing.expectEqual(1, try r.int(u8));
    try testing.expectEqualStrings("P0", try r.text());
    _ = try r.bytes(3);
    try testing.expectEqualStrings("P1", try r.text());
    try testing.expectEqual(0, g.clients[1].count(.died));
    try testing.expectEqual(1, g.clients[1].count(.claimed));
    try testing.expectEqual(1, g.body(1).kills);
    try g.run(60);
    try testing.expect(g.seat(0).home != lost and g.seat(0).life != life);
    try testing.expectEqual(null, g.match().landById(lost));
    try testing.expectEqual(g.seat(0).home, g.clients[0].land);
    try testing.expectEqual(1 << @backingInt(sim.Ability.clearance), g.body(0).abilities);
    try testing.expectEqual(1, g.body(0).bag.len);
    try testing.expectEqual(1, g.clients[0].map.count());
}

test "killing the core wins and starts a new round" {
    const g = try Rig.create(2, .{ .match = .{ .seed = 4, .reset_ticks = 60 } });
    defer g.destroy();
    const world = g.seat(0).home;
    g.match().bossDied(g.seat(0).land);
    try g.run(5);
    for (g.clients) |*c| try testing.expectEqualStrings("P0", c.last[@backingInt(protocol.Message.victory)].items[2..]);
    try g.run(90);
    try testing.expect(g.seat(0).home != world);
    try testing.expectEqual(2, g.match().lands.items.len);
    for (g.clients, 0..) |*c, i| {
        try testing.expectEqual(2, c.count(.new_run));
        try testing.expectEqual(g.seat(i).home, c.land);
    }
}

test "every item can be conjured but only with cheats on" {
    for ([_]bool{ false, true }) |cheats| {
        const g = try Rig.create(1, .{ .match = .{ .seed = 9, .cheats = cheats } });
        defer g.destroy();
        const c = &g.clients[0];
        const bag = &g.body(0).bag;
        bag.len = 0;
        for (0..256) |kind| for (0..64) |sub| {
            c.command(.{ 6, @intCast(kind), @intCast(sub), 0, 0, 0 }, g);
            const real = sim.command.isItem(@intCast(kind), @intCast(sub));
            try testing.expectEqual(cheats and real, bag.len > 0);
            bag.len = 0;
            if (!cheats) break;
        };
        try g.run(5);
        try testing.expectEqual(!cheats, c.said("CHEATS ARE OFF"));
        try testing.expectEqual(c.command_seq, c.command_ack);
    }
}

test "every creature can be brought in but only with cheats on" {
    for ([_]bool{ false, true }) |cheats| {
        const g = try Rig.create(1, .{ .match = .{ .seed = 9, .cheats = cheats } });
        defer g.destroy();
        const c = &g.clients[0];
        for (0..256) |i| {
            g.clear(0);
            c.command(.{ 7, @intCast(i), 0, 0, 0, 0 }, g);
            const found = for (g.room(0).ents()) |*e| {
                if (e.kind == .creature and e.sub == i) break true;
            } else false;
            try testing.expectEqual(cheats and i < sim.defs.count(sim.defs.Species), found);
            if (!cheats) break;
        }
        try g.run(5);
        try testing.expectEqual(!cheats, c.said("CHEATS ARE OFF"));
    }
}

test "commands are carried out once, however often they arrive" {
    const g = try Rig.create(1, .{});
    defer g.destroy();
    const c = &g.clients[0];
    const bag = &g.body(0).bag;
    const id = bag.items()[0].id;
    // Putting the sidearm away. Again would take it back out.
    c.command(.{ 1, id, 0, 0, 0, 0 }, g);
    for (0..3) |_| c.repeat(.{ 1, id, 0, 0, 0, 0 }, g);
    try testing.expectEqual(null, bag.hand(0));
    c.command(.{ 1, id, 0, 0, 0, 0 }, g);
    try testing.expect(bag.hand(0) != null);
}

test "walking through a door builds the next room and updates the map" {
    const g = try Rig.create(1, .{});
    defer g.destroy();
    const n = g.node(0);
    const e = for (n.exits()) |e| {
        if (e.gate == .none and !e.secret) break e;
    } else unreachable;
    const tile = sim.RoomBuilder.doorTile(n, e);
    const x = tile.x;
    const y = tile.y;
    try testing.expectEqual(1, g.clients[0].map.count());
    g.warp(0, .init(px(x, 8), px(y, -4)));
    g.clients[0].held = press(e.side);
    try g.run(40);
    try testing.expectEqual(e.neighbor, g.seat(0).room.?);
    try testing.expectEqual(e.neighbor, g.clients[0].room);
    try testing.expectEqual(2, g.clients[0].map.count());
    var built: usize = 0;
    for (g.seat(0).land.rooms) |r| built += @intFromBool(r != null);
    try testing.expectEqual(2, built);
}

test "hunters close behind come through the door, and others stay" {
    for ([_]sim.defs.Species{ .sentry, .skitter }) |species| {
        const g = try Rig.create(1, .{});
        defer g.destroy();
        const n = g.node(0);
        const e = for (n.exits()) |e| {
            if (e.gate == .none and !e.secret and (e.side == .left or e.side == .right)) break e;
        } else return error.SkipZigTest;
        const tile = sim.RoomBuilder.doorTile(n, e);
        g.clear(0);
        g.warp(0, .init(px(tile.x, 8), px(tile.y, -4)));
        const old = g.room(0);
        const beast = old.spawnCreature(species, g.ent(0).pos, false);
        beast.data.creature.target = g.ent(0).ref();
        beast.data.creature.provoked = 100;
        const uid = beast.uid;
        old.flush();
        g.clients[0].held = press(e.side);
        for (0..60) |_| {
            try g.run(1);
            if (g.seat(0).room.? == e.neighbor) break;
        } else return error.NeverCrossed;
        g.clients[0].held = .{};
        const follows = species == .sentry;
        try testing.expectEqual(follows, old.resolve(.{ .uid = uid }) == null);
        try testing.expectEqual(@intFromBool(follows), g.match().follower_len);
        const before = count(g.room(0), species);
        g.ent(0).invuln = 1000;
        for (0..200) |_| {
            if (g.match().follower_len == 0) break;
            try g.run(1);
        }
        try testing.expectEqual(before + @intFromBool(follows), count(g.room(0), species));
        try testing.expectEqual(0, g.match().follower_len);
    }
}

test "a sentry whose prey turns back or goes on is found where it belongs" {
    for ([_]enum { back_at_once, back_late, on }{ .back_at_once, .back_late, .on }) |way| {
        errdefer std.debug.print("{t}\n", .{way});
        const g = try Rig.create(1, .{});
        defer g.destroy();
        const land = g.seat(0).land;
        const e = for (g.node(0).exits()) |e| {
            if (e.gate == .none and !e.secret and (e.side == .left or e.side == .right)) break e;
        } else return error.SkipZigTest;
        const tile = sim.RoomBuilder.doorTile(g.node(0), e);
        g.clear(0);
        g.warp(0, .init(px(tile.x, 8), px(tile.y, -4)));
        const old = g.room(0);
        g.ent(0).invuln = 1000;
        const home = g.ent(0).pos.add(.init(if (e.side == .left) 60 else -60, -20));
        const beast = old.spawnCreature(.sentry, home, false);
        beast.data.creature.home = home;
        beast.data.creature.target = g.ent(0).ref();
        beast.data.creature.provoked = 100;
        old.flush();
        g.clients[0].held = press(e.side);
        for (0..60) |_| {
            try g.run(1);
            if (g.seat(0).room.? == e.neighbor) break;
        } else return error.NeverCrossed;
        g.clients[0].held = .{};
        try testing.expectEqual(1, g.match().follower_len);
        const there = count(g.room(0), .sentry);
        if (way != .back_at_once) {
            try g.run(240);
            try testing.expectEqual(there + 1, count(g.room(0), .sentry));
        }
        const away: u16 = if (way == .on) for (land.world.rooms) |*n| {
            if (n.id != 0 and n.id != e.neighbor and n.kind == .vault) break n.id;
        } else unreachable else 0;
        try g.place(0, land, away, null);
        try g.run(400);
        try g.place(0, land, 0, null);
        try testing.expectEqual(0, g.match().follower_len);
        try testing.expectEqual(1, count(g.room(0), .sentry));
        try testing.expectEqual(there, count(land.rooms[e.neighbor].?, .sentry));
        const found = for (g.room(0).ents()) |*o| {
            if (o.is(.sentry)) break o;
        } else unreachable;
        try testing.expectEqual(null, found.data.creature.origin);
        try testing.expect(way != .on or found.pos.dist(home) < 30);
    }
}

test "nothing that lives here ends up pressed into a doorway" {
    const g = try Rig.create(1, .{});
    defer g.destroy();
    const land = g.seat(0).land;
    var checked: usize = 0;
    for (land.world.rooms) |*n| {
        if (n.kind != .normal or n.exits()[0].side.isWall() == false or checked == 12) continue;
        checked += 1;
        try g.place(0, land, n.id, null);
        g.clear(0);
        g.ent(0).invuln = 1000;
        const r = g.room(0);
        const door = sim.RoomBuilder.doorTile(n, n.exits()[0]);
        const uid = r.spawnCreature(.mosshorn, .init(px(door.x, 4), px(door.y + 1, 0)), false).uid;
        r.flush();
        r.resolve(.{ .uid = uid }).?.left = n.exits()[0].side == .left;
        var pressed: usize = 0;
        for (0..1200) |_| {
            r.tick();
            const b = r.resolve(.{ .uid = uid }) orelse break;
            const near = if (n.exits()[0].side == .left) b.pos.x < 9 + b.half.x else b.pos.x > r.width() - 9 - b.half.x;
            pressed = if (near and @abs(b.vel.x) > 1) pressed + 1 else 0;
            try testing.expect(pressed < 60);
        }
    }
    try testing.expect(checked == 12);
}

fn count(r: *sim.Room, species: sim.defs.Species) usize {
    var n: usize = 0;
    for (r.ents()) |*e| n += @intFromBool(e.is(species));
    return n;
}

test "the map hides secret doors until they are used" {
    var found: usize = 0;
    for (0..12) |seed| {
        if (found == 3) break;
        const g = try Rig.create(1, .{ .match = .{ .seed = seed } });
        defer g.destroy();
        const l = g.seat(0).land;
        const c = &g.clients[0];
        const n, const door = search: for (l.world.rooms) |*n| {
            if (n.kind != .normal) continue;
            for (n.exits()) |e| if (e.secret) break :search .{ n, e };
        } else continue;
        found += 1;
        const tile = sim.RoomBuilder.doorTile(n, door);
        const x = tile.x;
        const y = tile.y;
        try g.place(0, l, n.id, .init(px(x, if (door.side == .left) 24 else -8), px(y + 1, -10)));
        g.clear(0);
        c.held = press(door.side);
        try g.run(60);
        try testing.expectEqual(n.id, g.seat(0).room.?);
        const shown = c.map.get(.{ l.id, n.id }).?;
        try testing.expect(shown < n.exits().len);
        const field = &g.room(0).field;
        for (0..2) |k| for (0..sim.RoomBuilder.door_h) |dy| {
            const depth: i32 = @intCast(k);
            field.setMat(if (door.side == .left) depth else field.w - 1 - depth, y - @as(i32, @intCast(dy)), .empty);
        };
        try g.run(60);
        try testing.expectEqual(door.neighbor, g.seat(0).room.?);
        try testing.expectEqual(3, c.map.count());
        try testing.expect(c.map.get(.{ l.id, n.id }).? > shown);
    }
    try testing.expectEqual(3, found);
}

test "every door works in practice" {
    // Uses every open door of many rooms with real physics, climbing the whole ladder for upward and downward exits.
    var tried: [4]usize = @splat(0);
    for (0..6) |seed| {
        const g = try Rig.create(1, .{ .match = .{ .seed = seed } });
        defer g.destroy();
        const c = &g.clients[0];
        for (0..14) |_| {
            const n = g.node(0);
            g.clear(0);
            g.room(0).lockdown = .over;
            g.ent(0).hp = 1e6;
            var best: ?World.Exit = null;
            for (n.exits()) |e| {
                if (e.gate != .none or e.secret) continue;
                const b = best orelse {
                    best = e;
                    continue;
                };
                const mine = tried[@backingInt(e.side)];
                const theirs = tried[@backingInt(b.side)];
                if (mine < theirs or (mine == theirs and e.neighbor > b.neighbor)) best = e;
            }
            const e = best.?;
            tried[@backingInt(e.side)] += 1;
            const tile = sim.RoomBuilder.doorTile(n, e);
            const x = tile.x;
            var y = tile.y;
            const field = &g.room(0).field;
            for (0..80) |_| {
                if (field.at(x + 1, y).mat != .ladder) break;
                y += if (e.side == .up) 1 else -1;
            }
            if (e.side == .up) y -= 1;
            g.warp(0, .init(px(x, if (e.side == .up or e.side == .down) 16 else 8), px(y + 1, -10)));
            try g.run(5);
            for (0..90) |_| {
                if (g.seat(0).room.? != n.id) break;
                c.held = press(e.side);
                try g.run(14);
                c.held = .{};
                try g.run(6);
            }
            errdefer std.debug.print("seed {d} room {d} {t} going {t}\n", .{ seed, n.id, n.theme, e.side });
            try testing.expectEqual(e.neighbor, g.seat(0).room.?);
            g.clear(0);
            try g.run(60);
            try testing.expectEqual(e.neighbor, g.seat(0).room.?);
        }
    }
    for (tried) |n| try testing.expect(n > 5);
}

test "one drop through a hatch lands in the room below" {
    var tried: usize = 0;
    for (0..30) |seed| {
        const g = try Rig.create(1, .{ .match = .{ .seed = seed } });
        defer g.destroy();
        const n = g.node(0);
        const e = for (n.exits()) |e| {
            if (e.side == .down) break e;
        } else continue;
        tried += 1;
        const tile = sim.RoomBuilder.doorTile(n, e);
        const x = tile.x;
        var y = tile.y;
        for (0..80) |_| {
            if (g.room(0).field.at(x + 1, y).mat != .ladder) break;
            y -= 1;
        }
        g.warp(0, .init(px(x, 16), px(y + 1, -10)));
        try g.run(5);
        try testing.expect(g.body(0).move.ground);
        g.clients[0].held = .{ .down = true, .jump = true };
        try g.run(4);
        g.clients[0].held = .{};
        try g.run(50);
        try testing.expectEqual(e.neighbor, g.seat(0).room.?);
    }
    try testing.expect(tried > 3);
}

test "leaving and falling silent clean up the world" {
    const g = try Rig.create(3, .{});
    defer g.destroy();
    g.clients[1].leave(g);
    try g.run(5);
    try testing.expectEqual(2, g.server.online());
    try testing.expectEqual(2, g.match().lands.items.len);
    try testing.expect(g.clients[0].said("P1 LEFT"));
    g.clients[2].slot = null;
    try g.run(601);
    try testing.expectEqual(1, g.match().lands.items.len);
    g.clients[0].leave(g);
    try testing.expectEqual(null, g.server.matches[0]);
}

test "someone who sends but never hears is dropped, not waited for" {
    const g = try Rig.create(2, .{});
    defer g.destroy();
    const r = g.room(1);
    g.clear(1);
    for (0..1200) |i| {
        // Everything changes all the time, and the first client never acknowledges any of it.
        for (0..200) |k| r.field.setMat(@intCast(k % 40 + 3), @intCast(k / 40 + 3), if (i % 2 == 0) .glass else .ice);
        g.clients[1].have = 0;
        g.clients[1].buf.clearRetainingCapacity();
        g.clients[0].press(1, g);
        if (g.clients[1].slot != null) g.clients[1].press(1, g);
        g.server.tick(g);
        if (g.server.online() == 1) break;
    }
    try testing.expectEqual(1, g.server.online());
}

test "garbage and stolen keys do nothing" {
    const g = try Rig.create(1, .{});
    defer g.destroy();
    const c = &g.clients[0];
    const random = g.prng.random();
    const ack = g.seat(0).ack;
    var thief = c.*;
    thief.key +%= 1;
    thief.press(8, g);
    for (0..20_000) |_| {
        var junk: [80]u8 = undefined;
        random.bytes(&junk);
        junk[0] = random.uintLessThan(u8, 6);
        // Half of them know the key, and may do anything but leave.
        if (random.boolean()) {
            std.mem.writeInt(u32, junk[1..5], c.slot.?, .little);
            std.mem.writeInt(u64, junk[5..13], c.key, .little);
            if (junk[0] == @backingInt(protocol.Ask.leave)) junk[0] = @backingInt(protocol.Ask.command);
        }
        if (junk[0] == @backingInt(protocol.Ask.input) or junk[0] == @backingInt(protocol.Ask.command))
            g.server.receive(c.address, junk[0..random.uintAtMost(usize, junk.len)], g);
    }
    try testing.expectEqual(ack, g.seat(0).ack);
    try testing.expectEqual(1, g.server.online());
    g.server.tick(g);
}

test "packets stay within a datagram in a full, fighting room" {
    const g = try Rig.create(16, .{ .match = .{ .seed = 3, .cheats = true, .respawn_ticks = 30 } });
    defer g.destroy();
    const random = g.prng.random();
    const land = g.seat(0).land;
    for (1..16) |i| try g.place(i, land, 0, null);
    for (0..900) |i| {
        for (g.clients, 0..) |*c, k| {
            const s = g.seat(k);
            if (s.room != null) {
                if (s.land != g.match().lands.items[0]) _ = g.match().place(s, g.match().lands.items[0], 0, null);
                if (i % 50 == 0) g.room(k).conjure(g.ent(k), .weapon, random.intRangeLessThan(u8, 1, sim.defs.count(sim.defs.WeaponType)));
            }
            c.held = @bitCast(random.int(u16));
        }
        try g.run(1);
    }
    for (g.clients) |*c| try testing.expect(c.states > 100);
}

test "matches are separate" {
    const g = try Rig.create(17, .{ .capacity = 32 });
    defer g.destroy();
    try testing.expectEqual(16, g.server.matches[0].?.online());
    try testing.expectEqual(1, g.server.matches[1].?.online());
    try testing.expectEqual(1, g.clients[16].last[@backingInt(protocol.Message.roster)].items[0]);
    try testing.expect(!g.clients[16].said("P1 OPENED"));
}

const Way = struct { from: u16, exit: World.Exit };

/// A side door from a vein that opens, to another vein or out of the veins.
fn wayFromVein(w: *const World, to_vein: bool) ?Way {
    for (w.rooms) |*n| {
        if (n.theme != .unox_vein or n.kind != .normal) continue;
        for (n.exits()) |e| {
            const to = &w.rooms[e.neighbor];
            if (e.side.isWall() and e.gate == .none and !e.secret and to.kind == .normal and (to.theme == .unox_vein) == to_vein) return .{ .from = n.id, .exit = e };
        }
    }
    return null;
}

/// Puts the player at a door with the unoxcyte close behind, and has them walk through.
fn flee(g: *Rig, way: Way) !void {
    const land = g.seat(0).land;
    try g.place(0, land, way.from, null);
    g.clear(0);
    const p = &land.prowler;
    try testing.expect(p.room != way.from or p.uid == null);
    const tile = sim.RoomBuilder.doorTile(g.node(0), way.exit);
    g.warp(0, .init(px(tile.x, 8), px(tile.y, -4)));
    const away: f32 = if (way.exit.side == .left) 130 else -130;
    try testing.expect(p.summon(land.rooms[p.room], g.room(0), way.from, g.ent(0).pos.add(.init(away, 0))));
    g.ent(0).invuln = 1000;
    g.clients[0].held = press(way.exit.side);
    for (0..60) |_| {
        try g.run(1);
        if (g.seat(0).room.? == way.exit.neighbor) break;
    } else return error.NeverCrossed;
    g.clients[0].held = .{};
    g.ent(0).invuln = 1000;
}

fn seedWith(to_vein: bool) !*Rig {
    for (1..20) |seed| {
        const g = try Rig.create(1, .{ .match = .{ .seed = seed } });
        if (wayFromVein(&g.seat(0).land.world, to_vein) != null) return g;
        g.destroy();
    }
    return error.NoSuchWorld;
}

test "the unoxcyte follows from vein to vein" {
    const g = try seedWith(true);
    defer g.destroy();
    const land = g.seat(0).land;
    const way = wayFromVein(&land.world, true).?;
    try flee(g, way);
    try testing.expectEqual(0, count(land.rooms[way.from].?, .unoxcyte));
    for (0..60 * 15) |_| {
        if (count(g.room(0), .unoxcyte) == 1) break;
        try g.run(1);
    } else return error.NeverCame;
    try testing.expectEqual(way.exit.neighbor, land.prowler.room);
}

test "the unoxcyte follows out of its veins by one door, and soon goes back" {
    const g = try seedWith(false);
    defer g.destroy();
    const land = g.seat(0).land;
    const way = wayFromVein(&land.world, false).?;
    try flee(g, way);
    g.clear(0);
    for (0..60 * 15) |_| {
        if (count(g.room(0), .unoxcyte) == 1) break;
        try g.run(1);
    } else return error.NeverCame;
    for (0..60 * 60) |_| {
        g.ent(0).invuln = 1000;
        if (count(g.room(0), .unoxcyte) == 0) break;
        try g.run(1);
    } else return error.NeverLeft;
    const p = &land.prowler;
    try testing.expect(!p.dead);
    for (0..60 * 120) |_| {
        g.ent(0).invuln = 1000;
        try g.run(1);
        try testing.expect(land.world.rooms[p.room].theme == .unox_vein);
    }
    try testing.expectEqual(0, count(g.room(0), .unoxcyte));
}

test "the unoxcyte is waiting in its lair, keeps its wounds and stays dead" {
    const g = try Rig.create(1, .{});
    defer g.destroy();
    const land = g.seat(0).land;
    const p = &land.prowler;
    try testing.expect(land.world.rooms[p.room].theme == .unox_vein);
    // It may have set off already.
    p.moving = false;
    p.due = 0;
    p.via = null;
    const lair = p.room;
    try g.place(0, land, lair, null);
    try g.run(2);
    try testing.expectEqual(1, count(g.room(0), .unoxcyte));
    const e = g.room(0).resolve(.{ .uid = p.uid.? }).?;
    try testing.expect(e.pos.dist(g.ent(0).pos) > 100);
    _ = g.room(0).hurt(e, 500, .energy, .none, .zero);
    try g.place(0, land, 0, null);
    try testing.expectEqual(null, p.uid);
    try testing.expect(p.ent.hp < p.ent.max_hp - 400);
    try g.place(0, land, lair, null);
    g.ent(0).invuln = 1000;
    try testing.expect(p.uid != null or p.summon(land.rooms[p.room], g.room(0), lair, g.ent(0).pos));
    _ = g.room(0).hurt(g.room(0).resolve(.{ .uid = p.uid.? }).?, 9999, .energy, g.ent(0).ref(), .zero);
    try g.run(10);
    try testing.expect(p.dead);
    try g.place(0, land, 0, null);
    try g.place(0, land, lair, null);
    try g.run(120);
    try testing.expectEqual(0, count(g.room(0), .unoxcyte));
}

test "the unoxcyte wanders its veins and never leaves them by itself" {
    const g = try Rig.create(1, .{});
    defer g.destroy();
    const land = g.seat(0).land;
    const p = &land.prowler;
    var moved = false;
    const lair = p.room;
    for (0..60 * 60 * 5) |_| {
        g.match().tick();
        moved = moved or p.room != lair;
        try testing.expect(land.world.rooms[p.room].theme == .unox_vein);
    }
    try testing.expect(moved);
    try testing.expect(!p.dead);
}

test "a radar in hand shows the unoxcyte and other players up to two rooms away" {
    const g = try Rig.create(2, .{});
    defer g.destroy();
    const land = g.seat(0).land;
    const last = &g.clients[0].last[@backingInt(protocol.Message.radar)];
    land.prowler.dead = true;
    const near = g.node(0).exits()[0].neighbor;
    try g.place(1, land, near, null);
    g.ent(1).invuln = 1000;
    try g.run(60);
    try testing.expectEqual(0, g.clients[0].count(.radar));
    g.give(0, .weapon, @backingInt(sim.defs.WeaponType.radar));
    try g.run(60);
    try testing.expectEqual(1, last.items[0]);
    try testing.expectEqual(g.match().idOf(g.seat(1)), last.items[1]);
    const n = &land.world.rooms[near];
    const x = std.mem.readInt(i16, last.items[2..4], .little);
    try testing.expect(x >= n.x * 32 and x <= (n.x + n.cw) * 32);

    land.prowler.dead = false;
    land.prowler.room = near;
    land.prowler.due = std.math.maxInt(u64);
    land.prowler.moving = true;
    try g.run(60);
    try testing.expectEqual(2, last.items[0]);
    g.room(0).selectLayout(g.ent(0), 4);
    try g.run(60);
    try testing.expectEqual(0, last.items[0]);

    g.room(0).selectLayout(g.ent(0), 0);
    var far: ?u16 = null;
    for (land.world.rooms) |*o| {
        var walk: World.Walk = undefined;
        World.route(land.world.rooms, 0, o.id, &walk);
        if (walk.hops() > 6 and o.kind == .normal) far = o.id;
    }
    land.prowler.dead = true;
    try g.place(1, land, far.?, null);
    try g.run(60);
    try testing.expectEqual(0, last.items[0]);
}

test "a forced portal opens at once and leads somewhere even for a lone player" {
    const g = try Rig.create(1, .{});
    defer g.destroy();
    const home = g.seat(0).home;
    try testing.expect(!try g.match().forcePortal(g.seat(0)));
    try g.toPortal(0, 0);
    for (0..2) |_| {
        try testing.expect(try g.match().forcePortal(g.seat(0)));
        try testing.expectEqual(.open, g.portal(0));
        try testing.expectEqual(2, g.match().lands.items.len);
    }
    try g.through(0);
    try testing.expect(g.seat(0).land.id != home);
    try testing.expectEqual(.portal, g.node(0).kind);
    try testing.expectEqual(null, g.match().ownerOf(g.seat(0).land));
    try g.through(0);
    try testing.expectEqual(home, g.seat(0).land.id);
    try testing.expectEqual(1, g.match().lands.items.len);
}

test "everyone on a server gets the seed that its rooms draw sprays from" {
    const g: *Rig = try .create(20, .{ .capacity = 32 });
    defer g.destroy();
    const seed = g.clients[0].spray_seed;
    try testing.expect(seed != 0);
    for (g.clients) |*c| try testing.expectEqual(seed, c.spray_seed);
    for (g.server.matches) |m| try testing.expectEqual(seed, m.?.roomOf(&m.?.seat[0]).?.spray_seed);
}

test "the same world plays out differently on every server" {
    var rooms: [2]*sim.Room = undefined;
    var rigs: [2]*Rig = undefined;
    for (&rigs, &rooms, 7..) |*g, *r, keys| {
        g.* = try .create(1, .{ .keys = keys });
        r.* = g.*.match().roomOf(&g.*.match().seat[0]).?;
    }
    defer for (rigs) |g| g.destroy();
    for (rooms[0].field.cells, rooms[1].field.cells) |a, b| try testing.expectEqual(a.mat, b.mat);
    try testing.expectEqual(rooms[0].tick_count, rooms[1].tick_count);
    try testing.expect(rooms[0].rng.state != rooms[1].rng.state);
}

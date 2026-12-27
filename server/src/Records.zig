//! Lifetime kills and deaths of everyone who played on this server, in an SQLite file. Players are known by a secret only
//! their game has, since anybody can take any name.
const std = @import("std");

const Records = @This();

const Db = opaque {};
const Statement = opaque {};
const ok = 0;
const row = 100;
const done = 101;
const read_write_create = 0x2 | 0x4;
/// Tells SQLite to use what it is given before the next step.
const static: ?*const anyopaque = null;
extern fn sqlite3_open_v2(path: [*:0]const u8, db: *?*Db, flags: c_int, vfs: ?[*:0]const u8) c_int;
extern fn sqlite3_close_v2(db: ?*Db) c_int;
extern fn sqlite3_errmsg(db: ?*Db) [*:0]const u8;
extern fn sqlite3_busy_timeout(db: *Db, ms: c_int) c_int;
extern fn sqlite3_exec(db: *Db, sql: [*:0]const u8, each: ?*const anyopaque, context: ?*anyopaque, message: ?*anyopaque) c_int;
extern fn sqlite3_prepare_v2(db: *Db, sql: [*]const u8, len: c_int, out: *?*Statement, tail: ?*[*]const u8) c_int;
extern fn sqlite3_bind_blob(s: *Statement, i: c_int, data: [*]const u8, len: c_int, free: ?*const anyopaque) c_int;
extern fn sqlite3_bind_text(s: *Statement, i: c_int, data: [*]const u8, len: c_int, free: ?*const anyopaque) c_int;
extern fn sqlite3_bind_int64(s: *Statement, i: c_int, v: i64) c_int;
extern fn sqlite3_step(s: *Statement) c_int;
extern fn sqlite3_reset(s: *Statement) c_int;
extern fn sqlite3_finalize(s: ?*Statement) c_int;
extern fn sqlite3_column_int64(s: *Statement, i: c_int) i64;

pub const Id = [16]u8;
pub const Score = struct { kills: i64 = 0, deaths: i64 = 0 };

db: *Db,
adding: *Statement,
finding: *Statement,
/// Differs between servers, so that none learns the secret a player has on another.
salt: u64,
/// Whether there are changes that are not on disk yet.
begun: bool = false,

/// On failure, `why` says what went wrong if there is anything to say.
pub fn open(path: [*:0]const u8, random: std.Random, why: *[256]u8) error{Sqlite}!Records {
    var maybe: ?*Db = null;
    const opened = sqlite3_open_v2(path, &maybe, read_write_create, null);
    errdefer _ = sqlite3_close_v2(maybe);
    errdefer _ = std.fmt.bufPrintSentinel(why, "{s}", .{sqlite3_errmsg(maybe)}, 0) catch {
        why[0] = 0;
    };
    if (opened != ok) return error.Sqlite;
    const db = maybe.?;
    _ = sqlite3_busy_timeout(db, 100);
    try exec(db,
        \\PRAGMA journal_mode = WAL;
        \\PRAGMA synchronous = NORMAL;
        \\CREATE TABLE IF NOT EXISTS server (salt INTEGER NOT NULL);
        \\CREATE TABLE IF NOT EXISTS players (
        \\    id BLOB PRIMARY KEY,
        \\    name TEXT NOT NULL,
        \\    kills INTEGER NOT NULL,
        \\    deaths INTEGER NOT NULL
        \\) WITHOUT ROWID;
    );
    const seeding = try prepare(db, "INSERT INTO server SELECT ?1 WHERE NOT EXISTS (SELECT 1 FROM server)");
    defer _ = sqlite3_finalize(seeding);
    _ = sqlite3_bind_int64(seeding, 1, random.int(i64));
    if (sqlite3_step(seeding) != done) return error.Sqlite;
    const salting = try prepare(db, "SELECT salt FROM server");
    defer _ = sqlite3_finalize(salting);
    if (sqlite3_step(salting) != row) return error.Sqlite;
    const salt: u64 = @bitCast(sqlite3_column_int64(salting, 0));
    const adding = try prepare(db,
        \\INSERT INTO players (id, name, kills, deaths) VALUES (?1, ?2, ?3, ?4)
        \\ON CONFLICT (id) DO UPDATE SET name = excluded.name, kills = kills + excluded.kills, deaths = deaths + excluded.deaths
    );
    errdefer _ = sqlite3_finalize(adding);
    return .{ .db = db, .adding = adding, .finding = try prepare(db, "SELECT kills, deaths FROM players WHERE id = ?1"), .salt = salt };
}

pub fn close(r: *Records) void {
    _ = r.flush();
    _ = sqlite3_finalize(r.adding);
    _ = sqlite3_finalize(r.finding);
    _ = sqlite3_close_v2(r.db);
}

fn exec(db: *Db, sql: [*:0]const u8) error{Sqlite}!void {
    if (sqlite3_exec(db, sql, null, null, null) != ok) return error.Sqlite;
}

fn prepare(db: *Db, sql: []const u8) error{Sqlite}!*Statement {
    var s: ?*Statement = null;
    if (sqlite3_prepare_v2(db, sql.ptr, @intCast(sql.len), &s, null) != ok) return error.Sqlite;
    return s.?;
}

/// Counts something. It is on disk after the next flush.
pub fn add(r: *Records, id: *const Id, name: []const u8, score: Score) error{Sqlite}!void {
    if (!r.begun) try exec(r.db, "BEGIN");
    r.begun = true;
    const s = r.adding;
    defer _ = sqlite3_reset(s);
    _ = sqlite3_bind_blob(s, 1, id, id.len, static);
    _ = sqlite3_bind_text(s, 2, name.ptr, @intCast(name.len), static);
    _ = sqlite3_bind_int64(s, 3, score.kills);
    _ = sqlite3_bind_int64(s, 4, score.deaths);
    if (sqlite3_step(s) != done) return error.Sqlite;
}

/// Returns false if it could not write. What was counted is kept for the next try.
pub fn flush(r: *Records) bool {
    if (!r.begun) return true;
    exec(r.db, "COMMIT") catch return false;
    r.begun = false;
    return true;
}

pub fn find(r: *Records, id: *const Id) Score {
    const s = r.finding;
    defer _ = sqlite3_reset(s);
    _ = sqlite3_bind_blob(s, 1, id, id.len, static);
    if (sqlite3_step(s) != row) return .{};
    return .{ .kills = sqlite3_column_int64(s, 0), .deaths = sqlite3_column_int64(s, 1) };
}

/// What went wrong last.
pub fn failure(r: *const Records) [*:0]const u8 {
    return sqlite3_errmsg(r.db);
}

test "scores add up and outlive the server" {
    const testing = std.testing;
    var tmp = testing.tmpDir(.{});
    defer tmp.cleanup();
    var buf: [128]u8 = undefined;
    const path = try std.fmt.bufPrintSentinel(&buf, ".zig-cache/tmp/{s}/players.db", .{tmp.sub_path}, 0);
    var prng: std.Random.DefaultPrng = .init(4);
    var why: [256]u8 = undefined;
    const ann: Id = @splat(1);
    const bob: Id = @splat(2);
    var salt: u64 = 0;
    for (1..4) |run| {
        var r: Records = try .open(path, prng.random(), &why);
        defer r.close();
        if (run > 1) try testing.expectEqual(salt, r.salt);
        salt = r.salt;
        try r.add(&ann, "ANN", .{ .kills = 1 });
        try r.add(&bob, "BOB", .{ .deaths = 1 });
        try testing.expect(r.flush());
        try r.add(&ann, "ANNE", .{ .kills = 1, .deaths = 1 });
        const n: i64 = @intCast(run);
        try testing.expectEqual(Score{ .kills = 2 * n, .deaths = n }, r.find(&ann));
        try testing.expectEqual(Score{ .deaths = n }, r.find(&bob));
        try testing.expectEqual(Score{}, r.find(&@splat(3)));
    }
    try testing.expectError(error.Sqlite, open("no/such/folder/players.db", prng.random(), &why));
    try testing.expect(std.mem.find(u8, &why, "unable to open") != null);
}

//! Player locomotion. Kicking off a wall carries you away from it, and the same wall cannot be kicked twice before
//! touching the ground or another one, so only narrow shafts can be climbed that way. Runs identically on the server and
//! in client prediction, so it may only depend on its arguments.
const std = @import("std");
const grid = @import("grid.zig");
const body = @import("body.zig");
const Grid = grid.Grid;
const Gate = body.Gate;
const Vec2 = @import("Vec2.zig").Vec2;

pub const half: Vec2 = .init(5, 10);
pub const ticks_per_second = 60;
pub const dt: f32 = 1.0 / @as(f32, ticks_per_second);
pub const speed: f32 = 112;
const jump_vel: f32 = 290;
const gravity: f32 = 900;
const max_fall: f32 = 340;
const dash_speed: f32 = 400;
pub const dash_length: f32 = 0.17;
/// Seconds between dashes, by level.
const dash_wait = [4]f32{ 0.55, 0.55, 0.42, 0.3 };
/// Seconds of thrust between landings, by level of the jetpack.
pub const jet_time = [4]f32{ 0, 0.7, 1.1, 1.5 };
const jet_speed: f32 = 185;
const jet_thrust: f32 = 2200;
const climb_up: f32 = 100;
const climb_down: f32 = 135;
const tile: f32 = grid.tile;

pub const Buttons = packed struct(u16) {
    left: bool = false,
    right: bool = false,
    up: bool = false,
    down: bool = false,
    jump: bool = false,
    dash: bool = false,
    fire_l: bool = false,
    fire_r: bool = false,
    interact: bool = false,
    detonate: bool = false,
    _unused: u2 = 0,
    heal: bool = false,
    _: u3 = 0,

    pub fn since(now: Buttons, before: Buttons) Buttons {
        return @bitCast(@as(u16, @bitCast(now)) & ~@as(u16, @bitCast(before)));
    }
};

pub const Input = extern struct {
    seq: u32 = 0,
    buttons: Buttons = .{},
    /// Fraction of a full turn.
    aim: u16 = 0,
};

pub const MoveState = extern struct {
    pos: Vec2 = .{},
    vel: Vec2 = .{},
    dash_dir: Vec2 = .{},
    coyote: f32 = 0,
    buffer: f32 = 0,
    dash_time: f32 = 0,
    dash_cool: f32 = 0,
    drop_time: f32 = 0,
    /// Seconds of thrust left.
    fuel: f32 = 0,
    face: i8 = 0,
    wall: i8 = 0,
    kicked: i8 = 0,
    air_jumps: u8 = 0,
    ground: bool = false,
    climb: bool = false,
    jet: bool = false,
    /// Left the ground, a wall or thin air by jumping in this very step.
    jumped: bool = false,
    prev: Buttons = .{},
    /// In the grip of something that has to let go first.
    held: bool = false,
    _: u8 = 0,
};

pub fn step(s: *MoveState, input: Input, g: Grid, gates: []const Gate, abilities: u32) void {
    const b = input.buttons;
    const pressed = b.since(s.prev);
    s.prev = b;
    s.jumped = false;
    const dir = axis(b.left, b.right);
    if (dir != 0) s.face = @intFromFloat(dir);
    if (s.held) {
        s.vel = .zero;
        s.dash_time = 0;
        s.buffer = 0;
        s.climb = false;
        s.jet = false;
        return;
    }

    const mid = g.atPos(s.pos);
    const wet = mid.fluid != .none and mid.level >= 3;
    const ice = s.ground and g.atPos(s.pos.add(.init(0, half.y + 3))).mat.flags().slippery;

    s.coyote = if (s.ground) 0.09 else @max(0, s.coyote - dt);
    s.buffer = if (pressed.jump) 0.12 else @max(0, s.buffer - dt);
    s.dash_cool = @max(0, s.dash_cool - dt);
    s.drop_time = @max(0, s.drop_time - dt);
    if (s.ground or s.climb or wet) s.kicked = 0;
    if (s.ground) refill(s, abilities);

    if (pressed.dash and s.dash_cool <= 0 and body.has(abilities, .phase_dash)) {
        const d: Vec2 = .init(dir, axis(b.up, b.down));
        s.dash_dir = if (d.x == 0 and d.y == 0)
            .init(if (s.face == 0) 1 else @floatFromInt(s.face), 0)
        else
            d.normalized();
        s.dash_time = dash_length;
        s.dash_cool = dash_wait[body.level(abilities, .phase_dash)];
    }

    if (s.dash_time > 0) {
        s.climb = false;
        s.dash_time -= dt;
        s.vel = s.dash_dir.scale(dash_speed);
        if (s.dash_time <= 0) s.vel = s.vel.scale(0.4);
    } else {
        if (climb(s, b, pressed, dir, g, gates, abilities)) return;
        steer(s, b, pressed, dir, wet, ice);
    }

    const rising = s.vel.y < 0;
    const hit = body.move(g, &s.pos, &s.vel, half, .{
        .dt = dt,
        .grounded = s.ground and !rising,
        .drop = s.drop_time > 0 or (wet and b.down),
        .barriers = .{ .gates = gates, .abilities = abilities },
    });
    s.ground = hit.floor;
    s.wall = 0;
    if (!s.ground) {
        if (body.overlaps(g, s.pos.add(.init(1.5, 0)), half)) {
            s.wall = 1;
        } else if (body.overlaps(g, s.pos.sub(.init(1.5, 0)), half)) {
            s.wall = -1;
        }
    }
}

fn refill(s: *MoveState, abilities: u32) void {
    s.air_jumps = body.level(abilities, .rocket_jump);
    s.fuel = jet_time[body.level(abilities, .jetpack)];
    s.jet = false;
}

/// Running, jumping, swimming, flying and falling.
fn steer(s: *MoveState, b: Buttons, pressed: Buttons, dir: f32, wet: bool, ice: bool) void {
    const wall: f32 = @floatFromInt(s.wall);
    const target = dir * speed * @as(f32, if (wet) 0.7 else 1);
    const fast = @abs(s.vel.x) > speed * 1.05 and
        std.math.sign(s.vel.x) == std.math.sign(if (target == 0) s.vel.x else target);
    const accel: f32 = if (ice) 160 else if (s.ground) 1300 else if (fast) 260 else 850;
    s.vel.x = approach(s.vel.x, target, accel * dt);

    if (b.down and pressed.jump) {
        s.drop_time = 0.16;
        s.buffer = 0;
    } else if (s.buffer > 0) {
        if (s.coyote > 0) {
            s.vel.y = -jump_vel;
            s.buffer = 0;
            s.coyote = 0;
            s.jumped = true;
        } else if (s.wall != 0 and s.wall != s.kicked) {
            s.vel = .init(-wall * 210, -jump_vel * 0.6);
            s.kicked = s.wall;
            s.buffer = 0;
            s.jumped = true;
        } else if (s.air_jumps > 0 and !wet) {
            s.air_jumps -= 1;
            s.vel.y = -jump_vel;
            s.buffer = 0;
            s.jumped = true;
        } else if (s.fuel > 0 and !wet) {
            s.jet = true;
            s.buffer = 0;
        }
    }
    if (!b.jump or wet or s.fuel <= 0) s.jet = false;

    if (wet) {
        s.vel.y = if (b.jump and !b.down)
            approach(s.vel.y, -135, 900 * dt)
        else
            approach(s.vel.y, if (b.down) 110 else 45, 500 * dt);
    } else if (s.jet and s.vel.y >= -jet_speed) {
        s.fuel = @max(0, s.fuel - dt);
        s.vel.y = approach(s.vel.y, -jet_speed, jet_thrust * dt);
    } else {
        const pull = if (s.vel.y < 0 and !b.jump) gravity * 1.9 else gravity;
        s.vel.y = @min(max_fall, s.vel.y + pull * dt);
        if (s.wall != 0 and dir == wall and s.vel.y > 60) s.vel.y = 60;
    }
}

/// Up or down takes hold of a ladder, jump lets go of it. Returns true if the ladder handled this step.
fn climb(s: *MoveState, b: Buttons, pressed: Buttons, dir: f32, g: Grid, gates: []const Gate, abilities: u32) bool {
    const feet = s.pos.add(.init(0, half.y - 1));
    const under = s.pos.add(.init(0, half.y + 2));
    const on = rung(g, s.pos) or rung(g, feet);
    const below = rung(g, under);
    s.climb = if (s.climb)
        on or (b.down and below)
    else
        s.drop_time <= 0 and ((b.up and on) or (b.down and below)) and !pressed.jump;
    if (!s.climb) return false;

    s.coyote = 0;
    s.buffer = 0;
    s.wall = 0;
    refill(s, abilities);
    if (pressed.jump) {
        s.climb = false;
        s.drop_time = 0.2;
        s.vel = .init(dir * speed, if (b.down) 60 else -jump_vel);
        s.jumped = !b.down;
        return false;
    }

    const hold = if (rung(g, s.pos)) s.pos else if (rung(g, feet)) feet else under;
    const middle = @floor(hold.x / tile) * tile + @as(f32, if (rung(g, hold.sub(.init(tile, 0)))) 0 else tile);
    const idle = b.up == b.down;
    s.vel.x = if (dir != 0 and idle) dir * 60 else std.math.clamp((middle - s.pos.x) / dt, -90, 90);
    s.vel.y = if (idle) 0 else if (b.up) -climb_up else climb_down;
    const hit = body.move(g, &s.pos, &s.vel, half, .{
        .dt = dt,
        .drop = true,
        .barriers = .{ .gates = gates, .abilities = abilities },
    });
    s.ground = hit.floor;
    if (s.ground or !(rung(g, s.pos) or rung(g, s.pos.add(.init(0, half.y - 1))))) s.climb = false;
    return true;
}

fn rung(g: Grid, p: Vec2) bool {
    return g.matClamped(grid.tileOf(p.x), grid.tileOf(p.y)) == .ladder;
}

fn axis(neg: bool, pos: bool) f32 {
    return @floatFromInt(@as(i8, @intFromBool(pos)) - @intFromBool(neg));
}

pub fn approach(v: f32, target: f32, by: f32) f32 {
    return if (v < target) @min(target, v + by) else @max(target, v - by);
}

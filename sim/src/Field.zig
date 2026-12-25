//! A room's tiles while they change: digging, flooding, burning.
const std = @import("std");
const grid = @import("grid.zig");
const Cell = grid.Cell;
const Mat = grid.Mat;
const Fluid = grid.Fluid;

const Field = @This();

pub const max_level = 8;
/// Digging more living wall than this within one tick leaves the excess unhealed.
const max_cut = 512;

w: i32,
h: i32,
cells: []Cell,
wear: []f32,
/// Cells changed not yet settled, each listed once.
dirty: []u16,
dirty_len: usize = 0,
/// Counts changes to materials and fluids.
revision: u32 = 0,
is_dirty: []bool,
/// Living wall worn through since the owner last cleared it.
cut: [max_cut]u16 = undefined,
cut_len: usize = 0,

pub fn init(gpa: std.mem.Allocator, w: u16, h: u16, cells: []const Cell) !Field {
    const n = @as(usize, w) * h;
    std.debug.assert(n > 0 and n <= std.math.maxInt(u16) and cells.len == n);
    const own = try gpa.dupe(Cell, cells);
    errdefer gpa.free(own);
    const wear = try gpa.alloc(f32, n);
    errdefer gpa.free(wear);
    @memset(wear, 0);
    const dirty = try gpa.alloc(u16, n);
    errdefer gpa.free(dirty);
    const is_dirty = try gpa.alloc(bool, n);
    @memset(is_dirty, false);
    return .{ .w = w, .h = h, .cells = own, .wear = wear, .dirty = dirty, .is_dirty = is_dirty };
}

pub fn deinit(f: *Field, gpa: std.mem.Allocator) void {
    gpa.free(f.cells);
    gpa.free(f.wear);
    gpa.free(f.dirty);
    gpa.free(f.is_dirty);
}

pub fn view(f: *const Field) grid.Grid {
    return .{ .cells = f.cells.ptr, .w = f.w, .h = f.h };
}

pub fn contains(f: *const Field, x: i32, y: i32) bool {
    return x >= 0 and y >= 0 and x < f.w and y < f.h;
}

pub fn index(f: *const Field, x: i32, y: i32) u16 {
    return @intCast(y * f.w + x);
}

pub fn at(f: *const Field, x: i32, y: i32) Cell {
    return f.view().at(x, y);
}

pub fn solid(f: *const Field, x: i32, y: i32) bool {
    return f.at(x, y).mat.flags().solid;
}

pub fn open(f: *const Field, x: i32, y: i32) bool {
    return !f.solid(x, y);
}

/// Cells changed and not yet settled, oldest first.
pub fn changed(f: *const Field) []const u16 {
    return f.dirty[0..f.dirty_len];
}

/// Forgets the first `n` changes, once they have been passed on.
pub fn settle(f: *Field, n: usize) void {
    for (f.dirty[0..n]) |i| f.is_dirty[i] = false;
    std.mem.copyForwards(u16, f.dirty[0 .. f.dirty_len - n], f.dirty[n..f.dirty_len]);
    f.dirty_len -= n;
}

fn mark(f: *Field, i: usize) void {
    if (f.is_dirty[i]) return;
    f.is_dirty[i] = true;
    f.dirty[f.dirty_len] = @intCast(i);
    f.dirty_len += 1;
}

pub fn setMat(f: *Field, x: i32, y: i32, m: Mat) void {
    if (!f.contains(x, y)) return;
    const i = f.index(x, y);
    const c = &f.cells[i];
    if (c.mat == m) return;
    c.mat = m;
    f.revision +%= 1;
    f.wear[i] = 0;
    if (m.flags().solid) {
        c.fluid = .none;
        c.level = 0;
    }
    f.mark(i);
}

pub fn setFluid(f: *Field, x: i32, y: i32, fluid: Fluid, level: i32) void {
    if (!f.contains(x, y)) return;
    const i = f.index(x, y);
    const c = &f.cells[i];
    const l: u8 = @intCast(std.math.clamp(level, 0, max_level));
    const kind: Fluid = if (l == 0) .none else fluid;
    if (c.fluid == kind and c.level == l) return;
    c.fluid = kind;
    c.level = l;
    f.revision +%= 1;
    f.mark(i);
}

pub fn setFire(f: *Field, x: i32, y: i32, fire: i32) void {
    if (!f.contains(x, y)) return;
    const i = f.index(x, y);
    const c = &f.cells[i];
    const was = c.fire > 0;
    c.fire = @intCast(std.math.clamp(fire, 0, 255));
    if (was != (c.fire > 0)) f.mark(i);
}

/// Accumulates wear and returns true when the tile gives way.
pub fn damage(f: *Field, x: i32, y: i32, amount: f32) bool {
    if (!f.contains(x, y)) return false;
    const i = f.index(x, y);
    const m = f.cells[i].mat;
    if (!m.flags().solid) return false;
    const toughness = m.toughness() orelse return false;
    f.wear[i] += amount;
    if (f.wear[i] < toughness) return false;
    f.setMat(x, y, .empty);
    if (m == .flesh and f.cut_len < max_cut) {
        f.cut[f.cut_len] = i;
        f.cut_len += 1;
    }
    return true;
}

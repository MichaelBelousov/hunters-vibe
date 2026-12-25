//! Game rules shared by the Zig server and, through c_api.zig, the C# client. Everything here is a pure function of its
//! arguments: no clocks or globals, and allocation only when a room is made, so both sides compute identical results.
pub const grid = @import("grid.zig");
pub const body = @import("body.zig");
pub const player = @import("player.zig");
pub const math = @import("math.zig");
pub const defs = @import("defs.zig");
pub const entity = @import("entity.zig");
pub const Bag = @import("Bag.zig");
pub const Field = @import("Field.zig");
pub const CellSim = @import("CellSim.zig");
pub const Rng = @import("Rng.zig");
pub const Room = @import("Room.zig");
pub const Trail = @import("Trail.zig");
pub const unoxcyte = @import("unoxcyte.zig");
pub const World = @import("World.zig");
pub const RoomBuilder = @import("RoomBuilder.zig");
pub const combat = @import("combat.zig");
pub const gadgets = @import("gadgets.zig");
pub const command = @import("command.zig");
pub const dump = @import("dump.zig");
pub const Vec2 = @import("Vec2.zig").Vec2;

pub const Command = command.Command;
pub const Cell = grid.Cell;
pub const Mat = grid.Mat;
pub const Fluid = grid.Fluid;
pub const Grid = grid.Grid;
pub const Gate = body.Gate;
pub const Ability = body.Ability;
pub const Input = player.Input;
pub const Buttons = player.Buttons;
pub const MoveState = player.MoveState;

test {
    _ = grid;
    _ = body;
    _ = player;
    _ = math;
    _ = @import("room_test.zig");
    _ = @import("golden_test.zig");
    _ = @import("world_test.zig");
}

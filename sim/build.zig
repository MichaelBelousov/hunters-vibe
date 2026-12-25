const std = @import("std");

pub fn build(b: *std.Build) void {
    const target = b.standardTargetOptions(.{});
    const optimize = b.standardOptimizeOption(.{});

    const sim = b.addModule("sim", .{
        .root_source_file = b.path("src/root.zig"),
        .target = target,
        .optimize = optimize,
    });

    const lib = b.addLibrary(.{
        .name = "bounty_sim",
        .linkage = .dynamic,
        .root_module = b.createModule(.{
            .root_source_file = b.path("src/c_api.zig"),
            .target = target,
            .optimize = optimize,
            .strip = optimize != .debug,
            .imports = &.{.{ .name = "sim", .module = sim }},
        }),
    });
    b.installArtifact(lib);

    const tests = b.addTest(.{ .root_module = sim });
    b.step("test", "Run tests").dependOn(&b.addRunArtifact(tests).step);
}

const std = @import("std");

pub fn build(b: *std.Build) void {
    const target = b.standardTargetOptions(.{});
    const optimize = b.standardOptimizeOption(.{});
    const sim = b.dependency("bounty_sim", .{ .target = target, .optimize = optimize }).module("sim");

    const exe = b.addExecutable(.{ .name = "bounty-server", .root_module = module(b, "src/main.zig", target, optimize, sim) });
    b.installArtifact(exe);
    const run = b.addRunArtifact(exe);
    run.addPassthruArgs();
    b.step("run", "Run the server: [address:port]").dependOn(&run.step);

    // What the game loads: the rules, and the server for whoever hosts.
    const lib = b.addLibrary(.{ .name = "bounty_sim", .linkage = .dynamic, .root_module = module(b, "src/c_api.zig", target, optimize, sim) });
    lib.root_module.strip = optimize != .debug;
    b.step("lib", "Build the library the game loads").dependOn(&b.addInstallArtifact(lib, .{}).step);

    const fast_sim = b.dependency("bounty_sim", .{ .target = target, .optimize = .safe }).module("sim");
    const bench = b.addExecutable(.{ .name = "bounty-bench", .root_module = module(b, "src/bench.zig", target, .safe, fast_sim) });
    b.step("bench", "Measure tick cost on one core").dependOn(&b.addRunArtifact(bench).step);

    const tests = b.addTest(.{ .root_module = module(b, "src/Server.zig", target, optimize, sim) });
    b.step("test", "Run tests").dependOn(&b.addRunArtifact(tests).step);
}

fn module(b: *std.Build, path: []const u8, target: std.Build.ResolvedTarget, optimize: std.lang.Optimize, sim: *std.Build.Module) *std.Build.Module {
    return b.createModule(.{
        .root_source_file = b.path(path),
        .target = target,
        .optimize = optimize,
        .imports = &.{.{ .name = "sim", .module = sim }},
    });
}

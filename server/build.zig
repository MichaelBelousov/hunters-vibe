const std = @import("std");

pub fn build(b: *std.Build) void {
    const target = b.standardTargetOptions(.{});
    const optimize = b.standardOptimizeOption(.{});
    const sim = b.dependency("bounty_sim", .{ .target = target, .optimize = optimize }).module("sim");

    const linux = target.result.os.tag == .linux;
    const exe = b.addExecutable(.{ .name = "bounty-server", .root_module = module(b, "src/main.zig", target, optimize, sim) });
    if (linux) b.installArtifact(exe);
    const run = b.addRunArtifact(exe);
    run.addPassthruArgs();
    b.step("run", "Run the server, on Linux: [address:port]").dependOn(&run.step);

    // What the game loads: the rules, and the server for whoever hosts.
    const lib = b.addLibrary(.{ .name = "bounty_sim", .linkage = .dynamic, .root_module = module(b, "src/c_api.zig", target, optimize, sim) });
    lib.root_module.strip = optimize != .debug;
    b.step("lib", "Build the library the game loads").dependOn(&b.addInstallArtifact(lib, .{}).step);

    const fast_sim = b.dependency("bounty_sim", .{ .target = target, .optimize = .safe }).module("sim");
    const bench = b.addExecutable(.{ .name = "bounty-bench", .root_module = module(b, "src/bench.zig", target, .safe, fast_sim) });
    b.step("bench", "Measure tick cost on one core").dependOn(&b.addRunArtifact(bench).step);

    const protocol = module(b, "src/protocol.zig", target, .safe, fast_sim);
    const load_module = module(b, "test/load/main.zig", target, .safe, fast_sim);
    load_module.addImport("protocol", protocol);
    const fast_server = b.addExecutable(.{ .name = "bounty-server", .root_module = module(b, "src/main.zig", target, .safe, fast_sim) });
    const load = b.addRunArtifact(b.addExecutable(.{ .name = "bounty-load", .root_module = load_module }));
    load.addArtifactArg(fast_server);
    load.addPassthruArgs();
    load.stdio = .inherit;
    b.step("load", "Play against a server with thousands of simulated players: [--help]").dependOn(&load.step);

    const crowd_module = module(b, "test/load/crowd.zig", target, .safe, fast_sim);
    crowd_module.addImport("udp", module(b, "src/Udp.zig", target, .safe, fast_sim));
    const crowd = b.addRunArtifact(b.addExecutable(.{ .name = "bounty-crowd", .root_module = crowd_module }));
    crowd.addPassthruArgs();
    crowd.stdio = .inherit;
    b.step("crowd", "Measure the traffic of one room full of players shooting: [--help]").dependOn(&crowd.step);

    const tests = b.addTest(.{ .root_module = module(b, "src/Server.zig", target, optimize, sim) });
    const test_step = b.step("test", "Run tests");
    test_step.dependOn(&b.addRunArtifact(tests).step);
    if (linux) {
        const udp = b.addTest(.{ .root_module = module(b, "src/Udp.zig", target, optimize, sim) });
        test_step.dependOn(&b.addRunArtifact(udp).step);
        test_step.dependOn(&b.addRunArtifact(b.addTest(.{ .root_module = load_module })).step);
        test_step.dependOn(&b.addRunArtifact(b.addTest(.{ .root_module = crowd_module })).step);
    }
}

fn module(b: *std.Build, path: []const u8, target: std.Build.ResolvedTarget, optimize: std.lang.Optimize, sim: *std.Build.Module) *std.Build.Module {
    return b.createModule(.{
        .root_source_file = b.path(path),
        .target = target,
        .optimize = optimize,
        .imports = &.{.{ .name = "sim", .module = sim }},
    });
}

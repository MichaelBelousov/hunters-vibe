using GdUnit4;
using Godot;
using static GdUnit4.Assertions;
namespace Bounty.Tests;
[TestSuite]
public class ProbeTest
{
    [TestCase] public void Pure() => AssertInt(Bounty.Core.Probe.Two).IsEqual(2);
    [TestCase, RequireGodotRuntime]
    public async Task Runtime()
    {
        using var runner = ISceneRunner.Load("res://main.tscn", autoFree: true);
        await runner.SimulateFrames(5);
        AssertObject(runner.Scene()).IsNotNull();
        AssertString(Engine.GetVersionInfo()["string"].AsString()).Contains("4.4.1");
    }
}

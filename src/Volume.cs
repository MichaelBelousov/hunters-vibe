using Godot;

namespace Bounty;

/// How loud everything is, in steps of a quarter.
public static class Volume
{
    const int Steps = 4;
    static int _step = 3;

    /// Where the choice is kept. Nothing is read or written while this is null.
    public static string? File { get; set; }

    public static string Label => _step == 0 ? "SOUND: OFF" : $"SOUND: {_step * 100 / Steps}%";

    public static void Install()
    {
        var saved = new ConfigFile();
        if (File != null && saved.Load(File) == Error.Ok) _step = Math.Clamp(saved.GetValue("sound", "step", _step).AsInt32(), 0, Steps);
        if (AudioServer.GetBusEffectCount(0) == 0) AudioServer.AddBusEffect(0, new AudioEffectHardLimiter { PreGainDb = 9, CeilingDb = -1 });
        Apply();
    }

    public static void Next()
    {
        _step = (_step + Steps) % (Steps + 1);
        Apply();
        if (File == null) return;
        var f = new ConfigFile();
        f.SetValue("sound", "step", _step);
        Error e = f.Save(File);
        if (e != Error.Ok) GD.PushWarning($"Cannot save the sound volume: {e}");
    }

    static void Apply()
    {
        AudioServer.SetBusMute(0, _step == 0);
        AudioServer.SetBusVolumeDb(0, Mathf.LinearToDb(MathF.Max(_step, 1) / (float)Steps));
    }

    /// Steps down on each press and starts over after silence.
    public static Button Button()
    {
        Button b = null!;
        b = Ui.Button(Label, () =>
        {
            Next();
            b.Text = Label;
        });
        return b;
    }
}

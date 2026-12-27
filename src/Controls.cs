using Godot;

namespace Bounty;

/// Player-editable key bindings, two per action, kept in the InputMap. A binding is a physical key code, a negated mouse
/// button, or 0 for nothing.
public static class Controls
{
    public readonly record struct Row(string Name, string Label, int First, int Second);

    static Row Of(string name, string label, Key a, Key b = Key.None) => new(name, label, (int)a, (int)b);
    static Row Of(string name, string label, MouseButton a) => new(name, label, -(int)a, 0);

    public static readonly Row[] Rows =
    {
        Of("left", "MOVE LEFT", Key.A, Key.Left), Of("right", "MOVE RIGHT", Key.D, Key.Right), Of("up", "CLIMB UP", Key.W, Key.Up),
        Of("down", "CLIMB DOWN", Key.S, Key.Down), Of("jump", "JUMP, SWIM", Key.Space), Of("dash", "DASH", Key.Shift),
        Of("interact", "USE", Key.E), Of("heal", "USE MEDKIT", Key.H), Of("map", "MAP", Key.M),
        Of("fire_left", "LEFT HAND", MouseButton.Left), Of("fire_right", "RIGHT HAND", MouseButton.Right),
        Of("layout_1", "LOADOUT 1", Key.Key1), Of("layout_2", "LOADOUT 2", Key.Key2), Of("layout_3", "LOADOUT 3", Key.Key3),
        Of("layout_4", "LOADOUT 4", Key.Key4), Of("layout_5", "LOADOUT 5", Key.Key5),
        Of("layout_next", "NEXT LOADOUT", MouseButton.WheelDown), Of("layout_prev", "PREV LOADOUT", MouseButton.WheelUp),
        Of("detonate", "DETONATE", Key.F), Of("inventory", "INVENTORY", Key.I, Key.Tab), Of("players", "PLAYERS", Key.P),
    };

    static readonly (string Name, Key Key)[] Fixed = { ("menu", Key.Escape), ("console", Key.Quoteleft) };
    static readonly Dictionary<string, int[]> Bound = new();

    /// Where changes are kept. Nothing is read or written while this is null.
    public static string? File { get; set; }

    public static void Install()
    {
        if (Bound.Count > 0) return;
        foreach (var (name, key) in Fixed)
        {
            InputMap.AddAction(name);
            InputMap.ActionAddEvent(name, Event((int)key));
        }
        var saved = new ConfigFile();
        bool any = File != null && saved.Load(File) == Error.Ok;
        foreach (Row r in Rows)
        {
            InputMap.AddAction(r.Name);
            int[] keys = any ? saved.GetValue("keys", r.Name, Array.Empty<int>()).AsInt32Array() : Array.Empty<int>();
            Bound[r.Name] = keys.Length == 2 ? keys : new[] { r.First, r.Second };
            Apply(r.Name);
        }
    }

    public static int Get(string name, int slot) => Bound[name][slot];

    /// Binds a key and takes it away from whatever else used it. Refuses keys that must keep their meaning.
    public static bool Set(string name, int slot, int code)
    {
        if (Fixed.Any(f => (int)f.Key == code)) return false;
        if (code != 0)
            foreach (var (other, keys) in Bound)
                for (int i = 0; i < keys.Length; i++)
                    if (keys[i] == code)
                    {
                        keys[i] = 0;
                        Apply(other);
                    }
        Bound[name][slot] = code;
        Apply(name);
        Save();
        return true;
    }

    public static void Reset()
    {
        foreach (Row r in Rows)
        {
            Bound[r.Name] = new[] { r.First, r.Second };
            Apply(r.Name);
        }
        Save();
    }

    static void Apply(string name)
    {
        InputMap.ActionEraseEvents(name);
        foreach (int code in Bound[name])
            if (code != 0) InputMap.ActionAddEvent(name, Event(code));
    }

    static void Save()
    {
        if (File == null) return;
        var f = new ConfigFile();
        foreach (var (name, keys) in Bound) f.SetValue("keys", name, keys);
        Error e = f.Save(File);
        if (e != Error.Ok) GD.PushWarning($"Cannot save controls: {e}");
    }

    static InputEvent Event(int code) => code > 0 ? new InputEventKey { PhysicalKeycode = (Key)code } : new InputEventMouseButton { ButtonIndex = (MouseButton)(-code) };

    /// The binding a key or button press stands for, or 0 if it is not a fresh press.
    public static int Code(InputEvent e) => e switch
    {
        InputEventKey { Pressed: true, Echo: false } k => (int)k.PhysicalKeycode,
        InputEventMouseButton { Pressed: true } m => -(int)m.ButtonIndex,
        _ => 0,
    };

    public static string Name(int code)
    {
        if (code == 0) return "-";
        if (code < 0)
            return (MouseButton)(-code) switch
            {
                MouseButton.Left => "L CLICK", MouseButton.Right => "R CLICK", MouseButton.Middle => "M CLICK",
                MouseButton.WheelUp => "WHEEL UP", MouseButton.WheelDown => "WHEEL DOWN", _ => $"MOUSE {-code}",
            };
        Key local = DisplayServer.KeyboardGetKeycodeFromPhysical((Key)code);
        return OS.GetKeycodeString(local == Key.None ? (Key)code : local).ToUpperInvariant();
    }

    /// First key of an action, for prompts.
    public static string Hint(string name) => Name(Bound[name].FirstOrDefault(c => c != 0));
}

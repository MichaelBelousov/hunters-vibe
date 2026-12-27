using System.Net.Sockets;
using Bounty.Core.Net;
using Bounty.Core.Sim;
using Godot;

namespace Bounty;

/// One player's whole client: connection, prediction, view, HUD and panels. Several can coexist in one process.
public partial class ClientNode : Node
{
    const float DialTimeout = 6;
    readonly string _host, _name;
    readonly byte[]? _secret;
    readonly int _port;
    CanvasLayer _ui = null!;
    CanvasLayer _top = null!;
    GameMenu? _menu;
    CheatConsole? _console;
    DebugHud? _debug;
    float _dialing;

    /// Null if the server's address could not be found.
    public GameClient Game { get; private set; } = null!;
    public ClientInput Input_ { get; } = new();
    public WorldView View { get; private set; } = null!;
    public Hud Hud { get; private set; } = null!;
    public Sounds Sounds { get; private set; } = null!;
    /// The open tab of the menu, or empty.
    public string PanelName => _menu?.Tab ?? "";
    public bool Paused => _menu != null;
    public bool ConsoleOpen => _console != null;
    public DebugHud? Debug => _debug;
    /// The server, if it runs in this game. Only for cheats.
    public LocalServer? Hosted { get; set; }
    public event Action<string>? Left;

    public ClientNode(string host, int port, string name, byte[]? secret = null)
    {
        _secret = secret;
        _host = host;
        _port = port;
        _name = name;
    }

    public ClientNode() : this("127.0.0.1", Wire.DefaultPort, "HUNTER") { }

    public override void _Ready()
    {
        Controls.Install();
        ILink link;
        try
        {
            link = new UdpLink(_host, _port);
        }
        catch (SocketException e)
        {
            Callable.From(() => Left?.Invoke($"CANNOT DIAL: {e.SocketErrorCode}")).CallDeferred();
            SetPhysicsProcess(false);
            SetProcess(false);
            return;
        }
        Game = new GameClient(link, _name, _secret);
        View = new WorldView(Game);
        Hud = new Hud(Game, View);
        Sounds = new Sounds(Game, View);
        _ui = new CanvasLayer();
        AddChild(Input_);
        AddChild(View);
        AddChild(Sounds);
        AddChild(_ui);
        _ui.AddChild(Hud);
        _top = new CanvasLayer { Layer = 2 };
        AddChild(_top);
        Input_.UiPressed += OnUi;
        Input_.Scrolled += dir => { if (_menu == null && Game.Alive) Game.ScrollLayout(dir); };
    }

    public override void _PhysicsProcess(double delta)
    {
        Vector2 d = (Paused ? View.Mouse : Input_.Mouse) + View.CameraOrigin - View.SelfPos;
        Btn b = Input_.Take();
        Game.Tick(_menu == null && _console == null ? b : Btn.None, d.Angle());
        if (Game.Link == LinkState.Connecting && (_dialing += (float)delta) > DialTimeout) Leave("NO ANSWER FROM SERVER");
        else if (Game.Link is LinkState.Lost or LinkState.Refused) Leave(Game.LinkError);
    }

    public override void _Process(double delta)
    {
        View.Frozen = Paused;
        Game.Show((float)Engine.GetPhysicsInterpolationFraction());
        if (!Paused) View.Mouse = Input_.Mouse;
        Sounds.Advance((float)delta);
        View.Advance((float)delta);
    }

    void OnUi(string action)
    {
        switch (action)
        {
            case "map": Hud.BigMap = !Hud.BigMap; break;
            case "inventory" or "players":
                if (PanelName == action) CloseMenu();
                else OpenMenu(action);
                break;
            case var a when a.StartsWith("layout_"):
                if (Game.Alive && PanelName is "" or "inventory") Game.SelectLayout(a[^1] - '1');
                break;
            case "console" when OS.IsDebugBuild(): ToggleConsole(); break;
            case "menu":
                if (_console != null) ToggleConsole();
                else if (Hud.BigMap) Hud.BigMap = false;
                else if (_menu != null) CloseMenu();
                else OpenMenu("settings");
                break;
        }
    }

    void ToggleConsole()
    {
        Input_.Clear();
        Input_.Typing = _console == null;
        if (_console == null)
        {
            _console = new CheatConsole(Command);
            _top.AddChild(_console);
            return;
        }
        _console.QueueFree();
        _console = null;
    }

    string Command(string text)
    {
        switch (text.ToLowerInvariant())
        {
            case "/debug":
                ToggleDebug();
                ToggleConsole();
                return "";
            case "/meatballs":
                if (Hosted == null) return "ONLY WORKS IN A GAME YOU HOST";
                if (!Game.Alive) return "NOT NOW";
                foreach (int x in new[] { 130, -130, 0 })
                {
                    if (!Hosted.Summon(Game.Slot, Game.Move.Pos + new System.Numerics.Vector2(x, 0))) continue;
                    ToggleConsole();
                    return "";
                }
                return "NO ROOM FOR IT HERE, OR IT IS DEAD IN THIS WORLD";
            case "/opensesame":
                if (Hosted == null) return "ONLY WORKS IN A GAME YOU HOST";
                if (!Game.Alive) return "NOT NOW";
                switch (Hosted.OpenPortal(Game.Slot))
                {
                    case 1: ToggleConsole(); return "";
                    case 0: return "NO PORTAL IN THIS ROOM";
                    default: return "COULD NOT OPEN IT";
                }
            case "/help": return "/debug  SHOW OR HIDE THE SPAWN LIST\n/meatballs  BRING IT HERE\n/opensesame  OPEN THE PORTAL IN THIS ROOM";
            default: return "UNKNOWN COMMAND. TRY /help";
        }
    }

    public void ToggleDebug()
    {
        if (_debug == null)
        {
            _debug = new DebugHud(Game, Input_, View);
            _ui.AddChild(_debug);
            _ui.MoveChild(_debug, Hud.GetIndex() + 1);
            return;
        }
        _debug.QueueFree();
        _debug = null;
    }

    void Leave(string why)
    {
        SetPhysicsProcess(false);
        Left?.Invoke(why);
    }

    public void CloseMenu()
    {
        if (_menu == null) return;
        Sounds.Play(this, "close");
        _menu.QueueFree();
        _menu = null;
        ShowCursor(false);
    }

    void OpenMenu(string tab)
    {
        if (_menu == null)
        {
            Sounds.Play(this, "open");
            _menu = new GameMenu(Game, CloseMenu, () => Leave(""));
            _ui.AddChild(_menu);
            Input_.Clear();
            ShowCursor(true);
        }
        _menu.Show(tab);
    }

    /// The crosshair stays where the player was aiming while the menu is open, so it needs the real cursor.
    static void ShowCursor(bool on) => Input.MouseMode = on ? Input.MouseModeEnum.Visible : Input.MouseModeEnum.Hidden;

    public override void _ExitTree() => Game?.Close();
}

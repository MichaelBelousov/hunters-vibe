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
    readonly int _port;
    CanvasLayer _ui = null!;
    CanvasLayer _top = null!;
    Control? _panel;
    CheatConsole? _console;
    DebugHud? _debug;
    string _panelName = "";
    float _dialing;

    /// Null if the server's address could not be found.
    public GameClient Game { get; private set; } = null!;
    public ClientInput Input_ { get; } = new();
    public WorldView View { get; private set; } = null!;
    public Hud Hud { get; private set; } = null!;
    public Sounds Sounds { get; private set; } = null!;
    public string PanelName => _panelName;
    public bool Paused => _panelName is "menu" or "controls";
    public bool ConsoleOpen => _console != null;
    public DebugHud? Debug => _debug;
    /// The server, if it runs in this game. Only for cheats.
    public LocalServer? Hosted { get; set; }
    public event Action<string>? Left;

    public ClientNode(string host, int port, string name)
    {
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
        Game = new GameClient(link, _name);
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
        Input_.Scrolled += dir => { if (_panel == null && Game.Alive) Game.ScrollLayout(dir); };
    }

    public override void _PhysicsProcess(double delta)
    {
        Vector2 d = (Paused ? View.Mouse : Input_.Mouse) + View.CameraOrigin - View.SelfPos;
        Btn b = Input_.Take();
        Game.Tick(_panel == null && _console == null ? b : Btn.None, d.Angle());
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
            case "inventory":
                if (_panelName == "inventory") ClosePanel();
                else OpenInventory();
                break;
            case var a when a.StartsWith("layout_"):
                if (Game.Alive && !Paused) Game.SelectLayout(a[^1] - '1');
                break;
            case "console" when OS.IsDebugBuild(): ToggleConsole(); break;
            case "menu":
                if (_console != null) ToggleConsole();
                else if (Hud.BigMap) Hud.BigMap = false;
                else if (_panelName == "controls") OpenMenu();
                else if (_panel != null) ClosePanel();
                else OpenMenu();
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
            case "/help": return "/debug  SHOW OR HIDE THE ITEM SPAWN LIST    /meatballs  BRING IT HERE";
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

    public void ClosePanel()
    {
        if (_panelName == "inventory") Sounds.Play(this, "close");
        _panel?.QueueFree();
        _panel = null;
        _panelName = "";
        ShowCursor(false);
    }

    VBoxContainer Open(string name, float width)
    {
        _panel?.QueueFree();
        var (root, col) = Ui.Panel(width);
        _panel = root;
        _panelName = name;
        _ui.AddChild(root);
        Input_.Clear();
        return col;
    }

    void OpenMenu()
    {
        VBoxContainer c = Open("menu", 150);
        ShowCursor(true);
        c.AddChild(Ui.Label("PAUSED (THE WORLD IS NOT)", Ui.Gold));
        c.AddChild(Ui.Button("RESUME", ClosePanel));
        c.AddChild(Ui.Button("CONTROLS", OpenControls));
        c.AddChild(Volume.Button());
        c.AddChild(Ui.Button("LEAVE", () => Leave("")));
    }

    void OpenControls()
    {
        Open("controls", 0).AddChild(new ControlsPanel(OpenMenu));
        ShowCursor(true);
    }

    /// The crosshair stays where the player was aiming while paused, so the menus need the real cursor.
    static void ShowCursor(bool on) => Input.MouseMode = on ? Input.MouseModeEnum.Visible : Input.MouseModeEnum.Hidden;

    void OpenInventory()
    {
        _panel?.QueueFree();
        Sounds.Play(this, "open");
        _panel = new InventoryPanel(Game);
        _panelName = "inventory";
        ShowCursor(false);
        _ui.AddChild(_panel);
        Input_.Clear();
    }

    public override void _ExitTree() => Game?.Close();
}

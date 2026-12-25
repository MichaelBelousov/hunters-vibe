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
    ENetTransport? _net;

    public GameClient Game { get; private set; } = null!;
    public ClientInput Input_ { get; } = new();
    public WorldView View { get; private set; } = null!;
    public Hud Hud { get; private set; } = null!;
    public string PanelName => _panelName;
    public bool ConsoleOpen => _console != null;
    public DebugHud? Debug => _debug;
    public event Action<string>? Left;

    public ClientNode(string host, int port, string name)
    {
        _host = host;
        _port = port;
        _name = name;
    }

    public ClientNode() : this("127.0.0.1", Protocol.DefaultPort, "HUNTER") { }

    public override void _Ready()
    {
        ClientInput.InstallActions();
        _net = ENetTransport.Dial(_host, _port, out Error err);
        if (_net == null)
        {
            Callable.From(() => Left?.Invoke($"CANNOT DIAL: {err}")).CallDeferred();
            SetPhysicsProcess(false);
            SetProcess(false);
            return;
        }
        Game = new GameClient(_net, _name);
        View = new WorldView(Game);
        Hud = new Hud(Game, View);
        _ui = new CanvasLayer();
        AddChild(Input_);
        AddChild(View);
        AddChild(_ui);
        _ui.AddChild(Hud);
        _top = new CanvasLayer { Layer = 2 };
        AddChild(_top);
        Input_.UiPressed += OnUi;
        Input_.Scrolled += dir => { if (_panel == null && Game.Alive) Game.ScrollLayout(dir); };
    }

    public override void _PhysicsProcess(double delta)
    {
        Vector2 d = Input_.Mouse + View.CameraOrigin - View.SelfPos;
        Btn b = Input_.Take();
        Game.Tick(_panel == null && _console == null ? b : Btn.None, d.Angle());
        if (Game.Link == LinkState.Connecting && (_dialing += (float)delta) > DialTimeout) Leave("NO ANSWER FROM SERVER");
        else if (Game.Link is LinkState.Lost or LinkState.Refused) Leave(Game.LinkError);
    }

    public override void _Process(double delta)
    {
        View.Mouse = Input_.Mouse;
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
            case "console" when OS.IsDebugBuild(): ToggleConsole(); break;
            case "menu":
                if (_console != null) ToggleConsole();
                else if (Hud.BigMap) Hud.BigMap = false;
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
            case "/help": return "/debug  SHOW OR HIDE THE ITEM SPAWN LIST";
            default: return "UNKNOWN COMMAND. TRY /help";
        }
    }

    public void ToggleDebug()
    {
        if (_debug == null)
        {
            _debug = new DebugHud(Game, Input_);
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
        _panel?.QueueFree();
        _panel = null;
        _panelName = "";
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
        c.AddChild(Ui.Label("PAUSED (THE WORLD IS NOT)", Ui.Gold));
        c.AddChild(Ui.Button("RESUME", ClosePanel));
        c.AddChild(Ui.Button("LEAVE", () => Leave("")));
        foreach (string s in new[] { "A/D MOVE   SPACE JUMP", "S+SPACE DROP DOWN", "MOUSE AIM, L/R CLICK: HANDS", "WHEEL: NEXT WEAPON LAYOUT", "1/2 SWAP LEFT/RIGHT HAND", "E USE   H HEAL   F DETONATE", "SHIFT DASH (ONCE FOUND)", "I INVENTORY   M MAP" })
            c.AddChild(Ui.Label(s, Ui.Dim));
    }

    void OpenInventory()
    {
        _panel?.QueueFree();
        _panel = new InventoryPanel(Game);
        _panelName = "inventory";
        _ui.AddChild(_panel);
        Input_.Clear();
    }

    public override void _ExitTree() => _net?.Close();
}

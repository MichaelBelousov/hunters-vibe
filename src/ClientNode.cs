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
    Control? _panel;
    string _panelName = "";
    int _panelStamp;
    float _dialing;
    ENetTransport? _net;

    public GameClient Game { get; private set; } = null!;
    public ClientInput Input_ { get; } = new();
    public WorldView View { get; private set; } = null!;
    public Hud Hud { get; private set; } = null!;
    public string PanelName => _panelName;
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
        Input_.UiPressed += OnUi;
    }

    public override void _PhysicsProcess(double delta)
    {
        Vector2 d = Input_.Mouse + View.CameraOrigin - View.SelfPos;
        Btn b = Input_.Take();
        Game.Tick(_panel == null ? b : Btn.None, d.Angle());
        if (Game.Link == LinkState.Connecting && (_dialing += (float)delta) > DialTimeout) Leave("NO ANSWER FROM SERVER");
        else if (Game.Link is LinkState.Lost or LinkState.Refused) Leave(Game.LinkError);
    }

    public override void _Process(double delta)
    {
        View.Mouse = Input_.Mouse;
        View.Advance((float)delta);
        if (Game.PortalMenu != null && _panelName != "portal") OpenPortal();
        if (Game.PortalMenu == null && _panelName == "portal") ClosePanel();
        if (_panelName == "inventory" && _panelStamp != Stamp()) OpenInventory();
    }

    int Stamp()
    {
        var h = new HashCode();
        h.Add(Game.L);
        h.Add(Game.R);
        h.Add(Game.Hp >= Game.MaxHp);
        foreach (var w in Game.Weapons) h.Add(w);
        foreach (int i in Game.Ingredients) h.Add(i);
        foreach (int i in Game.Modules) h.Add(i);
        return h.ToHashCode();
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
            case "menu":
                if (Hud.BigMap) Hud.BigMap = false;
                else if (_panel != null) ClosePanel();
                else OpenMenu();
                break;
        }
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
        Game.PortalMenu = null;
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
        foreach (string s in new[] { "A/D MOVE   SPACE JUMP", "S+SPACE DROP DOWN", "MOUSE AIM, L/R CLICK: HANDS", "1/2 SWAP LEFT/RIGHT HAND", "E USE   F DETONATE BOMBS", "SHIFT DASH (ONCE FOUND)", "TAB GEAR   M MAP" })
            c.AddChild(Ui.Label(s, Ui.Dim));
    }

    void OpenPortal()
    {
        List<PortalEntry> list = Game.PortalMenu!;
        VBoxContainer c = Open("portal", 250);
        c.AddChild(Ui.Label("PORTAL: CHOOSE A DESTINATION", Ui.Gold));
        if (list.Count == 0) c.AddChild(Ui.Label("NO OTHER PORTALS KNOWN YET", Ui.Dim));
        foreach (PortalEntry p in list.Take(12))
            c.AddChild(Ui.Button($"{(p.Own ? "YOUR WORLD" : p.Owner)}  RING {p.Ring + 1}  TALLY {p.Tally:000}", () =>
            {
                Game.Travel(p.World, p.Room);
                ClosePanel();
            }));
        c.AddChild(Ui.Button("STAY", ClosePanel));
    }

    void OpenInventory()
    {
        VBoxContainer c = Open("inventory", 380);
        _panelStamp = Stamp();
        var cols = new HBoxContainer();
        c.AddChild(cols);
        VBoxContainer arms = new(), craft = new();
        arms.SizeFlagsHorizontal = craft.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        cols.AddChild(arms);
        cols.AddChild(craft);
        arms.AddChild(Ui.Label("ARSENAL (L/R EQUIP, X DROP)", Ui.Gold));
        for (int i = 0; i < Game.Weapons.Count; i++)
        {
            int k = i;
            var (type, level) = Game.Weapons[i];
            WeaponInfo info = WeaponInfo.Of(type);
            var row = new HBoxContainer();
            Label name = Ui.Label(info.Name + (level > 1 ? $" +{level - 1}" : ""), i == Game.L || i == Game.R ? Ui.Ink : Ui.Dim);
            name.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            row.AddChild(name);
            if (info.Hands == 2) row.AddChild(Ui.Button("L+R", () => Game.Equip(k, true), i != Game.L));
            else
            {
                row.AddChild(Ui.Button("L", () => Game.Equip(k, true), i != Game.L));
                row.AddChild(Ui.Button("R", () => Game.Equip(k, false), i != Game.R));
            }
            if (type != WeaponType.Sidearm) row.AddChild(Ui.Button("X", () => Game.Discard(k)));
            arms.AddChild(row);
        }
        craft.AddChild(Ui.Label("FABRICATE", Ui.Gold));
        for (int i = 0; i < Recipe.All.Length; i++)
        {
            int k = i;
            Recipe r = Recipe.All[i];
            bool ok = r.Cost.All(q => Game.Ingredients[(int)q.Item] >= q.Count) && (r.Out != RecipeOut.Heal || Game.Hp < Game.MaxHp);
            craft.AddChild(Ui.Button(r.Name, () => Game.Craft(k), ok));
            craft.AddChild(Ui.Label(" " + string.Join(" ", r.Cost.Select(q => $"{q.Count} {q.Item}")).ToUpperInvariant(), Ui.Dim));
        }
        string mods = string.Join("  ", Enumerable.Range(0, Game.Modules.Length).Where(i => Game.Modules[i] > 0).Select(i => $"{(Module)i} x{Game.Modules[i]}"));
        c.AddChild(Ui.Label(mods.Length > 0 ? mods.ToUpperInvariant() : "NO MODULES INSTALLED", Ui.Dim));
    }

    public override void _ExitTree() => _net?.Close();
}

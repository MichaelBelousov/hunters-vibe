using Bounty.Core.Net;
using Godot;

namespace Bounty;

/// Entry point. Arguments after "--": --server | --host | --join HOST[:PORT], with --port N, --name X, --seed N.
public partial class Main : Node
{
    ServerNode? _server;
    ClientNode? _client;
    Control? _menu;
    string _name = "HUNTER", _address = "127.0.0.1";

    public ClientNode? Client => _client;
    public ServerNode? Server => _server;

    public override void _Ready()
    {
        string[] args = OS.GetCmdlineUserArgs();
        string? Arg(string key)
        {
            int i = Array.IndexOf(args, key);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        int port = int.TryParse(Arg("--port"), out int p) ? p : Wire.DefaultPort;
        ulong seed = ulong.TryParse(Arg("--seed"), out ulong s) ? s : (ulong)System.Random.Shared.NextInt64();
        _name = Arg("--name") ?? _name;

        if (!args.Contains("--shots"))
        {
            Controls.File = "user://controls.cfg";
            Volume.File = "user://sound.cfg";
        }
        Volume.Install();
        if (args.Contains("--server"))
        {
            if (!StartServer(port, seed, out string error))
            {
                GD.PrintErr(error);
                GetTree().Quit(1);
                return;
            }
            _server!.LogToConsole = true;
            GD.Print($"Bounty Hunters server on port {port}, seed {seed}");
        }
        else if (args.Contains("--shots")) AddChild(new Shots());
        else if (args.Contains("--host")) Host(port, seed);
        else if (Arg("--join") is { } to) Join(to, port);
        else ShowMenu("");
    }

    bool StartServer(int port, ulong seed, out string error)
    {
        _server = new ServerNode { Name = "Server" };
        AddChild(_server);
        if (_server.Start(port, new ServerConfig { Seed = seed, Cheats = OS.IsDebugBuild(), Scores = ProjectSettings.GlobalizePath("user://players.db") }, out string why))
        {
            error = "";
            return true;
        }
        error = $"CANNOT LISTEN ON PORT {port}: {why}";
        _server.QueueFree();
        _server = null;
        return false;
    }

    public void Host(int port, ulong seed)
    {
        if (StartServer(port, seed, out string error)) Join("127.0.0.1", port);
        else ShowMenu(error);
    }

    public void Join(string address, int port)
    {
        int colon = address.LastIndexOf(':');
        if (colon > 0 && address.IndexOf(':') == colon && int.TryParse(address[(colon + 1)..], out int p)) (address, port) = (address[..colon], p);
        _menu?.QueueFree();
        _menu = null;
        Input.MouseMode = Input.MouseModeEnum.Hidden;
        _client = new ClientNode(address, port, _name, Identity.Load()) { Name = "Client", Hosted = _server?.Game };
        _client.Left += why => Callable.From(() => Return(why)).CallDeferred();
        AddChild(_client);
    }

    void Return(string why)
    {
        _client?.QueueFree();
        _client = null;
        _server?.QueueFree();
        _server = null;
        ShowMenu(why);
    }

    void ShowMenu(string message)
    {
        if (_menu != null) return;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        var (root, col) = Ui.Panel(210);
        _menu = root;
        AddChild(root);
        col.AddChild(Ui.Label("BOUNTY HUNTERS", Ui.Gold, HorizontalAlignment.Center));
        col.AddChild(Ui.Label("REACH YOUR CORE FIRST", Ui.Dim, HorizontalAlignment.Center));
        if (message.Length > 0) col.AddChild(Ui.Label(message, Ui.Bad, HorizontalAlignment.Center));
        var name = new LineEdit { Name = "PlayerName", Text = _name, MaxLength = 12, PlaceholderText = "NAME" };
        var address = new LineEdit { Name = "Address", Text = _address, PlaceholderText = "SERVER IP[:PORT]" };
        void Remember()
        {
            _name = name.Text;
            _address = address.Text.Trim();
        }
        col.AddChild(name);
        col.AddChild(Ui.Button($"HOST AND PLAY (PORT {Wire.DefaultPort})", () => { Remember(); Host(Wire.DefaultPort, (ulong)System.Random.Shared.NextInt64()); }));
        col.AddChild(address);
        col.AddChild(Ui.Button("JOIN SERVER", () => { Remember(); Join(_address, Wire.DefaultPort); }));
        col.AddChild(Volume.Button());
        col.AddChild(Ui.Button("QUIT", () => GetTree().Quit()));
    }
}

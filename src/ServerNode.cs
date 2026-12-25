using System.Net.Sockets;
using Bounty.Core.Net;
using Godot;

namespace Bounty;

/// Hosts a server inside the game. Its rules and netcode are native code from server/; this only gives it a socket and a clock.
public partial class ServerNode : Node
{
    UdpHost? _host;

    public LocalServer? Game => _host?.Server;
    public bool LogToConsole { get; set; }

    public bool Start(int port, ServerConfig cfg, out string error)
    {
        error = "";
        try
        {
            _host = new UdpHost(port, cfg);
        }
        catch (SocketException e)
        {
            error = e.SocketErrorCode.ToString();
        }
        return _host != null;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_host == null) return;
        _host.Tick();
        foreach (string line in _host.Server.TakeLog())
            if (LogToConsole) GD.Print(line);
    }

    public override void _ExitTree()
    {
        _host?.Dispose();
        _host = null;
    }
}

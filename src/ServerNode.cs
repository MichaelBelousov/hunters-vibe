using Bounty.Core.Net;
using Godot;

namespace Bounty;

public partial class ServerNode : Node
{
    ENetTransport? _net;
    public GameServer? Game { get; private set; }

    public Error Start(int port, ServerConfig cfg)
    {
        _net = ENetTransport.Listen(port, cfg.MaxPlayers, out Error err);
        if (_net == null) return err;
        Game = new GameServer(_net, cfg);
        return Error.Ok;
    }

    public override void _PhysicsProcess(double delta) => Game?.Tick();
    public override void _ExitTree() => _net?.Close();
}

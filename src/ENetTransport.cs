using Bounty.Core.Net;
using Godot;

namespace Bounty;

/// Any Godot MultiplayerPeer would fit behind ITransport; ENet covers direct IP connections.
public sealed class ENetTransport : ITransport
{
    /// ENet reads a slow frame as congestion and then drops unreliable packets for seconds. Zero deceleration turns that off.
    const int ThrottleMs = 1000, ThrottleMax = 32;
    readonly ENetMultiplayerPeer _peer = new();
    readonly Queue<NetEvent> _events = new();
    readonly HashSet<int> _live = new();
    bool _closed;

    ENetTransport()
    {
        _peer.PeerConnected += id =>
        {
            _live.Add((int)id);
            _peer.GetPeer((int)id).ThrottleConfigure(ThrottleMs, ThrottleMax, 0);
            _events.Enqueue(new NetEvent(NetEventKind.Connected, (int)id, Array.Empty<byte>()));
        };
        _peer.PeerDisconnected += id => { _live.Remove((int)id); _events.Enqueue(new NetEvent(NetEventKind.Disconnected, (int)id, Array.Empty<byte>())); };
    }

    public static ENetTransport? Listen(int port, int maxPlayers, out Error error)
    {
        var t = new ENetTransport();
        error = t._peer.CreateServer(port, maxPlayers);
        return error == Error.Ok ? t : null;
    }

    public static ENetTransport? Dial(string host, int port, out Error error)
    {
        var t = new ENetTransport();
        error = t._peer.CreateClient(host, port);
        return error == Error.Ok ? t : null;
    }

    public void Poll()
    {
        if (_closed) return;
        _peer.Poll();
        if (_peer.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Disconnected)
        {
            _closed = true;
            _events.Enqueue(new NetEvent(NetEventKind.Disconnected, LegacyProtocol.ServerPeer, Array.Empty<byte>()));
            return;
        }
        for (int i = _peer.GetAvailablePacketCount(); i > 0; i--)
        {
            int from = _peer.GetPacketPeer();
            _events.Enqueue(new NetEvent(NetEventKind.Data, from, _peer.GetPacket()));
        }
    }

    public bool TryNext(out NetEvent e) => _events.TryDequeue(out e);

    public void Send(int peer, byte[] data, bool reliable)
    {
        if (_closed || !_live.Contains(peer)) return;
        _peer.SetTargetPeer(peer);
        _peer.TransferMode = reliable ? MultiplayerPeer.TransferModeEnum.Reliable : MultiplayerPeer.TransferModeEnum.Unreliable;
        _peer.PutPacket(data);
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _peer.Close();
    }
}

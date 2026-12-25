namespace Bounty.Core.Net;

/// In-memory network with adjustable latency and loss. Time advances on the server's Poll.
public sealed class LoopbackNetwork
{
    sealed class End : ITransport
    {
        readonly LoopbackNetwork _net;
        readonly int _self;
        public readonly List<(int Due, NetEvent Ev)> Inbox = new();

        public End(LoopbackNetwork net, int self) { _net = net; _self = self; }

        public void Poll() { if (_self == LegacyProtocol.ServerPeer) _net._now++; }

        public bool TryNext(out NetEvent e)
        {
            for (int i = 0; i < Inbox.Count; i++)
            {
                if (Inbox[i].Due > _net._now) continue;
                e = Inbox[i].Ev;
                Inbox.RemoveAt(i);
                return true;
            }
            e = default;
            return false;
        }

        public void Send(int peer, byte[] data, bool reliable)
        {
            if (!reliable && _net._rng.Chance(_net.Loss)) return;
            _net.Deliver(peer, new NetEvent(NetEventKind.Data, _self, data));
        }

        public void Close()
        {
            if (_self == LegacyProtocol.ServerPeer) return;
            _net.Deliver(LegacyProtocol.ServerPeer, new NetEvent(NetEventKind.Disconnected, _self, Array.Empty<byte>()));
            _net._ends.Remove(_self);
        }
    }

    readonly Dictionary<int, End> _ends = new();
    readonly Rng _rng = new(7);
    int _now, _nextPeer = 2;
    public int Latency;
    public float Loss;

    public ITransport Server { get; }

    public LoopbackNetwork()
    {
        var s = new End(this, LegacyProtocol.ServerPeer);
        _ends[LegacyProtocol.ServerPeer] = s;
        Server = s;
    }

    public ITransport Connect()
    {
        int id = _nextPeer++;
        var c = new End(this, id);
        _ends[id] = c;
        Deliver(LegacyProtocol.ServerPeer, new NetEvent(NetEventKind.Connected, id, Array.Empty<byte>()));
        Deliver(id, new NetEvent(NetEventKind.Connected, LegacyProtocol.ServerPeer, Array.Empty<byte>()));
        return c;
    }

    void Deliver(int to, NetEvent e)
    {
        if (_ends.TryGetValue(to, out End? end)) end.Inbox.Add((_now + Latency, e));
    }
}

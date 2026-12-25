using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Bounty.Core.Net;

/// Puts a LocalServer on a UDP port. Listens to IPv4 and, where the system has it, IPv6.
public sealed class UdpHost : IDisposable
{
    /// Per tick. The first bounds what a flood can cost, the second is more than a server ever has to say.
    const int MaxPacketsIn = 4096, MaxPacketsOut = 1 << 20;

    readonly Socket _socket;
    readonly SocketAddress _from, _to;
    readonly byte[] _buffer = new byte[2048];

    public LocalServer Server { get; }

    /// Throws SocketException if the port is taken.
    public UdpHost(int port, ServerConfig cfg)
    {
        AddressFamily family = Socket.OSSupportsIPv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
        _socket = new Socket(family, SocketType.Dgram, ProtocolType.Udp) { Blocking = false, ReceiveBufferSize = 1 << 19, SendBufferSize = 1 << 19 };
        if (family == AddressFamily.InterNetworkV6) _socket.DualMode = true;
        (_from, _to) = (new SocketAddress(family), new SocketAddress(family));
        try
        {
            _socket.Bind(new IPEndPoint(family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, port));
            Server = new LocalServer(cfg);
        }
        catch
        {
            _socket.Dispose();
            throw;
        }
    }

    public void Tick()
    {
        for (int i = 0; i < MaxPacketsIn && _socket.Available > 0; i++)
        {
            try
            {
                int n = _socket.ReceiveFrom(_buffer, SocketFlags.None, _from);
                Server.Receive(Read(_from), _buffer.AsSpan(0, n));
            }
            // An error here is about some earlier packet that did not get through.
            catch (SocketException) { }
        }
        Server.Tick();
        for (int i = 0; i < MaxPacketsOut && Server.TryTake(out Peer to, out ArraySegment<byte> data); i++)
        {
            Write(to, _to);
            try
            {
                _socket.SendTo(data, SocketFlags.None, _to);
            }
            catch (SocketException) { }
        }
    }

    // Both kinds of address start with the family and the port. IPv4 goes on with 4 bytes of address, IPv6 with 4 of flow and 16 of address.

    static Peer Read(SocketAddress a)
    {
        ReadOnlySpan<byte> raw = a.Buffer.Span;
        var p = new Peer { Port = BinaryPrimitives.ReadUInt16BigEndian(raw[2..]) };
        if (a.Family == AddressFamily.InterNetworkV6) raw.Slice(8, 16).CopyTo(p.Ip);
        else raw.Slice(4, 4).CopyTo(p.Ip);
        return p;
    }

    static void Write(Peer p, SocketAddress a)
    {
        Span<byte> raw = a.Buffer.Span;
        BinaryPrimitives.WriteUInt16BigEndian(raw[2..], p.Port);
        if (a.Family == AddressFamily.InterNetworkV6) p.Ip.CopyTo(raw[8..]);
        else p.Ip[..4].CopyTo(raw[4..]);
    }

    public void Dispose()
    {
        _socket.Dispose();
        Server.Dispose();
    }
}

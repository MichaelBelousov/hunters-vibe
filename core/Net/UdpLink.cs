using System.Net;
using System.Net.Sockets;

namespace Bounty.Core.Net;

public sealed class UdpLink : ILink
{
    readonly Socket _socket;
    readonly byte[] _buffer = new byte[2048];

    /// Throws SocketException if the host cannot be found.
    public UdpLink(string host, int port)
    {
        IPAddress ip = IPAddress.TryParse(host, out IPAddress? literal) ? literal : Dns.GetHostAddresses(host).First();
        _socket = new Socket(ip.AddressFamily, SocketType.Dgram, ProtocolType.Udp) { Blocking = false, ReceiveBufferSize = 1 << 19 };
        _socket.Connect(ip, port);
    }

    public void Send(ReadOnlySpan<byte> data)
    {
        try
        {
            _socket.Send(data);
        }
        catch (SocketException) { }
    }

    public bool TryReceive(out ArraySegment<byte> data)
    {
        data = default;
        // An error only says that an earlier packet did not get through.
        for (int i = 0; i < 16; i++)
        {
            int n = _socket.Receive(_buffer, SocketFlags.None, out SocketError error);
            if (error == SocketError.WouldBlock) return false;
            if (error != SocketError.Success) continue;
            data = new ArraySegment<byte>(_buffer, 0, n);
            return true;
        }
        return false;
    }

    public void Close() => _socket.Dispose();
}

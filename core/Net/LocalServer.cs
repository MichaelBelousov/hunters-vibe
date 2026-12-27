using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Bounty.Core.Native;

namespace Bounty.Core.Net;

public sealed record ServerConfig
{
    public ulong Seed { get; init; } = 1;
    public int MaxPlayers { get; init; } = 16;
    public float RespawnSeconds { get; init; } = 3;
    public float RoundResetSeconds { get; init; } = 25;
    /// How long nobody new gets into the world of someone who just started.
    public float GraceSeconds { get; init; } = 60;
    /// Where to keep everyone's lifetime kills and deaths, if at all.
    public string? Scores { get; init; }
    /// Lets every client conjure items. Only for debugging and tests.
    public bool Cheats { get; init; }
}

/// Where a datagram comes from or goes to.
[StructLayout(LayoutKind.Sequential)]
public unsafe struct Peer : IEquatable<Peer>
{
    fixed byte _ip[16];
    public ushort Port;

    /// The address as IPv6, 16 bytes.
    public Span<byte> Ip => MemoryMarshal.CreateSpan(ref _ip[0], 16);
    public readonly bool Equals(Peer o) => Port == o.Port && MemoryMarshal.CreateReadOnlySpan(ref System.Runtime.CompilerServices.Unsafe.AsRef(in _ip[0]), 16).SequenceEqual(o.Ip);
    public override readonly bool Equals(object? o) => o is Peer p && Equals(p);
    public override readonly int GetHashCode() => Port;
}

/// The Zig server from server/, inside this process. Whoever owns it moves the packets and calls Tick 60 times a second.
public sealed unsafe partial class LocalServer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Config
    {
        public ulong Seed;
        public uint Capacity, RespawnTicks, ResetTicks, GraceTicks;
        public bool Cheats;
    }

    [DllImport(SimLib.Lib)] static extern ulong bh_server_layout();
    [DllImport(SimLib.Lib)] static extern nint bh_server_create(Config* cfg, byte* entropy, byte* scores);
    [DllImport(SimLib.Lib)] static extern void bh_server_destroy(nint server);
    [DllImport(SimLib.Lib)] static extern void bh_server_receive(nint server, Peer* from, byte* data, uint length);
    [DllImport(SimLib.Lib)] static extern void bh_server_tick(nint server);
    [DllImport(SimLib.Lib)] static extern uint bh_server_next(nint server, Peer* to, byte* data);
    [DllImport(SimLib.Lib)] static extern uint bh_server_online(nint server);
    [DllImport(SimLib.Lib)] static extern uint bh_server_log(nint server, byte* text, uint capacity);

    nint _server;
    readonly byte[] _packet = new byte[Wire.MaxPacket];

    public LocalServer(ServerConfig cfg)
    {
        SimLib.Load();
        ulong mine = Wire.Version | (ulong)(uint)sizeof(PlayerInfo) << 16 | (ulong)(uint)sizeof(ExitInfo) << 32 | (ulong)(uint)sizeof(Config) << 48;
        if (bh_server_layout() != mine) throw new InvalidOperationException($"{SimLib.Lib} has server layout {bh_server_layout():x}, expected {mine:x}: rebuild server/");
        var c = new Config
        {
            Seed = cfg.Seed, Capacity = (uint)cfg.MaxPlayers, Cheats = cfg.Cheats,
            RespawnTicks = (uint)(cfg.RespawnSeconds * 60), ResetTicks = (uint)(cfg.RoundResetSeconds * 60), GraceTicks = (uint)(cfg.GraceSeconds * 60),
        };
        byte[]? scores = cfg.Scores == null ? null : Encoding.UTF8.GetBytes(cfg.Scores + '\0');
        fixed (byte* entropy = RandomNumberGenerator.GetBytes(32), path = scores) _server = bh_server_create(&c, entropy, path);
        if (_server == 0) throw new OutOfMemoryException();
    }

    nint Server => _server != 0 ? _server : throw new ObjectDisposedException(nameof(LocalServer));

    public int Online => (int)bh_server_online(Server);
    public void Tick() => bh_server_tick(Server);

    public void Receive(Peer from, ReadOnlySpan<byte> data)
    {
        fixed (byte* d = data) bh_server_receive(Server, &from, d, (uint)data.Length);
    }

    /// The next packet to send, valid until the next call.
    public bool TryTake(out Peer to, out ArraySegment<byte> data)
    {
        Peer peer;
        uint n;
        fixed (byte* d = _packet) n = bh_server_next(Server, &peer, d);
        to = peer;
        data = new ArraySegment<byte>(_packet, 0, (int)n);
        return n > 0;
    }

    /// Lines logged since the last call.
    public string[] TakeLog()
    {
        byte* text = stackalloc byte[4096];
        int n = (int)bh_server_log(Server, text, 4096);
        return Encoding.ASCII.GetString(text, n).Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    public void Dispose()
    {
        if (_server != 0) bh_server_destroy(_server);
        _server = 0;
    }
}

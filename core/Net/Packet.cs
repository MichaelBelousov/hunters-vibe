using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Bounty.Core.Net;

public sealed class PacketWriter
{
    byte[] _b = new byte[512];
    int _n;

    Span<byte> Take(int n)
    {
        if (_n + n > _b.Length) Array.Resize(ref _b, Math.Max(_b.Length * 2, _n + n));
        var s = _b.AsSpan(_n, n);
        _n += n;
        return s;
    }

    public PacketWriter(Op op) => U8((byte)op);
    public PacketWriter(Ask op) => U8((byte)op);
    public PacketWriter U8(int v) { Take(1)[0] = (byte)v; return this; }
    public PacketWriter Bool(bool v) => U8(v ? 1 : 0);
    public PacketWriter U16(int v) { BinaryPrimitives.WriteUInt16LittleEndian(Take(2), (ushort)v); return this; }
    public PacketWriter I16(int v) { BinaryPrimitives.WriteInt16LittleEndian(Take(2), (short)Math.Clamp(v, short.MinValue, short.MaxValue)); return this; }
    public PacketWriter I32(int v) { BinaryPrimitives.WriteInt32LittleEndian(Take(4), v); return this; }
    public PacketWriter U32(uint v) { BinaryPrimitives.WriteUInt32LittleEndian(Take(4), v); return this; }
    public PacketWriter F32(float v) { BinaryPrimitives.WriteSingleLittleEndian(Take(4), v); return this; }
    public PacketWriter V2(Vector2 v) => F32(v.X).F32(v.Y);
    public PacketWriter Fix(Vector2 v) => I16((int)MathF.Round(v.X * 16)).I16((int)MathF.Round(v.Y * 16));

    public PacketWriter Str(string s)
    {
        int n = Encoding.UTF8.GetByteCount(s);
        U16(n);
        Encoding.UTF8.GetBytes(s, Take(n));
        return this;
    }

    public byte[] Done() => _b.AsSpan(0, _n).ToArray();
}

/// Throws PacketException on truncated input so a malformed packet can be dropped as a unit.
public sealed class PacketReader
{
    readonly byte[] _b;
    int _p;

    public PacketReader(byte[] b) => _b = b;
    public int Left => _b.Length - _p;

    ReadOnlySpan<byte> Take(int n)
    {
        if (n < 0 || n > Left) throw new PacketException();
        var s = _b.AsSpan(_p, n);
        _p += n;
        return s;
    }

    public byte U8() => Take(1)[0];
    public bool Bool() => U8() != 0;
    public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    public short I16() => BinaryPrimitives.ReadInt16LittleEndian(Take(2));
    public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
    public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public float F32() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
    public Vector2 V2() => new(F32(), F32());
    public Vector2 Fix() => new(I16() / 16f, I16() / 16f);
    public string Str() => Encoding.UTF8.GetString(Take(U16()));
}

public sealed class PacketException : Exception { }

public enum Op : byte { Welcome, Refused, Room, Tiles, Snap, Inventory, Map, Marker, Roster, Toast, Victory, Died, NewRun }
public enum Ask : byte { Hello, Input, Move, Craft, Discard, Use, Layout, Scroll, Spawn }

public enum NetEventKind { Connected, Disconnected, Data }
public readonly record struct NetEvent(NetEventKind Kind, int Peer, byte[] Data);

public interface ITransport
{
    void Poll();
    bool TryNext(out NetEvent e);
    void Send(int peer, byte[] data, bool reliable);
    void Close();
}

public static class Protocol
{
    public const int Version = 11;
    public const int DefaultPort = 27015;
    public const int ServerPeer = 1;
    public const int InputRedundancy = 4;
}

using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Bounty.Core.Net;

/// Layouts and numbers here must match server/src/protocol.zig.
public static class Wire
{
    public const int Version = 19;
    public const int DefaultPort = 27015;
    public const int MaxPacket = 1200;
    public const int HelloSize = 48;
    /// What a client proves who it is with, or zeros.
    public const int TokenSize = 16;
    public const int MaxName = 12;
    public const int MaxCommands = 8;
    public const int CommandSize = 6;
    /// Inputs sent again with each new one, so that losing a packet or two costs nothing.
    public const int InputRedundancy = 4;

    public enum Ask : byte { Hello, Input, Command, Leave }
    public enum Tell : byte { Challenge, Welcome, Refused, State, Stream }
    public enum Message : byte { NewRun, Room, Tiles, Bag, Map, Marker, Roster, Text, Notice, Claimed, Died, Victory, Radar }
    public enum Command : byte { Move, Use, SelectLayout, ScrollLayout, Craft, Discard, Conjure, Hatch }
}

/// Datagrams to and from one server. Any of them may be lost, repeated or late.
public interface ILink
{
    void Send(ReadOnlySpan<byte> data);
    /// Returns false once nothing is waiting. The data is valid until the next call.
    bool TryReceive(out ArraySegment<byte> data);
    void Close();
}

/// Writes little endian fields into a buffer the caller made large enough.
public ref struct WireWriter
{
    readonly Span<byte> _b;
    int _n;

    public WireWriter(Span<byte> buffer) => _b = buffer;
    public readonly ReadOnlySpan<byte> Written => _b[.._n];

    public void U8(int v) => _b[_n++] = (byte)v;

    public void U16(int v)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(_b[_n..], (ushort)v);
        _n += 2;
    }

    public void U32(uint v)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(_b[_n..], v);
        _n += 4;
    }

    public void U64(ulong v)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(_b[_n..], v);
        _n += 8;
    }

    public void Text(string s)
    {
        U8(s.Length);
        _n += Encoding.ASCII.GetBytes(s, _b[_n..]);
    }
}

public sealed class WireException : Exception { }

/// Throws WireException on truncated input, so a malformed packet can be dropped as a unit.
public ref struct WireReader
{
    ReadOnlySpan<byte> _b;

    public WireReader(ReadOnlySpan<byte> data) => _b = data;

    public ReadOnlySpan<byte> Rest => _b;

    ReadOnlySpan<byte> Take(int n)
    {
        if (n > _b.Length) throw new WireException();
        ReadOnlySpan<byte> s = _b[..n];
        _b = _b[n..];
        return s;
    }

    public byte U8() => Take(1)[0];
    public sbyte I8() => (sbyte)U8();
    public bool Bool() => U8() != 0;
    public ushort U16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    public short I16() => BinaryPrimitives.ReadInt16LittleEndian(Take(2));
    public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public ulong U64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
    public float F32() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
    public float Fraction() => U8() / 255f;
    public Vector2 V2() => new(F32(), F32());
    public Vector2 Spot() => new(I16() / 16f, I16() / 16f);
    public string Text() => Encoding.ASCII.GetString(Take(U8()));
}

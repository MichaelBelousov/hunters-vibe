using System.Buffers.Binary;

namespace Bounty.Core.Net;

/// Puts the pieces of the server's reliable stream back in order and cuts it into messages.
sealed class StreamReceiver
{
    /// Pieces kept that came before something still missing. More than the server has under way at once.
    const int MaxAhead = 64;

    readonly List<(uint At, byte[] Data)> _ahead = new();
    byte[] _buffer = new byte[1 << 16];
    int _start, _end;

    /// Position up to which everything has arrived. Wraps around.
    public uint Have { get; private set; }

    public void Add(uint at, ReadOnlySpan<byte> data)
    {
        if (!Append(at, data))
        {
            if ((int)(at - Have) > 0 && _ahead.Count < MaxAhead && !_ahead.Exists(a => a.At == at)) _ahead.Add((at, data.ToArray()));
            return;
        }
        for (int i = 0; i < MaxAhead; i++)
        {
            int next = _ahead.FindIndex(a => (int)(a.At - Have) <= 0);
            if (next < 0) break;
            var (from, piece) = _ahead[next];
            _ahead.RemoveAt(next);
            Append(from, piece);
        }
    }

    /// Returns false if the piece adds nothing yet, or nothing new.
    bool Append(uint at, ReadOnlySpan<byte> data)
    {
        int skip = (int)(Have - at);
        if (skip < 0 || skip >= data.Length) return false;
        data = data[skip..];
        if (_end + data.Length > _buffer.Length)
        {
            _buffer.AsSpan(_start, _end - _start).CopyTo(_buffer);
            (_start, _end) = (0, _end - _start);
            if (_end + data.Length > _buffer.Length) Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _end + data.Length));
        }
        data.CopyTo(_buffer.AsSpan(_end));
        _end += data.Length;
        Have += (uint)data.Length;
        return true;
    }

    /// The next complete message, valid until more is added.
    public bool TryRead(out ReadOnlySpan<byte> message)
    {
        message = default;
        if (_end - _start < 2) return false;
        int length = BinaryPrimitives.ReadUInt16LittleEndian(_buffer.AsSpan(_start));
        if (_end - _start - 2 < length) return false;
        message = _buffer.AsSpan(_start + 2, length);
        _start += length + 2;
        return true;
    }
}

using System.Runtime.InteropServices;

namespace Konstrui.Scene;

/// <summary>
/// An append-only list kept in fixed-size chunks, so growing never copies what is already there.
/// A plain List doubles and copies, which briefly needs three times the data at the end of a big
/// export; this needs the data plus one chunk, then one exact copy in <see cref="ToArray"/>.
/// </summary>
internal sealed class GrowBuffer<T> where T : struct
{
    private readonly int _chunk;
    private readonly List<T[]> _chunks = new();
    private int _inLast;

    public GrowBuffer(int chunkLength = 1 << 16)
    {
        if (chunkLength < 1) throw new ArgumentOutOfRangeException(nameof(chunkLength));
        _chunk = chunkLength;
    }

    public long Count { get; private set; }

    public void Add(T item)
    {
        if (_chunks.Count == 0 || _inLast == _chunk)
        {
            _chunks.Add(new T[_chunk]);
            _inLast = 0;
        }
        _chunks[^1][_inLast++] = item;
        Count++;
    }

    public T this[long index]
    {
        get
        {
            if ((ulong)index >= (ulong)Count) throw new ArgumentOutOfRangeException(nameof(index));
            return _chunks[(int)(index / _chunk)][index % _chunk];
        }
    }

    public T[] ToArray()
    {
        if (Count > Array.MaxLength) throw new InvalidOperationException("Too many items for one array.");
        var a = new T[Count];
        long at = 0;
        foreach (var c in _chunks)
        {
            var n = (int)Math.Min(_chunk, Count - at);
            Array.Copy(c, 0, a, at, n);
            at += n;
        }
        return a;
    }

    public void Clear()
    {
        _chunks.Clear();
        _inLast = 0;
        Count = 0;
    }

    /// <summary>Bytes held, chunks included.</summary>
    public long CapacityBytes => (long)_chunks.Count * _chunk * Marshal.SizeOf<T>();
}

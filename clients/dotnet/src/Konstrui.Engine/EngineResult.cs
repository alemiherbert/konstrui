using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Konstrui.Engine;

/// <summary>
/// A successful answer, holding the result's JSON exactly as the engine wrote it. Small answers
/// borrow their bytes from a shared pool, so dispose the result when done with it.
/// </summary>
public sealed class EngineResult : IDisposable
{
    private byte[]? _buffer;
    private readonly int _start;
    private readonly int _length;

    internal EngineResult(byte[] buffer, int start, int length, EngineStats? stats)
    {
        _buffer = buffer;
        _start = start;
        _length = length;
        Stats = stats;
    }

    /// <summary>The <c>result</c> value's raw UTF-8 JSON.</summary>
    public ReadOnlyMemory<byte> Json => new(_buffer ?? throw new ObjectDisposedException(nameof(EngineResult)), _start, _length);

    /// <summary>What the engine measured for this request.</summary>
    public EngineStats? Stats { get; }

    /// <summary>Reads the result into a type.</summary>
    public T Deserialize<T>(JsonTypeInfo<T> type) => JsonSerializer.Deserialize(Json.Span, type)!;

    /// <summary>Parses the result into a document (which the caller disposes).</summary>
    public JsonDocument Parse() => JsonDocument.Parse(Json);

    public override string ToString() => System.Text.Encoding.UTF8.GetString(Json.Span);

    public void Dispose()
    {
        var b = Interlocked.Exchange(ref _buffer, null);
        if (b != null) FrameBuffers.Return(b);
    }
}

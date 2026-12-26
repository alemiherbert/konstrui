using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace Konstrui.Engine;

/// <summary>Frames and envelopes of protocol konstrui.engine, version 1 (see host/PROTOCOL.md).</summary>
internal static class Protocol
{
    public const string Name = "konstrui.engine";
    public const int Version = 1;

    private static readonly JsonWriterOptions WriterOptions = new() { SkipValidation = true, Indented = false };

    /// <summary>
    /// Writes <c>[length][{"v":1,"id":..,"method":..,"params":{"input":..,"options":..}}]</c> into
    /// <paramref name="buffer"/>, leaving four bytes at the front for the length.
    /// </summary>
    public static void WriteRequest(ArrayBufferWriter<byte> buffer, ulong id, string method, Action<Utf8JsonWriter>? writeInput, AnalysisOptions? options, Action<Utf8JsonWriter>? writeParams = null)
    {
        buffer.ResetWrittenCount();
        buffer.GetSpan(4)[..4].Clear();
        buffer.Advance(4);
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteNumber("v", Version);
            w.WriteNumber("id", id);
            w.WriteString("method", method);
            if (writeParams != null)
            {
                w.WritePropertyName("params");
                writeParams(w);
            }
            else if (writeInput != null)
            {
                w.WriteStartObject("params");
                w.WritePropertyName("input");
                writeInput(w);
                if (options is { } o && (o.MaxIter != null || o.Tolerance != null || o.NumModes != null || o.NIncrements != null))
                {
                    w.WriteStartObject("options");
                    if (options.MaxIter is int mi) w.WriteNumber("maxIter", mi);
                    if (options.Tolerance is double t) w.WriteNumber("tolerance", t);
                    if (options.NumModes is int nm) w.WriteNumber("numModes", nm);
                    if (options.NIncrements is int ni) w.WriteNumber("nIncrements", ni);
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
    }

    /// <summary>Fills in the length prefix of a frame written by <see cref="WriteRequest"/>.</summary>
    public static ReadOnlyMemory<byte> Finish(ArrayBufferWriter<byte> buffer)
    {
        var all = buffer.WrittenMemory;
        var body = all.Length - 4;
        // The span is ours: ArrayBufferWriter exposes it read-only, so patch through GetSpan's array.
        System.Runtime.InteropServices.MemoryMarshal.AsMemory(all).Span[..4].Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(System.Runtime.InteropServices.MemoryMarshal.AsMemory(all).Span, (uint)body);
        return all;
    }

    /// <summary>The parts of a response envelope, with the result left as a byte range.</summary>
    public struct Envelope
    {
        public int V;
        public ulong? Id;
        public bool? Ok;
        public int ResultStart;
        public int ResultLength;
        public string? ErrorCode;
        public string? ErrorMessage;
        public JsonElement? ErrorDetails;
        public EngineStats? Stats;
    }

    /// <summary>
    /// Reads a response envelope without building a document for the result: the result is only
    /// located, so a large result costs one pass here and one when the caller reads it.
    /// </summary>
    public static Envelope ReadEnvelope(ReadOnlySpan<byte> body)
    {
        var e = new Envelope { ResultStart = -1 };
        var r = new Utf8JsonReader(body, new JsonReaderOptions { MaxDepth = 4096 });
        if (!r.Read() || r.TokenType != JsonTokenType.StartObject) throw new JsonException("The response is not a JSON object.");
        while (r.Read() && r.TokenType == JsonTokenType.PropertyName)
        {
            if (r.ValueTextEquals("v")) { r.Read(); e.V = r.GetInt32(); }
            else if (r.ValueTextEquals("id")) { r.Read(); e.Id = r.TokenType == JsonTokenType.Null ? null : r.GetUInt64(); }
            else if (r.ValueTextEquals("ok")) { r.Read(); e.Ok = r.GetBoolean(); }
            else if (r.ValueTextEquals("result"))
            {
                r.Read();
                e.ResultStart = (int)r.TokenStartIndex;
                r.Skip();
                e.ResultLength = (int)r.BytesConsumed - e.ResultStart;
            }
            else if (r.ValueTextEquals("stats"))
            {
                r.Read();
                e.Stats = JsonSerializer.Deserialize(ref r, EngineJson.Default.EngineStats);
            }
            else if (r.ValueTextEquals("error"))
            {
                r.Read();
                using var doc = JsonDocument.ParseValue(ref r);
                var root = doc.RootElement;
                e.ErrorCode = root.TryGetProperty("code", out var c) ? c.GetString() : null;
                e.ErrorMessage = root.TryGetProperty("message", out var m) ? m.GetString() : null;
                if (root.TryGetProperty("details", out var d)) e.ErrorDetails = d.Clone();
            }
            else
            {
                r.Read();
                r.Skip();
            }
        }
        return e;
    }

    public static string Preview(ReadOnlySpan<byte> bytes) =>
        Encoding.UTF8.GetString(bytes[..Math.Min(bytes.Length, 200)]);
}

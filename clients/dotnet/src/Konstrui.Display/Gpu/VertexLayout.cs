using System.Runtime.InteropServices;

namespace Konstrui.Display.Gpu;

/// <summary>
/// Where the position, normal and colour sit inside one vertex of a graphics buffer, found by
/// writing a known probe vertex through the host's own API and reading the bytes back. Writing
/// straight into mapped buffer memory with a layout found this way avoids allocating a managed
/// object per vertex, which is the slow part of filling big buffers every frame.
/// </summary>
public sealed record VertexLayout
{
    /// <summary>The probe vertex's position.</summary>
    public static readonly (float X, float Y, float Z) ProbePosition = (1.25f, -2.5f, 3.75f);

    /// <summary>The probe vertex's normal (unit length, all parts different).</summary>
    public static readonly (float X, float Y, float Z) ProbeNormal = (0.48f, 0.6f, 0.64f);

    /// <summary>The probe vertex's colour: red, green, blue and transparency, all different and not symmetric around 255.</summary>
    public static readonly (byte R, byte G, byte B, byte Transparency) ProbeColor = (11, 47, 203, 90);

    /// <summary>Size of one vertex, in 4-byte words.</summary>
    public int WordsPerVertex { get; init; }

    /// <summary>Word index of x, y, z (y and z follow).</summary>
    public int PositionWord { get; init; }

    /// <summary>Word index of the normal's x, y, z, or -1 when the format has no normal.</summary>
    public int NormalWord { get; init; } = -1;

    /// <summary>Word index of the packed colour, or -1 when the format has no colour.</summary>
    public int ColorWord { get; init; } = -1;

    /// <summary>Bit shift of red, green and blue inside the colour word.</summary>
    public int RedShift { get; init; }
    public int GreenShift { get; init; }
    public int BlueShift { get; init; }

    /// <summary>Bit shift of the fourth byte, which holds alpha or transparency.</summary>
    public int AlphaShift { get; init; }

    /// <summary>True when the fourth byte stores 255 − transparency (alpha); false when it stores transparency itself.</summary>
    public bool AlphaInverted { get; init; }

    public bool HasNormal => NormalWord >= 0;
    public bool HasColor => ColorWord >= 0;

    /// <summary>Packs an opaque colour into this layout's colour word.</summary>
    public uint Pack(Rgb c) => Pack(c.R, c.G, c.B, 0);

    /// <summary>Packs a colour with a transparency (0 = opaque, 255 = invisible) into this layout's colour word.</summary>
    public uint Pack(byte r, byte g, byte b, byte transparency)
    {
        var a = AlphaInverted ? (byte)(255 - transparency) : transparency;
        return ((uint)r << RedShift) | ((uint)g << GreenShift) | ((uint)b << BlueShift) | ((uint)a << AlphaShift);
    }

    /// <summary>
    /// Finds the layout from the words of one probe vertex written by the host. Returns null, and
    /// raw writing must not be used, unless every part is found exactly once and the words leave
    /// nothing unexplained.
    /// </summary>
    public static VertexLayout? Detect(ReadOnlySpan<uint> words, bool withNormal, bool withColor = true)
    {
        var pos = FindTriple(words, ProbePosition);
        if (pos < 0) return null;
        var nrm = -1;
        if (withNormal)
        {
            nrm = FindTriple(words, ProbeNormal);
            if (nrm < 0) return null;
        }
        var expected = 3 + (withNormal ? 3 : 0) + (withColor ? 1 : 0);
        if (words.Length != expected) return null;
        if (!withColor)
        {
            // Position (and normal) only: the triples must not overlap and must fill the vertex.
            if (withNormal && Math.Abs(pos - nrm) < 3) return null;
            return new VertexLayout { WordsPerVertex = words.Length, PositionWord = pos, NormalWord = nrm, ColorWord = -1 };
        }

        var col = -1;
        for (var w = 0; w < words.Length; w++)
        {
            if (w >= pos && w < pos + 3) continue;
            if (withNormal && w >= nrm && w < nrm + 3) continue;
            if (col >= 0) return null;
            col = w;
        }
        if (col < 0) return null;

        var c = words[col];
        int Shift(byte v)
        {
            var found = -1;
            for (var s = 0; s < 32; s += 8)
                if (((c >> s) & 0xFF) == v) { if (found >= 0) return -2; found = s; }
            return found;
        }
        int r = Shift(ProbeColor.R), g = Shift(ProbeColor.G), b = Shift(ProbeColor.B);
        if (r < 0 || g < 0 || b < 0) return null;
        var a = 48 - r - g - b; // the one shift of 0, 8, 16, 24 left over
        if (a is < 0 or > 24 || a % 8 != 0 || a == r || a == g || a == b) return null;
        var fourth = (byte)((c >> a) & 0xFF);
        bool inverted;
        if (fourth == ProbeColor.Transparency) inverted = false;
        else if (fourth == 255 - ProbeColor.Transparency) inverted = true;
        else return null;

        return new VertexLayout
        {
            WordsPerVertex = words.Length, PositionWord = pos, NormalWord = nrm, ColorWord = col,
            RedShift = r, GreenShift = g, BlueShift = b, AlphaShift = a, AlphaInverted = inverted,
        };
    }

    private static int FindTriple(ReadOnlySpan<uint> words, (float X, float Y, float Z) v)
    {
        var at = -1;
        for (var i = 0; i + 2 < words.Length; i++)
        {
            // A host may round or renormalise what it is given, so allow a last-digit difference.
            if (Near(words[i], v.X) && Near(words[i + 1], v.Y) && Near(words[i + 2], v.Z))
            {
                if (at >= 0) return -1;
                at = i;
            }
        }
        return at;
    }

    private static bool Near(uint word, float v) => Math.Abs(BitConverter.UInt32BitsToSingle(word) - v) <= 1e-5f;
}

/// <summary>Writes a chunk's vertices straight into mapped buffer memory in a detected <see cref="VertexLayout"/>.</summary>
public static class RawVertexWriter
{
    /// <summary>
    /// Writes one vertex per entry of <paramref name="globalVertex"/>: position (scaled and offset),
    /// the normal when the layout has one, and the node's packed colour.
    /// </summary>
    /// <param name="dest">The mapped buffer, at least <c>globalVertex.Length × WordsPerVertex</c> words.</param>
    /// <param name="positions">xyz per node, in model units.</param>
    /// <param name="scale">Multiplies every coordinate (for example metres to feet).</param>
    /// <param name="normals">Unit normal per node; required when the layout has a normal.</param>
    /// <param name="colors">Packed colour per node; a single entry colours every vertex.</param>
    public static void Write(Span<uint> dest, VertexLayout layout, ReadOnlySpan<int> globalVertex, ReadOnlySpan<float> positions,
        float scale, (float X, float Y, float Z) offset, ReadOnlySpan<float> normals, ReadOnlySpan<uint> colors)
    {
        var stride = layout.WordsPerVertex;
        if (dest.Length < globalVertex.Length * stride) throw new ArgumentException("Destination is too small for the chunk.");
        if (layout.HasNormal && normals.Length < positions.Length) throw new ArgumentException("This layout needs a normal per node.");
        if (layout.HasColor && colors.Length == 0) throw new ArgumentException("At least one colour is needed.");
        int p = layout.PositionWord, n = layout.NormalWord, c = layout.ColorWord;
        var single = colors.Length == 1;
        for (var v = 0; v < globalVertex.Length; v++)
        {
            var g = globalVertex[v];
            var src = 3 * g;
            var o = v * stride;
            dest[o + p] = BitConverter.SingleToUInt32Bits(positions[src] * scale + offset.X);
            dest[o + p + 1] = BitConverter.SingleToUInt32Bits(positions[src + 1] * scale + offset.Y);
            dest[o + p + 2] = BitConverter.SingleToUInt32Bits(positions[src + 2] * scale + offset.Z);
            if (n >= 0)
            {
                dest[o + n] = BitConverter.SingleToUInt32Bits(normals[src]);
                dest[o + n + 1] = BitConverter.SingleToUInt32Bits(normals[src + 1]);
                dest[o + n + 2] = BitConverter.SingleToUInt32Bits(normals[src + 2]);
            }
            if (c >= 0) dest[o + c] = single ? colors[0] : colors[g];
        }
    }

    /// <summary>
    /// Writes one position-only vertex per entry of <paramref name="globalVertex"/>, moved on the
    /// way: (base + factor × field) × <paramref name="scale"/>. Reads each node once and writes each
    /// vertex once, so a frame needs no full copy of the moved mesh in between.
    /// </summary>
    /// <param name="dest">The mapped buffer, at least <c>globalVertex.Length × WordsPerVertex</c> words.</param>
    /// <param name="field">xyz per node, or empty for no movement.</param>
    public static void WriteMoved(Span<uint> dest, VertexLayout layout, ReadOnlySpan<int> globalVertex, ReadOnlySpan<float> basePositions,
        ReadOnlySpan<float> field, float factor, float scale)
    {
        if (layout.HasNormal || layout.HasColor) throw new ArgumentException("Only position-only layouts can be written moved.");
        var stride = layout.WordsPerVertex;
        if (dest.Length < globalVertex.Length * stride) throw new ArgumentException("Destination is too small for the chunk.");
        var moving = !field.IsEmpty;
        if (moving && field.Length != basePositions.Length) throw new ArgumentException("The field needs xyz per node.");
        var p = layout.PositionWord;
        if (stride == 3 && p == 0)
        {
            // The usual case: tightly packed x, y, z, written as floats.
            var f = System.Runtime.InteropServices.MemoryMarshal.Cast<uint, float>(dest);
            if (moving)
            {
                for (var v = 0; v < globalVertex.Length; v++)
                {
                    var s = 3 * globalVertex[v];
                    var o = 3 * v;
                    f[o] = (basePositions[s] + factor * field[s]) * scale;
                    f[o + 1] = (basePositions[s + 1] + factor * field[s + 1]) * scale;
                    f[o + 2] = (basePositions[s + 2] + factor * field[s + 2]) * scale;
                }
            }
            else
            {
                for (var v = 0; v < globalVertex.Length; v++)
                {
                    var s = 3 * globalVertex[v];
                    var o = 3 * v;
                    f[o] = basePositions[s] * scale;
                    f[o + 1] = basePositions[s + 1] * scale;
                    f[o + 2] = basePositions[s + 2] * scale;
                }
            }
            return;
        }
        for (var v = 0; v < globalVertex.Length; v++)
        {
            var s = 3 * globalVertex[v];
            var o = v * stride + p;
            for (var k = 0; k < 3; k++)
            {
                var x = moving ? basePositions[s + k] + factor * field[s + k] : basePositions[s + k];
                dest[o + k] = BitConverter.SingleToUInt32Bits(x * scale);
            }
        }
    }

    /// <summary>Writes 16-bit indices straight into a mapped index buffer.</summary>
    public static void WriteIndices(Span<ushort> dest, ReadOnlySpan<ushort> localIndices)
    {
        if (dest.Length < localIndices.Length) throw new ArgumentException("Destination is too small.");
        localIndices.CopyTo(dest);
    }

    /// <summary>Views raw memory as words. The caller keeps the memory mapped while the span is used.</summary>
    public static unsafe Span<uint> Words(IntPtr handle, int wordCount)
    {
        if (handle == IntPtr.Zero) throw new ArgumentException("The buffer is not mapped.");
        return new Span<uint>((void*)handle, wordCount);
    }

    /// <summary>Writes 16-bit indices straight into a mapped index buffer.</summary>
    public static void WriteIndices(Span<ushort> dest, ReadOnlySpan<int> localIndices)
    {
        if (dest.Length < localIndices.Length) throw new ArgumentException("Destination is too small.");
        for (var i = 0; i < localIndices.Length; i++)
        {
            var v = localIndices[i];
            if ((uint)v > ushort.MaxValue) throw new ArgumentException($"Index {v} does not fit 16 bits.");
            dest[i] = (ushort)v;
        }
    }

    /// <summary>Views raw memory as 16-bit indices.</summary>
    public static unsafe Span<ushort> Shorts(IntPtr handle, int count)
    {
        if (handle == IntPtr.Zero) throw new ArgumentException("The buffer is not mapped.");
        return new Span<ushort>((void*)handle, count);
    }
}

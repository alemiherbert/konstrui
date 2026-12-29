using Autodesk.Revit.DB;
using Autodesk.Revit.DB.DirectContext3D;
using Konstrui.Display.Gpu;

namespace Konstrui.Revit;

/// <summary>
/// Finds how Revit lays out a vertex in buffer memory, by writing one known vertex through Revit's
/// own stream and reading the bytes back. Done once, inside the first draw.
/// </summary>
internal sealed class LayoutProbe
{
    public bool Done { get; private set; }
    public VertexLayout? PositionColored { get; private set; }
    public VertexLayout? PositionNormalColored { get; private set; }

    /// <summary>The position-only layout, for the compact modes; null if not recognised.</summary>
    public VertexLayout? Position { get; private set; }

    /// <summary>True when Revit stores index buffers as plain 16-bit indices, so they can be written in one pass.</summary>
    public bool RawIndices { get; private set; }

    public string Report { get; private set; } = "not probed yet";

    public void Run()
    {
        if (Done) return;
        Done = true;
        var (px, py, pz) = VertexLayout.ProbePosition;
        var (nx, ny, nz) = VertexLayout.ProbeNormal;
        var c = VertexLayout.ProbeColor;
        var color = new ColorWithTransparency(c.R, c.G, c.B, c.Transparency);
        var parts = new List<string>();

        PositionColored = Probe(VertexPositionColored.GetSizeInFloats(), false,
            vb => vb.GetVertexStreamPositionColored().AddVertex(new VertexPositionColored(new XYZ(px, py, pz), color)), parts);
        PositionNormalColored = Probe(VertexPositionNormalColored.GetSizeInFloats(), true,
            vb => vb.GetVertexStreamPositionNormalColored().AddVertex(new VertexPositionNormalColored(new XYZ(px, py, pz), new XYZ(nx, ny, nz), color)), parts);
        Position = Probe(VertexPosition.GetSizeInFloats(), false,
            vb => vb.GetVertexStreamPosition().AddVertex(new VertexPosition(new XYZ(px, py, pz))), parts, withColor: false);
        RawIndices = ProbeIndices(parts);
        Report = string.Join("; ", parts);
    }

    private static readonly int[] ProbeIndex = { 4660, 9029, 13398 };

    private static bool ProbeIndices(List<string> report)
    {
        try
        {
            var tri = ReadBack(IndexTriangle.GetSizeInShortInts(), ib => ib.GetIndexStreamTriangle().AddTriangle(new IndexTriangle(ProbeIndex[0], ProbeIndex[1], ProbeIndex[2])));
            var line = ReadBack(IndexLine.GetSizeInShortInts(), ib => ib.GetIndexStreamLine().AddLine(new IndexLine(ProbeIndex[0], ProbeIndex[1])));
            var ok = tri.SequenceEqual(ProbeIndex.Select(i => (ushort)i)) && line.SequenceEqual(ProbeIndex.Take(2).Select(i => (ushort)i));
            report.Add(ok ? "indices: plain 16-bit" : $"indices: not recognised (triangle {string.Join(" ", tri)}, line {string.Join(" ", line)})");
            return ok;
        }
        catch (Exception ex)
        {
            report.Add($"indices: probe failed ({ex.GetType().Name}: {ex.Message})");
            return false;
        }
    }

    private static ushort[] ReadBack(int shorts, Action<IndexBuffer> write)
    {
        var ib = new IndexBuffer(shorts);
        try
        {
            ib.Map(shorts);
            try
            {
                write(ib);
                return RawVertexWriter.Shorts(ib.GetMappedHandle(), shorts).ToArray();
            }
            finally
            {
                ib.Unmap();
            }
        }
        finally
        {
            (ib as IDisposable)?.Dispose();
        }
    }

    private static VertexLayout? Probe(int floats, bool normal, Action<VertexBuffer> write, List<string> report, bool withColor = true)
    {
        var name = !withColor ? "Position" : normal ? "PositionNormalColored" : "PositionColored";
        var vb = new VertexBuffer(floats);
        try
        {
            vb.Map(floats);
            uint[] words;
            try
            {
                write(vb);
                var h = vb.GetMappedHandle();
                if (h == IntPtr.Zero) { report.Add($"{name}: no mapped handle"); return null; }
                words = RawVertexWriter.Words(h, floats).ToArray();
            }
            finally
            {
                vb.Unmap();
            }
            var layout = VertexLayout.Detect(words, normal, withColor);
            report.Add(layout == null
                ? $"{name}: not recognised (words {string.Join(" ", words.Select(w => w.ToString("X8")))})"
                : !layout.HasColor
                    ? $"{name}: {layout.WordsPerVertex} words, position at {layout.PositionWord}"
                    : $"{name}: {layout.WordsPerVertex} words, position at {layout.PositionWord}, normal at {layout.NormalWord}, colour at {layout.ColorWord} " +
                      $"(R<<{layout.RedShift} G<<{layout.GreenShift} B<<{layout.BlueShift} A<<{layout.AlphaShift}{(layout.AlphaInverted ? " alpha" : " transparency")})");
            return layout;
        }
        catch (Exception ex)
        {
            report.Add($"{name}: probe failed ({ex.GetType().Name}: {ex.Message})");
            return null;
        }
        finally
        {
            (vb as IDisposable)?.Dispose();
        }
    }
}

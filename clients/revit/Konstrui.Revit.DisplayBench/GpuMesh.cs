using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.DirectContext3D;
using Konstrui.Display;
using Konstrui.Display.Gpu;

namespace Konstrui.Revit.DisplayBench;

/// <summary>
/// One scene's graphics buffers: per 16-bit chunk, a vertex buffer (or one per pre-made frame)
/// and an index buffer, for the shell triangles and for the lines (edges and members).
/// Everything here must run inside <see cref="IDirectContext3DServer.RenderScene"/>.
/// </summary>
internal sealed class GpuMesh : IDisposable
{
    private sealed class Part
    {
        public required MeshChunk Chunk;
        public required PrimitiveType Primitive;
        public required bool Lines;
        public required IndexBuffer Indices;
        public required int IndexShorts;
        public required VertexBuffer[] Frames; // one, or one per pre-made frame
    }

    private readonly List<Part> _parts = new();
    private readonly Scene _scene;
    private readonly bool _shaded;
    private readonly VertexFormatBits _triBits;
    private readonly VertexLayout? _triLayout, _lineLayout;
    private readonly ColorWithTransparency[] _bandColors;
    private readonly ColorWithTransparency _lineColor;
    private readonly uint[]? _triPacked, _linePacked;
    private readonly float[] _positions, _normals;
    private VertexFormat _triFormat, _lineFormat;
    private EffectInstance _triEffect, _lineEffect;

    public GpuMesh(Scene scene, LayoutProbe probe)
    {
        _scene = scene;
        Mode = scene.Mode;
        _shaded = BenchPlan.Shaded(Mode);
        _triBits = _shaded ? VertexFormatBits.PositionNormalColored : VertexFormatBits.PositionColored;

        if (BenchPlan.Raw(Mode))
        {
            _triLayout = _shaded ? probe.PositionNormalColored : probe.PositionColored;
            _lineLayout = probe.PositionColored;
            if (_triLayout == null || _lineLayout == null)
            {
                Notes.Add("raw writing unavailable (vertex layout not recognised); used Revit's vertex streams instead");
                _triLayout = _lineLayout = null;
            }
        }

        _bandColors = new ColorWithTransparency[scene.Map.Bands];
        for (var i = 0; i < _bandColors.Length; i++)
        {
            var c = scene.Map.BandColor(i);
            _bandColors[i] = new ColorWithTransparency(c.R, c.G, c.B, 0);
        }
        _lineColor = new ColorWithTransparency(Scene.LineColor.R, Scene.LineColor.G, Scene.LineColor.B, 0);
        if (_triLayout != null)
        {
            _triPacked = new uint[scene.Mesh.NodeCount];
            var bandPacked = Enumerable.Range(0, scene.Map.Bands).Select(b => _triLayout.Pack(scene.Map.BandColor(b))).ToArray();
            for (var i = 0; i < _triPacked.Length; i++) _triPacked[i] = bandPacked[scene.Bands[i]];
            _linePacked = new[] { _lineLayout!.Pack(Scene.LineColor) };
        }

        _positions = new float[scene.Mesh.Positions.Length];
        _normals = _shaded ? new float[_positions.Length] : Array.Empty<float>();
        _triFormat = new VertexFormat(_triBits);
        _lineFormat = new VertexFormat(VertexFormatBits.PositionColored);
        _triEffect = new EffectInstance(_triBits);
        _lineEffect = new EffectInstance(VertexFormatBits.PositionColored);

        var sw = Stopwatch.StartNew();
        Build();
        UploadMs = sw.Elapsed.TotalMilliseconds;
    }

    public FillMode Mode { get; }
    public int Version => _scene.Version;
    public double UploadMs { get; }
    public int TriangleChunks { get; private set; }
    public int FramesPerCycle { get; private set; } = 1;
    public List<string> Notes { get; } = new();
    public bool RawInUse => _triLayout != null;

    /// <summary>True while every buffer and format is still usable; Revit drops them when the graphics state changes.</summary>
    public bool IsValid()
    {
        if (!_triFormat.IsValid() || !_lineFormat.IsValid()) return false;
        foreach (var p in _parts)
        {
            if (!p.Indices.IsValid()) return false;
            foreach (var f in p.Frames) if (!f.IsValid()) return false;
        }
        return true;
    }

    private void Build()
    {
        var mesh = _scene.Mesh;
        var tri = MeshChunker.Split(mesh.Triangles, 3, mesh.NodeCount);
        var lineIdx = new int[mesh.Edges.Length + mesh.Members.Length];
        mesh.Edges.CopyTo(lineIdx, 0);
        mesh.Members.CopyTo(lineIdx, mesh.Edges.Length);
        var lines = MeshChunker.Split(lineIdx, 2, mesh.NodeCount);
        TriangleChunks = tri.Count;

        var frames = 1;
        if (Mode == FillMode.Preuploaded)
        {
            var words = (_triLayout?.WordsPerVertex ?? 4);
            var plan = new BenchPlan { PreuploadFramesPerCycle = _scene.PreuploadFrames };
            var vertices = tri.Sum(c => (long)c.VertexCount) + lines.Sum(c => (long)c.VertexCount);
            frames = plan.PreuploadFrames(vertices, words);
            if (frames == 0)
            {
                Notes.Add("pre-made frames would not fit the memory budget; drew one static frame");
                frames = 1;
            }
            FramesPerCycle = frames;
        }

        foreach (var c in tri) _parts.Add(MakePart(c, PrimitiveType.TriangleList, lines: false, frames));
        foreach (var c in lines) _parts.Add(MakePart(c, PrimitiveType.LineList, lines: true, frames));

        // Fill every frame once. Refill modes overwrite frame 0 again on every draw.
        for (var f = 0; f < frames; f++)
        {
            var factor = Mode == FillMode.Preuploaded && frames > 1 ? ModeAnimation.FrameFactor(f, frames) : _scene.Factor();
            Fill(f, factor);
        }
    }

    private Part MakePart(MeshChunk c, PrimitiveType prim, bool lines, int frames)
    {
        var per = lines ? IndexLine.GetSizeInShortInts() : IndexTriangle.GetSizeInShortInts();
        var shorts = c.PrimitiveCount * per;
        var ib = new IndexBuffer(shorts);
        ib.Map(shorts);
        if (lines)
        {
            var s = ib.GetIndexStreamLine();
            for (var i = 0; i < c.LocalIndices.Length; i += 2) s.AddLine(new IndexLine(c.LocalIndices[i], c.LocalIndices[i + 1]));
        }
        else
        {
            var s = ib.GetIndexStreamTriangle();
            for (var i = 0; i < c.LocalIndices.Length; i += 3)
                s.AddTriangle(new IndexTriangle(c.LocalIndices[i], c.LocalIndices[i + 1], c.LocalIndices[i + 2]));
        }
        ib.Unmap();

        var floats = c.VertexCount * FloatsPerVertex(lines);
        var vbs = new VertexBuffer[frames];
        for (var f = 0; f < frames; f++) vbs[f] = new VertexBuffer(floats);
        return new Part { Chunk = c, Primitive = prim, Lines = lines, Indices = ib, IndexShorts = shorts, Frames = vbs };
    }

    private int FloatsPerVertex(bool lines) =>
        lines || !_shaded ? VertexPositionColored.GetSizeInFloats() : VertexPositionNormalColored.GetSizeInFloats();

    /// <summary>Writes the mesh moved by <paramref name="factor"/> into frame <paramref name="frame"/>'s vertex buffers.</summary>
    public void Fill(int frame, float factor)
    {
        var mesh = _scene.Mesh;
        if (_scene.Shape != null) Deformation.Apply(mesh.Positions, _scene.Shape.Values, _scene.Scale * factor, _positions);
        else mesh.Positions.CopyTo(_positions, 0);
        if (_shaded) Normals.Compute(_positions, mesh.Triangles, _normals);

        foreach (var p in _parts)
        {
            var vb = p.Frames[frame];
            var floats = p.Chunk.VertexCount * FloatsPerVertex(p.Lines);
            vb.Map(floats);
            try
            {
                var layout = p.Lines ? _lineLayout : _triLayout;
                if (layout != null)
                {
                    var words = RawVertexWriter.Words(vb.GetMappedHandle(), floats);
                    RawVertexWriter.Write(words, layout, p.Chunk.GlobalVertex, _positions, Scene.FeetPerMetre, (0, 0, 0),
                        p.Lines ? ReadOnlySpan<float>.Empty : _normals, p.Lines ? _linePacked : _triPacked);
                }
                else if (!p.Lines && _shaded)
                {
                    var s = vb.GetVertexStreamPositionNormalColored();
                    foreach (var g in p.Chunk.GlobalVertex)
                        s.AddVertex(new VertexPositionNormalColored(Xyz(_positions, g, Scene.FeetPerMetre), Xyz(_normals, g, 1f), _bandColors[_scene.Bands[g]]));
                }
                else
                {
                    var s = vb.GetVertexStreamPositionColored();
                    foreach (var g in p.Chunk.GlobalVertex)
                        s.AddVertex(new VertexPositionColored(Xyz(_positions, g, Scene.FeetPerMetre), p.Lines ? _lineColor : _bandColors[_scene.Bands[g]]));
                }
            }
            finally
            {
                vb.Unmap();
            }
        }
    }

    private static XYZ Xyz(float[] v, int node, float scale) => new(v[3 * node] * scale, v[3 * node + 1] * scale, v[3 * node + 2] * scale);

    /// <summary>Submits frame <paramref name="frame"/> for drawing.</summary>
    public void Draw(int frame)
    {
        foreach (var p in _parts)
        {
            var (format, effect) = p.Lines ? (_lineFormat, _lineEffect) : (_triFormat, _triEffect);
            DrawContext.FlushBuffer(p.Frames[frame], p.Chunk.VertexCount, p.Indices, p.IndexShorts, format, effect, p.Primitive, 0, p.Chunk.PrimitiveCount);
            if (DrawContext.IsInterrupted()) return;
        }
    }

    public void Dispose()
    {
        foreach (var p in _parts)
        {
            (p.Indices as IDisposable)?.Dispose();
            foreach (var f in p.Frames) (f as IDisposable)?.Dispose();
        }
        _parts.Clear();
        (_triFormat as IDisposable)?.Dispose();
        (_lineFormat as IDisposable)?.Dispose();
        (_triEffect as IDisposable)?.Dispose();
        (_lineEffect as IDisposable)?.Dispose();
    }
}

/// <summary>
/// Finds how Revit lays out a vertex in buffer memory, by writing one known vertex through Revit's
/// own stream and reading the bytes back. Done once, inside the first draw.
/// </summary>
internal sealed class LayoutProbe
{
    public bool Done { get; private set; }
    public VertexLayout? PositionColored { get; private set; }
    public VertexLayout? PositionNormalColored { get; private set; }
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
        Report = string.Join("; ", parts);
    }

    private static VertexLayout? Probe(int floats, bool normal, Action<VertexBuffer> write, List<string> report)
    {
        var name = normal ? "PositionNormalColored" : "PositionColored";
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
            var layout = VertexLayout.Detect(words, normal);
            report.Add(layout == null
                ? $"{name}: not recognised (words {string.Join(" ", words.Select(w => w.ToString("X8")))})"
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

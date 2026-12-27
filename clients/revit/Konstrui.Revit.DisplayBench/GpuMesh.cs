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
        public required VertexBuffer[] Frames; // one, or one per stored frame
        /// <summary>For a part that moves as a whole: its movement per unit of the shape. Null when it deforms.</summary>
        public (float X, float Y, float Z)? Moves;
        public bool Deforms => Moves == null;
        public bool Still => Moves == (0f, 0f, 0f);
    }

    /// <summary>Lean modes treat a part as moving whole when its nodes move alike to this share of the largest movement.</summary>
    public const float RigidTolerance = 1e-3f;

    private readonly List<Part> _parts = new();
    private List<Part> _deforming = new();
    private readonly Scene _scene;
    private readonly LayoutProbe _probe;
    private readonly bool _shaded, _lean, _parallel;
    private readonly VertexFormatBits _triBits;
    private readonly VertexLayout? _triLayout, _lineLayout;
    private readonly ColorWithTransparency[] _bandColors;
    private readonly ColorWithTransparency _lineColor;
    private readonly uint[]? _triPacked, _linePacked;
    private readonly float[] _positions, _normals;
    private VertexFormat _triFormat, _lineFormat;
    private EffectInstance _triEffect, _lineEffect;
    private FrameCycle? _cycle;
    private bool _parallelMapOk = true;

    public GpuMesh(Scene scene, LayoutProbe probe)
    {
        _scene = scene;
        _probe = probe;
        Mode = scene.Mode;
        _shaded = BenchPlan.Shaded(Mode);
        _lean = BenchPlan.Lean(Mode) && scene.Shape != null;
        _parallel = BenchPlan.FillsInParallel(Mode);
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

    /// <summary>Frames in one animation loop (1 when nothing is pre-made).</summary>
    public int FramesPerCycle { get; private set; } = 1;

    /// <summary>Frames actually stored (fewer than <see cref="FramesPerCycle"/> when frames that look alike are stored once).</summary>
    public int StoredFrames { get; private set; } = 1;

    /// <summary>Share of vertices drawn from one copy moved as a whole, in percent; NaN outside lean modes.</summary>
    public double MovedWholePercent { get; private set; } = double.NaN;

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
        var lineIdx = new int[mesh.Edges.Length + mesh.Members.Length];
        mesh.Edges.CopyTo(lineIdx, 0);
        mesh.Members.CopyTo(lineIdx, mesh.Edges.Length);

        // Each list of chunks with how it moves: null for deforming.
        var triGroups = new List<(IReadOnlyList<MeshChunk> Chunks, (float, float, float)? Moves)>();
        var lineGroups = new List<(IReadOnlyList<MeshChunk> Chunks, (float, float, float)? Moves)>();
        if (_lean)
        {
            var field = _scene.Shape!.Values;
            var tol = RigidTolerance * _scene.Shape.MaxMagnitude();
            foreach (var g in MotionSplit.Split(mesh.Triangles, 3, mesh.NodeCount, field, tol))
                triGroups.Add((g.Chunks, g.Rigid ? g.Translation : null));
            foreach (var g in MotionSplit.Split(lineIdx, 2, mesh.NodeCount, field, tol))
                lineGroups.Add((g.Chunks, g.Rigid ? g.Translation : null));
        }
        else
        {
            triGroups.Add((MeshChunker.Split(mesh.Triangles, 3, mesh.NodeCount), null));
            lineGroups.Add((MeshChunker.Split(lineIdx, 2, mesh.NodeCount), null));
        }
        TriangleChunks = triGroups.Sum(g => g.Chunks.Count);

        long deformVerts = 0, allVerts = 0;
        foreach (var g in triGroups.Concat(lineGroups))
        {
            var v = g.Chunks.Sum(c => (long)c.VertexCount);
            allVerts += v;
            if (g.Moves == null) deformVerts += v;
        }
        if (_lean) MovedWholePercent = allVerts == 0 ? 0 : 100.0 * (allVerts - deformVerts) / allVerts;

        var words = _triLayout?.WordsPerVertex ?? 4;
        var stored = 1;
        if (Mode == FillMode.Preuploaded)
        {
            var plan = new BenchPlan { PreuploadFramesPerCycle = _scene.PreuploadFrames, PreuploadBudgetBytes = _scene.PreuploadBudgetBytes };
            stored = plan.PreuploadFrames(deformVerts, words);
            if (stored == 0)
            {
                Notes.Add("pre-made frames would not fit the memory budget; drew one static frame");
                stored = 1;
            }
            FramesPerCycle = stored;
        }
        else if (Mode == FillMode.PreuploadedLean)
        {
            var perFrame = deformVerts * words * 4L;
            var maxStored = perFrame == 0 ? int.MaxValue : (int)Math.Min(int.MaxValue, _scene.PreuploadBudgetBytes / perFrame);
            _cycle = FrameCycle.Largest(Math.Max(4, _scene.PreuploadFrames), maxStored);
            if (_cycle == null)
            {
                Notes.Add("pre-made frames would not fit the memory budget; drew one static frame");
            }
            else
            {
                stored = _cycle.StoredFrames;
                FramesPerCycle = _cycle.FramesPerCycle;
                if (_cycle.FramesPerCycle < _scene.PreuploadFrames) Notes.Add($"memory budget allowed a {_cycle.FramesPerCycle}-frame loop");
            }
        }
        StoredFrames = stored;

        // Whole-moving parts first, so the world transform changes once per group, then deforming parts.
        foreach (var g in triGroups.Where(g => g.Moves != null).Concat(triGroups.Where(g => g.Moves == null)))
            foreach (var c in g.Chunks) _parts.Add(MakePart(c, PrimitiveType.TriangleList, lines: false, g.Moves == null ? stored : 1, g.Moves));
        foreach (var g in lineGroups.Where(g => g.Moves != null).Concat(lineGroups.Where(g => g.Moves == null)))
            foreach (var c in g.Chunks) _parts.Add(MakePart(c, PrimitiveType.LineList, lines: true, g.Moves == null ? stored : 1, g.Moves));

        _deforming = _parts.Where(p => p.Deforms).ToList();

        // Whole-moving parts hold the unmoved mesh; the graphics card moves them on every draw.
        var whole = _parts.Where(p => !p.Deforms).ToList();
        if (whole.Count > 0)
        {
            if (_shaded) Normals.Compute(mesh.Positions, mesh.Triangles, _normals);
            WriteParts(whole, 0, mesh.Positions);
        }

        // Fill every stored frame once. Refill modes overwrite frame 0 again on every draw.
        for (var f = 0; f < stored; f++)
        {
            // Pre-made modes that fell back to one frame show the full deflected shape and hold it.
            var factor = BenchPlan.Preuploads(Mode) ? 1f : _scene.Factor();
            if (Mode == FillMode.Preuploaded && stored > 1) factor = ModeAnimation.FrameFactor(f, stored);
            else if (_cycle != null) factor = _cycle.FactorOfSlot(f);
            Fill(f, factor);
        }
    }

    private Part MakePart(MeshChunk c, PrimitiveType prim, bool lines, int frames, (float, float, float)? moves)
    {
        var per = lines ? IndexLine.GetSizeInShortInts() : IndexTriangle.GetSizeInShortInts();
        var shorts = c.PrimitiveCount * per;
        var ib = new IndexBuffer(shorts);
        ib.Map(shorts);
        try
        {
            if (_probe.RawIndices && per == c.VerticesPerPrimitive)
            {
                RawVertexWriter.WriteIndices(RawVertexWriter.Shorts(ib.GetMappedHandle(), shorts), c.LocalIndices);
            }
            else if (lines)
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
        }
        finally
        {
            ib.Unmap();
        }

        var floats = c.VertexCount * FloatsPerVertex(lines);
        var vbs = new VertexBuffer[frames];
        for (var f = 0; f < frames; f++) vbs[f] = new VertexBuffer(floats);
        return new Part { Chunk = c, Primitive = prim, Lines = lines, Indices = ib, IndexShorts = shorts, Frames = vbs, Moves = moves };
    }

    private int FloatsPerVertex(bool lines) =>
        lines || !_shaded ? VertexPositionColored.GetSizeInFloats() : VertexPositionNormalColored.GetSizeInFloats();

    /// <summary>Writes the mesh moved by <paramref name="factor"/> into frame <paramref name="frame"/> of every deforming part.</summary>
    public void Fill(int frame, float factor)
    {
        var mesh = _scene.Mesh;
        if (_scene.Shape != null)
        {
            if (_parallel) Deformation.ApplyParallel(mesh.Positions, _scene.Shape.Values, _scene.Scale * factor, _positions);
            else Deformation.Apply(mesh.Positions, _scene.Shape.Values, _scene.Scale * factor, _positions);
        }
        else mesh.Positions.CopyTo(_positions, 0);
        if (_shaded) Normals.Compute(_positions, mesh.Triangles, _normals);

        var targets = _lean ? _deforming : _parts;
        if (targets.Count > 0) WriteParts(targets, frame, _positions);
    }

    private void WriteParts(List<Part> targets, int frame, float[] positions)
    {
        if (_parallel && _parallelMapOk && _triLayout != null && targets.Count > 1)
        {
            if (TryWriteParallel(targets, frame, positions)) return;
        }
        foreach (var p in targets) WritePart(p, frame, positions);
    }

    /// <summary>
    /// Maps every target buffer on Revit's thread, writes them all at once on every processor core,
    /// then unmaps them. False, with nothing written, if Revit refuses to map several buffers at once.
    /// </summary>
    private bool TryWriteParallel(List<Part> targets, int frame, float[] positions)
    {
        var handles = new IntPtr[targets.Count];
        var floats = new int[targets.Count];
        var mapped = 0;
        try
        {
            try
            {
                for (var i = 0; i < targets.Count; i++)
                {
                    var p = targets[i];
                    var vb = p.Frames[Math.Min(frame, p.Frames.Length - 1)];
                    floats[i] = p.Chunk.VertexCount * FloatsPerVertex(p.Lines);
                    vb.Map(floats[i]);
                    mapped++;
                    handles[i] = vb.GetMappedHandle();
                    if (handles[i] == IntPtr.Zero) throw new InvalidOperationException("no mapped handle");
                }
            }
            catch (Exception ex)
            {
                _parallelMapOk = false;
                Notes.Add($"parallel writing unavailable ({ex.GetType().Name}: {ex.Message}); wrote one buffer at a time");
                return false;
            }

            System.Threading.Tasks.Parallel.For(0, targets.Count, i =>
            {
                var p = targets[i];
                var layout = p.Lines ? _lineLayout! : _triLayout!;
                RawVertexWriter.Write(RawVertexWriter.Words(handles[i], floats[i]), layout, p.Chunk.GlobalVertex, positions, Scene.FeetPerMetre, (0, 0, 0),
                    p.Lines ? ReadOnlySpan<float>.Empty : _normals, p.Lines ? _linePacked : _triPacked);
            });
            return true;
        }
        finally
        {
            for (var i = 0; i < mapped; i++)
            {
                var p = targets[i];
                p.Frames[Math.Min(frame, p.Frames.Length - 1)].Unmap();
            }
        }
    }

    private void WritePart(Part p, int frame, float[] positions)
    {
        var vb = p.Frames[Math.Min(frame, p.Frames.Length - 1)];
        var floats = p.Chunk.VertexCount * FloatsPerVertex(p.Lines);
        vb.Map(floats);
        try
        {
            var layout = p.Lines ? _lineLayout : _triLayout;
            if (layout != null)
            {
                var words = RawVertexWriter.Words(vb.GetMappedHandle(), floats);
                RawVertexWriter.Write(words, layout, p.Chunk.GlobalVertex, positions, Scene.FeetPerMetre, (0, 0, 0),
                    p.Lines ? ReadOnlySpan<float>.Empty : _normals, p.Lines ? _linePacked : _triPacked);
            }
            else if (!p.Lines && _shaded)
            {
                var s = vb.GetVertexStreamPositionNormalColored();
                foreach (var g in p.Chunk.GlobalVertex)
                    s.AddVertex(new VertexPositionNormalColored(Xyz(positions, g, Scene.FeetPerMetre), Xyz(_normals, g, 1f), _bandColors[_scene.Bands[g]]));
            }
            else
            {
                var s = vb.GetVertexStreamPositionColored();
                foreach (var g in p.Chunk.GlobalVertex)
                    s.AddVertex(new VertexPositionColored(Xyz(positions, g, Scene.FeetPerMetre), p.Lines ? _lineColor : _bandColors[_scene.Bands[g]]));
            }
        }
        finally
        {
            vb.Unmap();
        }
    }

    private static XYZ Xyz(float[] v, int node, float scale) => new(v[3 * node] * scale, v[3 * node + 1] * scale, v[3 * node + 2] * scale);

    /// <summary>The stored frame that shows loop frame <paramref name="loopFrame"/>.</summary>
    public int SlotOf(int loopFrame) => _cycle?.SlotOf(loopFrame) ?? loopFrame;

    /// <summary>The shape factor of loop frame <paramref name="loopFrame"/>, for parts moved whole.</summary>
    public float FactorOf(int loopFrame) => ModeAnimation.FrameFactor(loopFrame, FramesPerCycle);

    /// <summary>
    /// Submits stored frame <paramref name="frame"/> for drawing, with parts that move whole moved
    /// by the graphics card to shape factor <paramref name="factor"/>.
    /// </summary>
    public void Draw(int frame, float factor)
    {
        var feet = _scene.Scale * factor * Scene.FeetPerMetre;
        var moved = false;
        try
        {
            foreach (var p in _parts)
            {
                if (p.Moves is { } m && !p.Still)
                {
                    DrawContext.SetWorldTransform(Transform.CreateTranslation(new XYZ(m.X * feet, m.Y * feet, m.Z * feet)));
                    moved = true;
                }
                else if (moved)
                {
                    DrawContext.SetWorldTransform(Transform.Identity);
                    moved = false;
                }
                var (format, effect) = p.Lines ? (_lineFormat, _lineEffect) : (_triFormat, _triEffect);
                var vb = p.Frames[Math.Min(frame, p.Frames.Length - 1)];
                DrawContext.FlushBuffer(vb, p.Chunk.VertexCount, p.Indices, p.IndexShorts, format, effect, p.Primitive, 0, p.Chunk.PrimitiveCount);
                if (DrawContext.IsInterrupted()) return;
            }
        }
        finally
        {
            if (moved) DrawContext.SetWorldTransform(Transform.Identity);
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

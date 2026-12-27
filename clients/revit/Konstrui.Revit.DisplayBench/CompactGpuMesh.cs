using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.DirectContext3D;
using Konstrui.Display;
using Konstrui.Display.Gpu;

namespace Konstrui.Revit.DisplayBench;

/// <summary>What <see cref="MeshServer"/> needs from a scene's graphics buffers, whichever way they are laid out.</summary>
internal interface IGpuMesh : IDisposable
{
    FillMode Mode { get; }
    int Version { get; }
    double UploadMs { get; }
    int TriangleChunks { get; }
    int FramesPerCycle { get; }
    int StoredFrames { get; }
    double MovedWholePercent { get; }

    /// <summary>Bytes of graphics memory in the vertex and index buffers.</summary>
    long GraphicsBytes { get; }
    List<string> Notes { get; }
    bool IsValid();
    void Fill(int frame, float factor);
    int SlotOf(int loopFrame);
    float FactorOf(int loopFrame);
    void Draw(int frame, float factor);
}

/// <summary>
/// The lean modes' buffers, laid out by <see cref="CompactLayout"/>: position-only vertices
/// (12 bytes), one colour per band set on the effect, edges drawn from the triangles' own vertices,
/// parts that move alike stored once and moved by the graphics card, and in
/// <see cref="FillMode.PreuploadedLean"/> only the distinct frames of the loop stored.
/// Everything here must run inside <see cref="IDirectContext3DServer.RenderScene"/>.
/// </summary>
internal sealed class CompactGpuMesh : IGpuMesh
{
    private sealed class Part
    {
        public required CompactPart Layout;
        public required VertexBuffer[] Frames; // one, or one per stored frame for deforming parts
        public required IndexBuffer[] Bands;   // one per band in Layout.Triangles
        public IndexBuffer? Lines;
    }

    private readonly Scene _scene;
    private readonly LayoutProbe _probe;
    private readonly VertexLayout? _raw;
    private readonly List<Part> _parts = new();
    private readonly List<Part> _deforming = new();
    private readonly VertexFormat _format;
    private readonly EffectInstance[] _bandEffects;
    private readonly EffectInstance _lineEffect;
    private FrameCycle? _cycle;
    private bool _parallelMapOk = true;

    public CompactGpuMesh(Scene scene, LayoutProbe probe)
    {
        _scene = scene;
        _probe = probe;
        Mode = scene.Mode;
        _raw = probe.Position;
        if (_raw == null) Notes.Add("raw writing unavailable (position-only layout not recognised); used Revit's vertex streams instead");

        _format = new VertexFormat(VertexFormatBits.Position);
        _bandEffects = new EffectInstance[scene.Map.Bands];
        for (var b = 0; b < _bandEffects.Length; b++) _bandEffects[b] = Effect(scene.Map.BandColor(b));
        _lineEffect = Effect(Scene.LineColor);

        var sw = Stopwatch.StartNew();
        Build();
        UploadMs = sw.Elapsed.TotalMilliseconds;
    }

    private static EffectInstance Effect(Rgb c)
    {
        var e = new EffectInstance(VertexFormatBits.Position);
        e.SetColor(new Color(c.R, c.G, c.B));
        e.SetTransparency(0);
        return e;
    }

    public FillMode Mode { get; }
    public int Version => _scene.Version;
    public double UploadMs { get; }
    public int TriangleChunks { get; private set; }
    public int FramesPerCycle { get; private set; } = 1;
    public int StoredFrames { get; private set; } = 1;
    public double MovedWholePercent { get; private set; }
    public long GraphicsBytes { get; private set; }
    public List<string> Notes { get; } = new();

    public bool IsValid()
    {
        if (!_format.IsValid() || !_lineEffect.IsValid()) return false;
        foreach (var e in _bandEffects) if (!e.IsValid()) return false;
        foreach (var p in _parts)
        {
            foreach (var f in p.Frames) if (!f.IsValid()) return false;
            foreach (var b in p.Bands) if (!b.IsValid()) return false;
            if (p.Lines != null && !p.Lines.IsValid()) return false;
        }
        return true;
    }

    private void Build()
    {
        var layout = _scene.Compact();
        TriangleChunks = layout.TrianglePartCount;
        MovedWholePercent = layout.MovedWholePercent;

        var stored = 1;
        if (Mode == FillMode.PreuploadedLean && _scene.Shape != null)
        {
            var perFrame = layout.DeformingFrameBytes;
            var maxStored = perFrame == 0 ? int.MaxValue : (int)Math.Min(int.MaxValue, _scene.PreuploadBudgetBytes / perFrame);
            _cycle = FrameCycle.Largest(Math.Max(4, _scene.PreuploadFrames), maxStored);
            if (_cycle == null) Notes.Add("pre-made frames would not fit the memory budget; drew one static frame");
            else
            {
                stored = _cycle.StoredFrames;
                FramesPerCycle = _cycle.FramesPerCycle;
                if (_cycle.FramesPerCycle < _scene.PreuploadFrames) Notes.Add($"memory budget allowed a {_cycle.FramesPerCycle}-frame loop");
            }
        }
        StoredFrames = stored;

        foreach (var lp in layout.Parts) _parts.Add(MakePart(lp, lp.Deforms ? stored : 1));
        _deforming.AddRange(_parts.Where(p => p.Layout.Deforms));
        GraphicsBytes = layout.GraphicsBytes(stored);

        // Parts moved whole hold the unmoved mesh; the graphics card moves them on every draw.
        var whole = _parts.Where(p => !p.Layout.Deforms).ToList();
        if (whole.Count > 0) Write(whole, 0, 0f, moving: false);

        // Fill every stored frame once. RefillLean overwrites frame 0 again on every draw.
        for (var f = 0; f < stored; f++)
        {
            var factor = _cycle != null ? _cycle.FactorOfSlot(f) : Mode == FillMode.PreuploadedLean ? 1f : _scene.Factor();
            Fill(f, factor);
        }
    }

    private Part MakePart(CompactPart lp, int frames)
    {
        var bands = new IndexBuffer[lp.Triangles.Count];
        for (var b = 0; b < bands.Length; b++) bands[b] = Indices(lp.Triangles[b].Indices, triangles: true);
        var lines = lp.Lines.Length > 0 ? Indices(lp.Lines, triangles: false) : null;
        var floats = lp.VertexCount * CompactLayout.FloatsPerVertex;
        var vbs = new VertexBuffer[frames];
        for (var f = 0; f < frames; f++) vbs[f] = new VertexBuffer(floats);
        return new Part { Layout = lp, Frames = vbs, Bands = bands, Lines = lines };
    }

    private IndexBuffer Indices(ushort[] local, bool triangles)
    {
        var per = triangles ? IndexTriangle.GetSizeInShortInts() : IndexLine.GetSizeInShortInts();
        var vpp = triangles ? 3 : 2;
        var shorts = local.Length / vpp * per;
        var ib = new IndexBuffer(shorts);
        ib.Map(shorts);
        try
        {
            if (_probe.RawIndices && per == vpp)
            {
                RawVertexWriter.WriteIndices(RawVertexWriter.Shorts(ib.GetMappedHandle(), shorts), local);
            }
            else if (triangles)
            {
                var s = ib.GetIndexStreamTriangle();
                for (var i = 0; i < local.Length; i += 3) s.AddTriangle(new IndexTriangle(local[i], local[i + 1], local[i + 2]));
            }
            else
            {
                var s = ib.GetIndexStreamLine();
                for (var i = 0; i < local.Length; i += 2) s.AddLine(new IndexLine(local[i], local[i + 1]));
            }
        }
        finally
        {
            ib.Unmap();
        }
        return ib;
    }

    /// <summary>Writes the mesh moved by <paramref name="factor"/> into frame <paramref name="frame"/> of every deforming part.</summary>
    public void Fill(int frame, float factor)
    {
        if (_deforming.Count > 0) Write(_deforming, frame, factor, moving: _scene.Shape != null);
    }

    private void Write(List<Part> targets, int frame, float factor, bool moving)
    {
        var basePos = _scene.Mesh.Positions;
        var field = moving ? _scene.Shape!.Values : Array.Empty<float>();
        var k = _scene.Scale * factor;
        if (_raw != null && _parallelMapOk && targets.Count > 1 && TryWriteParallel(targets, frame, basePos, field, k)) return;
        foreach (var p in targets) WriteOne(p, frame, basePos, field, k);
    }

    /// <summary>
    /// Maps every target buffer on Revit's thread, writes them all at once on every processor core,
    /// then unmaps them. False, with nothing written, if Revit refuses to map several buffers at once.
    /// </summary>
    private bool TryWriteParallel(List<Part> targets, int frame, float[] basePos, float[] field, float k)
    {
        var handles = new IntPtr[targets.Count];
        var mapped = 0;
        try
        {
            try
            {
                for (var i = 0; i < targets.Count; i++)
                {
                    var vb = Buffer(targets[i], frame);
                    vb.Map(targets[i].Layout.VertexCount * CompactLayout.FloatsPerVertex);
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

            var raw = _raw!;
            System.Threading.Tasks.Parallel.For(0, targets.Count, i =>
            {
                var lp = targets[i].Layout;
                RawVertexWriter.WriteMoved(RawVertexWriter.Words(handles[i], lp.VertexCount * raw.WordsPerVertex), raw, lp.GlobalVertex, basePos, field, k,
                    Scene.FeetPerMetre);
            });
            return true;
        }
        finally
        {
            for (var i = 0; i < mapped; i++) Buffer(targets[i], frame).Unmap();
        }
    }

    private void WriteOne(Part p, int frame, float[] basePos, float[] field, float k)
    {
        var vb = Buffer(p, frame);
        var lp = p.Layout;
        var floats = lp.VertexCount * CompactLayout.FloatsPerVertex;
        vb.Map(floats);
        try
        {
            if (_raw != null)
            {
                RawVertexWriter.WriteMoved(RawVertexWriter.Words(vb.GetMappedHandle(), lp.VertexCount * _raw.WordsPerVertex), _raw, lp.GlobalVertex, basePos, field, k,
                    Scene.FeetPerMetre);
                return;
            }
            var s = vb.GetVertexStreamPosition();
            var moving = field.Length > 0;
            var f = Scene.FeetPerMetre;
            foreach (var g in lp.GlobalVertex)
            {
                var o = 3 * g;
                double x = basePos[o], y = basePos[o + 1], z = basePos[o + 2];
                if (moving) { x += k * field[o]; y += k * field[o + 1]; z += k * field[o + 2]; }
                s.AddVertex(new VertexPosition(new XYZ(x * f, y * f, z * f)));
            }
        }
        finally
        {
            vb.Unmap();
        }
    }

    private static VertexBuffer Buffer(Part p, int frame) => p.Frames[Math.Min(frame, p.Frames.Length - 1)];

    public int SlotOf(int loopFrame) => _cycle?.SlotOf(loopFrame) ?? 0;

    public float FactorOf(int loopFrame) => ModeAnimation.FrameFactor(loopFrame, FramesPerCycle);

    /// <summary>
    /// Submits stored frame <paramref name="frame"/> for drawing, with parts that move whole moved
    /// by the graphics card to shape factor <paramref name="factor"/>: each band's triangles in its
    /// colour, then the part's lines from the same vertices.
    /// </summary>
    public void Draw(int frame, float factor)
    {
        var feet = _scene.Scale * factor * Scene.FeetPerMetre;
        var moved = false;
        try
        {
            foreach (var p in _parts)
            {
                var lp = p.Layout;
                if (lp.Moves is { } m && !lp.Still)
                {
                    DrawContext.SetWorldTransform(Transform.CreateTranslation(new XYZ(m.X * feet, m.Y * feet, m.Z * feet)));
                    moved = true;
                }
                else if (moved)
                {
                    DrawContext.SetWorldTransform(Transform.Identity);
                    moved = false;
                }
                var vb = Buffer(p, frame);
                for (var b = 0; b < p.Bands.Length; b++)
                {
                    var bt = lp.Triangles[b];
                    DrawContext.FlushBuffer(vb, lp.VertexCount, p.Bands[b], bt.TriangleCount * IndexTriangle.GetSizeInShortInts(), _format, _bandEffects[bt.Band],
                        PrimitiveType.TriangleList, 0, bt.TriangleCount);
                }
                if (p.Lines != null)
                    DrawContext.FlushBuffer(vb, lp.VertexCount, p.Lines, lp.LineCount * IndexLine.GetSizeInShortInts(), _format, _lineEffect,
                        PrimitiveType.LineList, 0, lp.LineCount);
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
            foreach (var f in p.Frames) (f as IDisposable)?.Dispose();
            foreach (var b in p.Bands) (b as IDisposable)?.Dispose();
            (p.Lines as IDisposable)?.Dispose();
        }
        _parts.Clear();
        _deforming.Clear();
        (_format as IDisposable)?.Dispose();
        foreach (var e in _bandEffects) (e as IDisposable)?.Dispose();
        (_lineEffect as IDisposable)?.Dispose();
    }
}

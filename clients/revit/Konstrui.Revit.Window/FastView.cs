using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.DirectContext3D;
using Autodesk.Revit.DB.ExternalService;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using Konstrui.Display;
using Konstrui.Display.Gpu;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// Has the graphics card draw a <see cref="Drawing"/> in one of Revit's own views, among what Revit draws there, through
/// DirectContext3D. Nothing of it is in the file and no transaction is made for it, so there is nothing to undo and what there
/// is to redo stays. It shows on the screen and in exported pictures, not in print or PDF: Revit's own displays are for paper.
/// Revit calls <see cref="RenderScene"/> whenever a view redraws, at times on a thread of its own.
/// </summary>
internal sealed class FastView : IDirectContext3DServer
{
    // One for each open file, as each has views of its own.
    private readonly Guid Id = Guid.NewGuid();

    /// <summary>What is drawn, and where. Never changed: another takes its place.</summary>
    private sealed record Shot(Drawing Drawing, Document File, ElementId View, bool Moving, long Since)
    {
        public float Share => !Drawing.CanMove ? 0 : Moving ? (float)Drawing.Swing(Stopwatch.GetElapsedTime(Since).TotalSeconds) : 1;
    }

    private readonly LayoutProbe _probe = new();
    private readonly object _using = new(); // held while a draw uses the buffers
    private volatile Shot? _scene;
    private Buffers? _buffers;
    private volatile bool _letGo;
    private bool _registered;
    private long _draws, _lastDraw;

    /// <summary>What went wrong in a draw. Drawing stops until something else is shown: Revit must not be troubled at every frame.</summary>
    public string? Problem { get; private set; }

    /// <summary>Draws so far, for measuring.</summary>
    internal long Draws => Interlocked.Read(ref _draws);
    internal double LastMs { get; private set; }
    /// <summary>How long putting the last drawing in graphics memory took.</summary>
    internal double LoadMs { get; private set; }

    /// <summary>Whether the view can have it: Revit's model views, in perspective or not.</summary>
    public static bool Suits(View? v) => v is { IsTemplate: false } and (View3D or ViewPlan or ViewSection);

    public bool IsMoving => _scene is { Moving: true, Drawing.CanMove: true } && Problem == null;

    public void Show(View view, Drawing drawing, bool moving)
    {
        Register();
        Problem = null;
        // A change of colour or size goes on swinging from where it is.
        _scene = new(drawing, view.Document, view.Id, moving, _scene is { Moving: true } was ? was.Since : Stopwatch.GetTimestamp());
    }

    public void Clear()
    {
        _scene = null;
        LetGo();
    }

    /// <summary>Whether something is on show in this view.</summary>
    public bool IsOn(Document file, ElementId view) => _scene is { } s && s.View == view && s.File.IsValidObject && s.File.Equals(file);

    // ---------- What Revit asks ----------

    public Guid GetServerId() => Id;
    public ExternalServiceId GetServiceId() => ExternalServices.BuiltInExternalServices.DirectContext3DService;
    public string GetName() => "Konstrui results";
    public string GetVendorId() => "KONSTRUI";
    public string GetDescription() => "Draws analysis results in Revit's views.";
    public string GetApplicationId() => "";
    public string GetSourceId() => "";
    public bool UsesHandles() => false;
    public bool UseInTransparentPass(View view) => true;

    public bool CanExecute(View view)
    {
        try { return Problem == null && IsOn(view.Document, view.Id); }
        catch (Autodesk.Revit.Exceptions.ApplicationException) { return false; }
    }

    public Outline? GetBoundingBox(View view)
    {
        if (_scene is not { Drawing: { IsEmpty: false, Bounds: var (low, high) } }) return null;
        const double feet = 1 / 0.3048;
        return new Outline(new XYZ(low.X * feet, low.Y * feet, low.Z * feet), new XYZ(high.X * feet, high.Y * feet, high.Z * feet));
    }

    public void RenderScene(View view, DisplayStyle displayStyle)
    {
        lock (_using)
        {
            if (_scene is { } scene && Problem == null)
                try
                {
                    var clock = Stopwatch.GetTimestamp();
                    _probe.Run();
                    if (_buffers == null || _buffers.Of != scene.Drawing || !_buffers.IsValid)
                    {
                        _buffers?.Dispose();
                        _buffers = null;
                        _buffers = new Buffers(scene.Drawing, _probe);
                        LoadMs = Stopwatch.GetElapsedTime(clock).TotalMilliseconds;
                    }
                    var glass = DrawContext.IsTransparentPass();
                    if (!glass) _buffers.Move(scene.Share);
                    _buffers.Draw(glass);
                    if (!glass) { Interlocked.Increment(ref _draws); LastMs = Stopwatch.GetElapsedTime(clock).TotalMilliseconds; }
                }
                catch (Exception ex)
                {
                    Problem = ex.Message;
                    ViewerLog.Write("drawing in Revit's view: " + ex);
                    _buffers?.Dispose();
                    _buffers = null;
                }
        }
        if (_letGo) LetGo(); // asked for while this was drawing
    }

    /// <summary>Drops the buffers. If a draw is using them it does so itself when it ends: Revit's two threads can be waiting for each other, so this never waits.</summary>
    private void LetGo()
    {
        _letGo = true;
        if (!Monitor.TryEnter(_using)) return;
        try
        {
            _letGo = false;
            if (_scene != null) return; // something else is on show by now, and replaces them
            _buffers?.Dispose();
            _buffers = null;
        }
        finally { Monitor.Exit(_using); }
    }

    // ---------- In and out of Revit ----------

    private static MultiServerService Service => (MultiServerService)ExternalServiceRegistry.GetService(ExternalServices.BuiltInExternalServices.DirectContext3DService);

    private void Register()
    {
        if (_registered) return;
        var service = Service;
        service.AddServer(this);
        var active = service.GetActiveServerIds();
        if (!active.Contains(Id)) active.Add(Id);
        service.SetActiveServers(active);
        _registered = true;
    }

    public void Leave()
    {
        Clear();
        if (!_registered) return;
        _registered = false;
        var active = Service.GetActiveServerIds();
        active.Remove(Id);
        Service.SetActiveServers(active);
        Service.RemoveServer(Id);
    }

    // ---------- Moving ----------

    /// <summary>
    /// Called by Revit when it has nothing else to do: draws the next moment, and asks to be called again at once. No more than sixty times
    /// a second, so that the computer has something left for other work.
    /// </summary>
    public void Idle(UIApplication ui, IdlingEventArgs e)
    {
        if (!IsMoving || _scene is not { } s || ui.ActiveUIDocument is not { } front || !IsOn(front.Document, front.ActiveView.Id) || !s.File.IsValidObject) return;
        e.SetRaiseWithoutDelay();
        var wait = 16 - Stopwatch.GetElapsedTime(_lastDraw).TotalMilliseconds;
        if (wait > 1) Thread.Sleep((int)wait);
        _lastDraw = Stopwatch.GetTimestamp();
        front.RefreshActiveView();
    }

    // ---------- In graphics memory ----------

    private sealed class Buffers : IDisposable
    {
        private const float Feet = (float)(1 / 0.3048);

        private sealed record Part(DrawnLayer Layer, MeshChunk Chunk, VertexBuffer Corners, IndexBuffer Indices, int Shorts, uint[]? Packed, float[]? Now);

        private readonly List<Part> _parts = new();
        private readonly VertexLayout? _layout;
        private readonly VertexFormat _format = new(VertexFormatBits.PositionColored);
        private readonly EffectInstance _effect = new(VertexFormatBits.PositionColored);
        private readonly int _size = VertexPositionColored.GetSizeInFloats();
        private float _share = float.NaN;

        public Drawing Of { get; }

        public bool IsValid => _format.IsValid() && _effect.IsValid() && _parts.TrueForAll(p => p.Corners.IsValid() && p.Indices.IsValid());

        public Buffers(Drawing of, LayoutProbe probe)
        {
            (Of, _layout) = (of, probe.PositionColored);
            foreach (var layer in of.Layers)
            {
                var packed = _layout == null ? null : layer.Colours.Select(c => _layout.Pack(c.R, c.G, c.B, layer.Transparency)).ToArray();
                var now = layer.Moves == null ? null : new float[layer.At.Length]; // shared by the layer's parts
                foreach (var chunk in MeshChunker.Split(layer.Indices, layer.Lines ? 2 : 3, layer.Colours.Length))
                {
                    var shorts = chunk.PrimitiveCount * (layer.Lines ? IndexLine.GetSizeInShortInts() : IndexTriangle.GetSizeInShortInts());
                    var indices = new IndexBuffer(shorts);
                    indices.Map(shorts);
                    try
                    {
                        // Written as they lie in memory: a building of thousands of members has a million triangles, and an object for each takes seconds.
                        if (probe.RawIndices && shorts == chunk.LocalIndices.Length) RawVertexWriter.WriteIndices(RawVertexWriter.Shorts(indices.GetMappedHandle(), shorts), chunk.LocalIndices);
                        else if (layer.Lines) { var s = indices.GetIndexStreamLine(); for (var i = 0; i < chunk.LocalIndices.Length; i += 2) s.AddLine(new(chunk.LocalIndices[i], chunk.LocalIndices[i + 1])); }
                        else { var s = indices.GetIndexStreamTriangle(); for (var i = 0; i < chunk.LocalIndices.Length; i += 3) s.AddTriangle(new(chunk.LocalIndices[i], chunk.LocalIndices[i + 1], chunk.LocalIndices[i + 2])); }
                    }
                    finally { indices.Unmap(); }
                    var part = new Part(layer, chunk, new VertexBuffer(chunk.VertexCount * _size), indices, shorts, packed, now);
                    _parts.Add(part);
                    if (now == null) Write(part, layer.At);
                }
            }
        }

        /// <summary>Puts what moves where it is at this share of its movement.</summary>
        public void Move(float share)
        {
            if (share == _share) return;
            _share = share;
            float[]? done = null;
            foreach (var p in _parts)
            {
                if (p.Now is not { } now) continue;
                if (done != now)
                {
                    var (at, by) = (p.Layer.At, p.Layer.Moves!);
                    const int piece = 1 << 15;
                    Parallel.For(0, (now.Length + piece - 1) / piece, k => { for (int i = k * piece, end = Math.Min(now.Length, i + piece); i < end; i++) now[i] = at[i] + share * by[i]; });
                    done = now;
                }
                Write(p, now);
            }
        }

        private void Write(Part p, float[] at)
        {
            var floats = p.Chunk.VertexCount * _size;
            p.Corners.Map(floats);
            try
            {
                if (_layout != null) { RawVertexWriter.Write(RawVertexWriter.Words(p.Corners.GetMappedHandle(), floats), _layout, p.Chunk.GlobalVertex, at, Feet, (0, 0, 0), ReadOnlySpan<float>.Empty, p.Packed); return; }
                var s = p.Corners.GetVertexStreamPositionColored(); // a Revit that lays corners out in some other way: slower, and right
                foreach (var v in p.Chunk.GlobalVertex) s.AddVertex(new(new XYZ(at[3 * v] * Feet, at[3 * v + 1] * Feet, at[3 * v + 2] * Feet), new ColorWithTransparency(p.Layer.Colours[v].R, p.Layer.Colours[v].G, p.Layer.Colours[v].B, p.Layer.Transparency)));
            }
            finally { p.Corners.Unmap(); }
        }

        public void Draw(bool glass)
        {
            foreach (var p in _parts)
            {
                if (p.Layer.Transparency > 0 != glass) continue;
                DrawContext.FlushBuffer(p.Corners, p.Chunk.VertexCount, p.Indices, p.Shorts, _format, _effect, p.Layer.Lines ? PrimitiveType.LineList : PrimitiveType.TriangleList, 0, p.Chunk.PrimitiveCount);
                if (DrawContext.IsInterrupted()) return;
            }
        }

        public void Dispose()
        {
            foreach (var p in _parts) { (p.Corners as IDisposable)?.Dispose(); (p.Indices as IDisposable)?.Dispose(); }
            _parts.Clear();
            (_format as IDisposable)?.Dispose();
            (_effect as IDisposable)?.Dispose();
        }
    }
}

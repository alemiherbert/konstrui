using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.DirectContext3D;
using Autodesk.Revit.DB.ExternalService;
using Konstrui.Display.Gpu;

namespace Konstrui.Revit.DisplayBench;

/// <summary>Told about every draw, for the speed test.</summary>
internal interface IFrameObserver
{
    void OnFrame(double startMs, double renderMs, double fillMs, string viewType);
}

/// <summary>
/// Draws the current <see cref="Scene"/> into Revit's views through DirectContext3D. Revit calls
/// <see cref="RenderScene"/> each time a view redraws, and may do so on a thread of its own while the
/// add-in runs on the main one. The geometry is not part of the model and is never saved.
/// </summary>
internal sealed class MeshServer : IDirectContext3DServer
{
    public static readonly Guid Id = new("8d3c3a52-6b0e-4a63-a1c4-2f7f9e1d4b70");

    private readonly LayoutProbe _probe = new();
    private readonly object _drawing = new(); // held while a draw uses the buffers
    private volatile Scene? _scene;
    private volatile IGpuMesh? _gpu;
    private volatile bool _releaseAsked;
    private long _frameCount;
    private volatile bool _isDrawing;

    /// <summary>The scene to draw, or null to draw nothing. Takes effect on the next redraw.</summary>
    public Scene? Scene
    {
        get => _scene;
        set { _scene = value; LastError = null; }
    }

    public IFrameObserver? Observer { get; set; }

    /// <summary>The live frame-rate log.</summary>
    public LiveFpsLog Live { get; } = new();

    /// <summary>The last failure inside a draw; drawing stops until a new scene is set.</summary>
    public string? LastError { get; private set; }

    /// <summary>Draws since start-up (all views).</summary>
    public long FrameCount => Interlocked.Read(ref _frameCount);

    /// <summary>True while a draw is running, which includes loading a new mesh.</summary>
    public bool IsDrawing => _isDrawing;

    /// <summary>The thread Revit last drew on; 0 before the first draw.</summary>
    public int DrawThreadId { get; private set; }

    public IGpuMesh? Gpu => _gpu;

    /// <summary>Times the graphics buffers were built since start-up.</summary>
    public int Builds { get; private set; }

    /// <summary>Times Revit dropped the buffers (a graphics state change) and they were built again.</summary>
    public int Lost { get; private set; }
    public string LayoutReport => _probe.Report;

    // IExternalServer
    public Guid GetServerId() => Id;
    public ExternalServiceId GetServiceId() => ExternalServices.BuiltInExternalServices.DirectContext3DService;
    public string GetName() => "Konstrui display";
    public string GetVendorId() => "KONSTRUI";
    public string GetDescription() => "Draws Konstrui meshes, deflected shapes and mode animations.";

    // IDirectContext3DServer
    public string GetApplicationId() => "";
    public string GetSourceId() => "";
    public bool UsesHandles() => false;
    public bool UseInTransparentPass(View view) => false;
    public bool CanExecute(View view) => _scene != null && LastError == null;

    public Outline? GetBoundingBox(View view)
    {
        var s = _scene;
        if (s == null) return null;
        var b = s.BoundsFeet();
        return new Outline(new XYZ(b.MinX, b.MinY, b.MinZ), new XYZ(b.MaxX, b.MaxY, b.MaxZ));
    }

    public void RenderScene(View view, DisplayStyle displayStyle)
    {
        lock (_drawing)
        {
            _isDrawing = true;
            try { Render(view); }
            finally { _isDrawing = false; }
        }
        if (_releaseAsked) ReleaseBuffers(); // asked for while this draw was running
    }

    private void Render(View view)
    {
        DrawThreadId = Environment.CurrentManagedThreadId;
        var start = Stopwatch.GetTimestamp();
        var scene = _scene;
        if (scene == null || LastError != null) return;
        double fillMs = 0;
        try
        {
            if (DrawContext.IsTransparentPass()) return;
            if (BenchPlan.Raw(scene.Mode)) _probe.Run();

            if (_gpu == null || _gpu.Version != scene.Version || !_gpu.IsValid())
            {
                if (_gpu != null && _gpu.Version == scene.Version) Lost++;
                _gpu?.Dispose();
                _gpu = null;
                Live.Note($"loading: {scene.Title} ...");
                _gpu = BenchPlan.Lean(scene.Mode) ? new CompactGpuMesh(scene, _probe) : new GpuMesh(scene, _probe);
                Builds++;
                Live.Note($"loaded in {_gpu.UploadMs / 1000:0.0} s");
            }

            var frame = 0;
            var factor = scene.Factor();
            if (scene.Animate)
            {
                if (BenchPlan.RefillsEveryFrame(scene.Mode))
                {
                    var f0 = Stopwatch.GetTimestamp();
                    _gpu.Fill(0, factor);
                    fillMs = Stopwatch.GetElapsedTime(f0).TotalMilliseconds;
                }
                else if (BenchPlan.Preuploads(scene.Mode))
                {
                    if (_gpu.FramesPerCycle > 1)
                    {
                        var loopFrame = scene.Animation.FrameIndex(scene.Elapsed, _gpu.FramesPerCycle);
                        frame = _gpu.SlotOf(loopFrame);
                        factor = _gpu.FactorOf(loopFrame);
                    }
                    else factor = 1f; // fell back to one held frame: keep parts moved whole with it
                }
            }
            _gpu.Draw(frame, factor);
        }
        catch (Exception ex)
        {
            LastError = $"{ex.GetType().Name}: {ex.Message}";
            Live.Note("drawing stopped: " + LastError);
            _gpu?.Dispose();
            _gpu = null;
            return;
        }
        Interlocked.Increment(ref _frameCount);
        var renderMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var viewType = view.GetType().Name;
        Live.Draw(scene, renderMs, fillMs, viewType);
        Observer?.OnFrame(start * 1000.0 / Stopwatch.Frequency, renderMs, fillMs, viewType);
    }

    /// <summary>
    /// Drops the graphics buffers (they are rebuilt on the next draw). If a draw is using them on
    /// Revit's drawing thread, that draw drops them when it ends; this never waits for it, because
    /// Revit's main thread and drawing thread can be waiting for each other.
    /// </summary>
    public void ReleaseBuffers()
    {
        _releaseAsked = true;
        if (!Monitor.TryEnter(_drawing)) return;
        try
        {
            _releaseAsked = false;
            _gpu?.Dispose();
            _gpu = null;
        }
        finally
        {
            Monitor.Exit(_drawing);
        }
    }

    public static void Register(MeshServer server)
    {
        var service = (MultiServerService)ExternalServiceRegistry.GetService(ExternalServices.BuiltInExternalServices.DirectContext3DService);
        service.AddServer(server);
        var active = service.GetActiveServerIds();
        if (!active.Contains(Id)) active.Add(Id);
        service.SetActiveServers(active);
    }

    public static void Unregister()
    {
        var service = ExternalServiceRegistry.GetService(ExternalServices.BuiltInExternalServices.DirectContext3DService) as MultiServerService;
        if (service == null || !service.IsRegisteredServerId(Id)) return;
        var active = service.GetActiveServerIds();
        active.Remove(Id);
        service.SetActiveServers(active);
        service.RemoveServer(Id);
    }
}

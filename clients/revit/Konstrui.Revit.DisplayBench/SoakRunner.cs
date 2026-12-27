using System.Diagnostics;
using System.Globalization;
using System.Text;
using Konstrui.Display;
using Konstrui.Display.Gpu;

namespace Konstrui.Revit.DisplayBench;

/// <summary>A long-running job driven one step per Revit idle tick: the speed test or the soak test.</summary>
internal interface IRun
{
    /// <summary>Does one step. Returns true while the run should keep going.</summary>
    bool Step(Action refresh);

    /// <summary>Stops early, keeping and saving what was measured.</summary>
    void Stop();

    /// <summary>Shows the end-of-run dialog.</summary>
    void ShowResults();
}

/// <summary>
/// The soak test: one big animated mesh for a long time, its graphics buffers thrown away and built
/// again every <see cref="SoakPlan.RebuildEvery"/> with the next fill mode, and memory and frame
/// rate written down every second. Memory that climbs from one rebuild to the next is a leak.
/// </summary>
internal sealed class SoakRunner : IRun, IFrameObserver
{
    private readonly MeshServer _server;
    private readonly SoakPlan _plan;
    private readonly SoakRecorder _recorder = new();
    private readonly GpuProcessMemory _gpuMemory = new();
    private readonly Stopwatch _clock = new();
    private SyntheticBuilding? _building;
    private NodalField? _shape;
    private float _scale;
    private int _build = -1;
    private bool _settled;
    private int _buildsAtStart, _lostAtStart;
    private long _framesAtLastRefresh;

    public SoakRunner(MeshServer server, SoakPlan plan, string revitVersion, GraphicsCard.Info? card)
    {
        _server = server;
        _plan = plan;
        RevitVersion = revitVersion;
        Card = card;
    }

    public string RevitVersion { get; }
    public GraphicsCard.Info? Card { get; }
    public bool Finished { get; private set; }
    public string? ResultsPath { get; private set; }
    public string? WriteError { get; private set; }

    public void OnFrame(double startMs, double renderMs, double fillMs, string viewType) => _recorder.Draw(renderMs, fillMs);

    public bool Step(Action refresh)
    {
        if (Finished) return false;
        if (_building == null)
        {
            _building = SyntheticBuilding.WithAboutTriangles(_plan.TargetTriangles);
            _shape = _plan.Shape == BenchShape.SwayAndSag ? _building.SwayAndSagShape() : _building.SwayShape();
            _scale = Deformation.SuggestScale(_building.Mesh, _shape);
            _buildsAtStart = _server.Builds;
            _lostAtStart = _server.Lost;
            _framesAtLastRefresh = _server.FrameCount;
            _server.Observer = this;
            _clock.Start();
        }

        var elapsed = _clock.Elapsed;
        if (elapsed >= _plan.Duration || _server.LastError != null)
        {
            if (_server.LastError != null) _recorder.Note("drawing stopped: " + _server.LastError);
            Finish();
            return false;
        }

        var build = _plan.BuildAt(elapsed);
        var mode = _plan.ModeOf(Math.Max(0, build));
        if (build != _build)
        {
            if (_build >= 0 && !_settled) _recorder.Note($"build {_build} ended before it settled");
            _build = build;
            _settled = false;
            // A new scene throws the old buffers away and builds new ones on the next draw.
            _server.Scene = new Scene(_building!.Mesh, _shape, _scale, animate: true, mode, $"Soak test, build {build + 1}, {mode}",
                _plan.PreuploadFramesPerCycle, _plan.PreuploadBudgetBytes);
            _recorder.Note($"build {build + 1}: {mode}");
        }
        else if (!_settled && elapsed - TimeSpan.FromTicks(_plan.RebuildEvery.Ticks * build) >= _plan.RebuildEvery * 0.8)
        {
            // Once per build, with its buffers loaded and drawn for a while: collect garbage, then read memory.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            _recorder.Settled(build, mode, Memory());
            _settled = true;
        }

        _recorder.Tick((int)elapsed.TotalSeconds, build, mode, Memory(), _server.Builds - _buildsAtStart, _server.Lost - _lostAtStart);
        refresh();
        // A refresh that drew nothing (Revit was still busy with the last frame) is not a screen update.
        var frames = _server.FrameCount;
        if (frames != _framesAtLastRefresh)
        {
            _framesAtLastRefresh = frames;
            _recorder.ScreenUpdate();
        }
        return true;
    }

    private MemorySample Memory()
    {
        double priv;
        using (var p = Process.GetCurrentProcess()) priv = p.PrivateMemorySize64 / 1048576.0;
        var (ded, shared) = _gpuMemory.Read();
        var gpu = _server.Gpu;
        var buffers = gpu != null && gpu.Version == _server.Scene?.Version ? gpu.GraphicsBytes / 1048576.0 : double.NaN;
        return new MemorySample(priv, GC.GetTotalMemory(false) / 1048576.0, ded, shared, buffers);
    }

    public void Stop()
    {
        if (Finished) return;
        _recorder.Note("stopped before the end");
        Finish();
    }

    private void Finish()
    {
        if (Finished) return;
        // Close the last second.
        _recorder.Tick((int)_clock.Elapsed.TotalSeconds + 1, Math.Max(0, _build), _plan.ModeOf(Math.Max(0, _build)), Memory(),
            _server.Builds - _buildsAtStart, _server.Lost - _lostAtStart);
        Finished = true;
        _server.Observer = null;
        _server.Scene = null;
        _server.ReleaseBuffers();
        _building = null;
        _shape = null;
        _gpuMemory.Dispose();
        try { ResultsPath = Write(); }
        catch (Exception ex) { ResultsPath = null; WriteError = ex.Message; }
    }

    private string Write()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Konstrui");
        Directory.CreateDirectory(dir);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var csv = Path.Combine(dir, $"display-soak-{stamp}.csv");
        File.WriteAllText(csv, _recorder.Csv());

        var about = new StringBuilder();
        about.AppendLine($"Konstrui display soak test, {DateTime.Now:yyyy-MM-dd HH:mm}");
        about.AppendLine($"Revit: {RevitVersion}");
        about.AppendLine($"Windows: {Environment.OSVersion.VersionString}, .NET {Environment.Version}, {Environment.ProcessorCount} logical processors");
        about.AppendLine($"Graphics card: {GraphicsCard.Describe(Card)}");
        about.AppendLine($"Vertex layout: {_server.LayoutReport}");
        about.AppendLine($"Plan: about {_plan.TargetTriangles:N0} triangles, {_plan.Shape}, {_plan.Duration.TotalMinutes:0} min, rebuilt every {_plan.RebuildEvery.TotalSeconds:0} s, " +
                         $"modes {string.Join(", ", _plan.Modes)}; pre-made frames up to {_plan.PreuploadFramesPerCycle}, budget {_plan.PreuploadBudgetBytes >> 20} MB");
        about.AppendLine($"Ran {_clock.Elapsed.TotalMinutes:0.0} min");
        about.AppendLine();
        about.Append(_recorder.Summary());
        File.WriteAllText(Path.Combine(dir, $"display-soak-{stamp}-about.txt"), about.ToString());
        return csv;
    }

    public void ShowResults()
    {
        var d = new Autodesk.Revit.UI.TaskDialog("Konstrui soak test")
        {
            MainInstruction = _clock.Elapsed >= _plan.Duration ? "Soak test finished" : $"Soak test stopped after {_clock.Elapsed.TotalMinutes:0.0} minutes",
            MainContent = _recorder.Summary(),
            FooterText = ResultsPath != null ? "Results saved to " + ResultsPath : "Results could not be saved: " + WriteError,
        };
        d.Show();
    }
}

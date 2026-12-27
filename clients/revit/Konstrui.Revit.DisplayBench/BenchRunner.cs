using System.Diagnostics;
using System.Globalization;
using System.Text;
using Konstrui.Display;
using Konstrui.Display.Gpu;

namespace Konstrui.Revit.DisplayBench;

/// <summary>
/// Runs the speed test one step per Revit idle tick: for each mesh size and fill mode, show the
/// animated mesh, throw away a few warm-up frames, then time a run of frames.
/// </summary>
internal sealed class BenchRunner : IRun, IFrameObserver
{
    private enum Phase { Start, Warmup, Measure }

    // Revit can draw (OnFrame) on its own thread while Step runs on the main one. Never held during a
    // refresh: the main thread waits there for the drawing thread, which needs this lock to finish.
    private readonly object _gate = new();
    private readonly string _stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
    private readonly MeshServer _server;
    private readonly BenchPlan _plan;
    private readonly IReadOnlyList<BenchCase> _cases;
    private readonly Dictionary<int, SyntheticBuilding> _buildings = new();
    private readonly List<CaseRecorder> _done = new();
    private readonly List<string> _frameRows = new();
    private readonly Stopwatch _phaseClock = new();
    private readonly Stopwatch _total = Stopwatch.StartNew();
    private readonly GpuProcessMemory _gpuMemory = new();
    private int _caseIndex;
    private Phase _phase = Phase.Start;
    private long _framesAtPhaseStart, _framesAtLastRefresh;
    private CaseRecorder? _recorder;

    /// <summary>The graphics card found at start, for the results.</summary>
    public GraphicsCard.Info? Card { get; init; }

    public BenchRunner(MeshServer server, BenchPlan plan, string revitVersion)
    {
        _server = server;
        _plan = plan;
        _cases = plan.Cases();
        RevitVersion = revitVersion;
    }

    public string RevitVersion { get; }
    public bool Finished { get; private set; }
    public string? ResultsPath { get; private set; }
    public IReadOnlyList<CaseRecorder> Results => _done;
    public int CaseCount => _cases.Count;
    public int CaseIndex => _caseIndex;

    /// <summary>No frames for this long means Revit is not drawing us (for example, no view is open).</summary>
    private static readonly TimeSpan Stall = TimeSpan.FromSeconds(20);

    public void OnFrame(double startMs, double renderMs, double fillMs, string viewType)
    {
        lock (_gate)
        {
            if (_recorder == null) return;
            _recorder.Frame(startMs, renderMs, fillMs, viewType);
            _frameRows.Add(string.Join(",", _recorder.Case.TargetTriangles, _recorder.Case.Mode, _recorder.Case.Shape, _recorder.Frames,
                F(startMs), F(renderMs), F(fillMs), viewType));
        }
    }

    /// <summary>Does one step. Returns true while the test should keep going.</summary>
    public bool Step(Action refresh)
    {
        lock (_gate)
        {
            Advance();
            if (Finished) return false;
        }

        var t = Stopwatch.GetTimestamp();
        refresh();
        var end = Stopwatch.GetTimestamp();
        // A refresh that drew nothing (Revit was still busy with the last frame) is not a screen update.
        var frames = _server.FrameCount;
        if (frames != _framesAtLastRefresh)
        {
            _framesAtLastRefresh = frames;
            lock (_gate) _recorder?.Refresh(Stopwatch.GetElapsedTime(t, end).TotalMilliseconds, end * 1000.0 / Stopwatch.Frequency);
        }
        return true;
    }

    private void Advance()
    {
        if (Finished) return;
        var @case = _cases[_caseIndex];
        switch (_phase)
        {
            case Phase.Start:
            {
                if (!_buildings.TryGetValue(@case.TargetTriangles, out var sb))
                {
                    // Cases come size by size: let the last size's building go before making the next one.
                    _server.Scene = null;
                    _server.ReleaseBuffers();
                    _buildings.Clear();
                    _buildings[@case.TargetTriangles] = sb = SyntheticBuilding.WithAboutTriangles(@case.TargetTriangles);
                }
                var shape = @case.Shape == BenchShape.SwayAndSag ? sb.SwayAndSagShape() : sb.SwayShape();
                var scale = Deformation.SuggestScale(sb.Mesh, shape);
                _server.Observer = null;
                _server.Scene = new Scene(sb.Mesh, shape, scale, animate: true, @case.Mode, $"Speed test {@case.TargetTriangles:N0} triangles, {@case.Label}",
                    _plan.PreuploadFramesPerCycle, _plan.PreuploadBudgetBytes);
                _recorder = null; // nothing is recorded during warm-up
                _pending = new CaseRecorder(@case) { Triangles = sb.Mesh.TriangleCount, Nodes = sb.Mesh.NodeCount };
                _phase = Phase.Warmup;
                _framesAtPhaseStart = _server.FrameCount;
                _phaseClock.Restart();
                break;
            }
            case Phase.Warmup:
            {
                var frames = _server.FrameCount - _framesAtPhaseStart;
                if (_server.LastError != null) { FinishCase($"failed: {_server.LastError}"); break; }
                if (frames >= _plan.WarmupFrames || (frames > 0 && _phaseClock.Elapsed > _plan.WarmupTimeLimit))
                {
                    _recorder = _pending;
                    _server.Observer = this;
                    _phase = Phase.Measure;
                    _framesAtPhaseStart = _server.FrameCount;
                    _phaseClock.Restart();
                }
                else if (frames == 0 && _phaseClock.Elapsed > Stall && !_server.IsDrawing)
                {
                    FinishCase("no frames drawn: is a 3D view open and active?");
                }
                break;
            }
            case Phase.Measure:
            {
                var r = _recorder!;
                if (_server.LastError != null) { FinishCase($"failed: {_server.LastError}"); break; }
                var enough = r.Frames >= _plan.MeasureFrames || (r.Frames >= 3 && _phaseClock.Elapsed > _plan.MeasureTimeLimit);
                if (enough) { FinishCase(null); break; }
                if (r.Frames == 0 && _phaseClock.Elapsed > Stall && !_server.IsDrawing) { FinishCase("no frames drawn while measuring"); break; }
                break;
            }
        }
    }

    private CaseRecorder? _pending;

    private void FinishCase(string? failure)
    {
        var r = _recorder ?? _pending!;
        _server.Observer = null;
        var gpu = _server.Gpu;
        if (gpu != null && gpu.Version == _server.Scene?.Version)
        {
            r.UploadMs = gpu.UploadMs;
            r.Chunks = gpu.TriangleChunks;
            r.PreuploadFrames = BenchPlan.Preuploads(gpu.Mode) ? gpu.StoredFrames : 0;
            r.MovedWholePercent = gpu.MovedWholePercent;
            r.BufferBytes = gpu.GraphicsBytes;
            if (BenchPlan.Preuploads(gpu.Mode) && gpu.StoredFrames != gpu.FramesPerCycle)
                r.Notes.Add($"{gpu.FramesPerCycle}-frame loop from {gpu.StoredFrames} stored frames");
            r.Notes.AddRange(gpu.Notes);
        }
        if (failure != null) r.Notes.Add(failure);
        using (var p = Process.GetCurrentProcess()) r.PrivateBytes = p.PrivateMemorySize64;
        r.ManagedBytes = GC.GetTotalMemory(false);
        (r.GpuDedicatedMb, r.GpuSharedMb) = _gpuMemory.Read();
        _done.Add(r);
        _recorder = null;
        _pending = null;
        Save(); // after every case, so a run that is cut short keeps what it measured

        // Free the buffers before the next case so memory numbers stay comparable.
        _server.Scene = null;
        _server.ReleaseBuffers();
        _caseIndex++;
        _phase = Phase.Start;
        if (_caseIndex >= _cases.Count) Finish();
    }

    /// <summary>Stops early, keeping what was measured.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (Finished) return;
            if (_recorder != null || _pending != null) FinishCase("stopped before the end");
            if (!Finished) Finish();
        }
    }

    private void Finish()
    {
        Finished = true;
        _server.Observer = null;
        _server.Scene = null;
        _server.ReleaseBuffers();
        _buildings.Clear();
        _gpuMemory.Dispose();
    }

    private void Save()
    {
        try { ResultsPath = Write(); WriteError = null; }
        catch (Exception ex) { WriteError = ex.Message; }
    }

    public string? WriteError { get; private set; }

    public void ShowResults()
    {
        var d = new Autodesk.Revit.UI.TaskDialog("Konstrui speed test")
        {
            MainInstruction = Results.Count == CaseCount ? "Speed test finished" : $"Speed test stopped after {Results.Count} of {CaseCount} cases",
            MainContent = Summary(),
            FooterText = ResultsPath != null ? "Results saved to " + ResultsPath : "Results could not be saved: " + WriteError,
        };
        d.Show();
    }

    private string Write()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Konstrui");
        Directory.CreateDirectory(dir);
        var stamp = _stamp;
        var summary = Path.Combine(dir, $"display-speed-test-{stamp}.csv");
        var sb = new StringBuilder();
        sb.AppendLine(CaseRecorder.CsvHeader);
        foreach (var r in _done) sb.AppendLine(r.CsvRow());
        File.WriteAllText(summary, sb.ToString());

        var frames = new StringBuilder();
        frames.AppendLine("target_triangles,mode,shape,frame,start_ms,render_ms,fill_ms,view");
        foreach (var row in _frameRows) frames.AppendLine(row);
        File.WriteAllText(Path.Combine(dir, $"display-speed-test-{stamp}-frames.csv"), frames.ToString());

        var about = new StringBuilder();
        about.AppendLine($"Konstrui display speed test, {DateTime.Now:yyyy-MM-dd HH:mm}");
        about.AppendLine($"Revit: {RevitVersion}");
        about.AppendLine($"Windows: {Environment.OSVersion.VersionString}, .NET {Environment.Version}, {Environment.ProcessorCount} logical processors");
        about.AppendLine($"Graphics card: {GraphicsCard.Describe(Card)}");
        about.AppendLine($"Vertex layout: {_server.LayoutReport}");
        about.AppendLine($"Threads: add-in on {Environment.CurrentManagedThreadId}, Revit draws on {_server.DrawThreadId}");
        about.AppendLine($"Cases finished: {_done.Count} of {_cases.Count}");
        about.AppendLine($"Total time: {_total.Elapsed.TotalSeconds:0} s");
        about.AppendLine($"Plan: sizes {string.Join(", ", _plan.Sizes)}; warm-up {_plan.WarmupFrames} frames; up to {_plan.MeasureFrames} frames or {_plan.MeasureTimeLimit.TotalSeconds:0} s per case; " +
                         $"pre-made frames up to {_plan.PreuploadFramesPerCycle}, budget {_plan.PreuploadBudgetBytes >> 20} MB");
        File.WriteAllText(Path.Combine(dir, $"display-speed-test-{stamp}-about.txt"), about.ToString());
        return summary;
    }

    /// <summary>A short summary for the end-of-test dialog: per size, screen updates per second in each mode.</summary>
    public string Summary()
    {
        var sb = new StringBuilder();
        foreach (var g in _done.GroupBy(r => r.Case.TargetTriangles))
        {
            var first = g.First();
            sb.AppendLine($"{first.Triangles:N0} triangles ({first.Nodes:N0} nodes):");
            foreach (var r in g)
            {
                var fps = r.ScreenFps;
                var note = r.Notes.Count > 0 ? "  (" + string.Join("; ", r.Notes) + ")" : "";
                sb.AppendLine($"   {r.Case.Label}: {(double.IsFinite(fps) ? fps.ToString("0.0", CultureInfo.InvariantCulture) + " fps" : "no frames")}, " +
                              $"draw {Ms(r.Render.Median)}, fill {Ms(r.Fill.Median)}{note}");
            }
        }
        return sb.ToString();
    }

    private static string Ms(double v) => double.IsFinite(v) ? v.ToString("0.0", CultureInfo.InvariantCulture) + " ms" : "-";
    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}

namespace Konstrui.Display.Gpu;

/// <summary>How the display gets the moving mesh onto the graphics card each frame.</summary>
public enum FillMode
{
    /// <summary>Buffers filled once; every frame only redraws. Measures the host's own redraw cost.</summary>
    Static,
    /// <summary>Every frame refills position + colour through the host's per-vertex stream objects.</summary>
    StreamRefill,
    /// <summary>Every frame refills position + colour by writing straight into mapped buffer memory.</summary>
    RawRefill,
    /// <summary>As <see cref="StreamRefill"/>, with normals recomputed and written for shading.</summary>
    StreamRefillShaded,
    /// <summary>As <see cref="RawRefill"/>, with normals recomputed and written for shading.</summary>
    RawRefillShaded,
    /// <summary>One set of buffers per animation frame, filled once; every frame picks a set.</summary>
    Preuploaded,
    /// <summary>As <see cref="RawRefill"/>, with the movement worked out by SIMD and written by every processor core.</summary>
    RawRefillParallel,
    /// <summary>
    /// Parts that move as a whole are stored once and moved by the graphics card; parts that do
    /// not move are never touched; only deforming parts are refilled, as <see cref="RawRefillParallel"/>.
    /// </summary>
    RefillLean,
    /// <summary>
    /// As <see cref="Preuploaded"/>, but frames that look the same are stored once and parts that
    /// move as a whole are stored once and moved by the graphics card.
    /// </summary>
    PreuploadedLean,
}

/// <summary>The movement animated in a speed-test case.</summary>
public enum BenchShape
{
    /// <summary>Every floor sways as a rigid plate (the best case for moving parts as a whole).</summary>
    Sway,
    /// <summary>The same sway with every slab sagging between columns, so every vertex moves differently.</summary>
    SwayAndSag,
}

/// <summary>One measured case: a mesh size and a fill mode.</summary>
public sealed record BenchCase(int TargetTriangles, FillMode Mode, BenchShape Shape = BenchShape.Sway)
{
    /// <summary>The mode, with the shape added when it is not the plain sway.</summary>
    public string Label => Shape == BenchShape.Sway ? Mode.ToString() : $"{Mode} ({Shape})";
}

/// <summary>The speed test's cases and limits.</summary>
public sealed class BenchPlan
{
    public static readonly int[] DefaultSizes = { 2_000, 20_000, 100_000, 500_000, 5_000_000 };

    public IReadOnlyList<int> Sizes { get; init; } = DefaultSizes;
    public IReadOnlyList<FillMode> Modes { get; init; } = Enum.GetValues<FillMode>();

    /// <summary>Frames drawn and thrown away before measuring each case.</summary>
    public int WarmupFrames { get; init; } = 10;

    /// <summary>Most frames measured per case.</summary>
    public int MeasureFrames { get; init; } = 180;

    /// <summary>Longest time spent measuring one case; slow cases stop early.</summary>
    public TimeSpan MeasureTimeLimit { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>Longest time spent warming up one case.</summary>
    public TimeSpan WarmupTimeLimit { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Animation frames per cycle for <see cref="FillMode.Preuploaded"/>.</summary>
    public int PreuploadFramesPerCycle { get; init; } = 24;

    /// <summary>Most memory the pre-made frames may take together.</summary>
    public long PreuploadBudgetBytes { get; init; } = 768L << 20;

    /// <summary>
    /// Largest mesh tried with the per-vertex stream modes. They took about 0.5 s per draw at
    /// 500,000 triangles and grow in step with the mesh, so at 5 million each draw would freeze the
    /// host for about 5 s.
    /// </summary>
    public int StreamRefillTriangleLimit { get; init; } = 1_000_000;

    /// <summary>Every case, sizes in order, each size through every mode that suits it (see <see cref="StreamRefillTriangleLimit"/>).</summary>
    /// <remarks>
    /// The lean modes run twice, once per <see cref="BenchShape"/>: with the plain sway every floor
    /// moves as a whole, and with the sag nothing does, so the pair shows the best and the worst case.
    /// </remarks>
    public IReadOnlyList<BenchCase> Cases() =>
        Sizes.SelectMany(s => Modes.Where(m => s <= StreamRefillTriangleLimit || !StreamRefills(m))
            .SelectMany(m => Lean(m) ? new[] { new BenchCase(s, m), new BenchCase(s, m, BenchShape.SwayAndSag) } : new[] { new BenchCase(s, m) })).ToArray();

    /// <summary>
    /// A memory budget for pre-made frames from the graphics card's own memory: a quarter of it,
    /// kept between 256 MB and 3 GB, leaving the rest to Revit and other programs. 768 MB when the
    /// card's memory is unknown (0 or less).
    /// </summary>
    public static long BudgetForGraphicsMemory(long dedicatedBytes) =>
        dedicatedBytes <= 0 ? 768L << 20 : Math.Clamp(dedicatedBytes / 4, 256L << 20, 3L << 30);

    /// <summary>
    /// How many pre-made frames fit the budget for a mesh, from 2 up to <see cref="PreuploadFramesPerCycle"/>;
    /// 0 when even 2 do not fit, and the case is skipped.
    /// </summary>
    public int PreuploadFrames(long vertexCount, int wordsPerVertex)
    {
        var perFrame = vertexCount * wordsPerVertex * 4L;
        if (perFrame <= 0) return 0;
        var fit = PreuploadBudgetBytes / perFrame;
        return fit < 2 ? 0 : (int)Math.Min(fit, PreuploadFramesPerCycle);
    }

    /// <summary>True for modes that write vertex data every frame.</summary>
    public static bool RefillsEveryFrame(FillMode m) => m is FillMode.StreamRefill or FillMode.RawRefill or FillMode.StreamRefillShaded or FillMode.RawRefillShaded
        or FillMode.RawRefillParallel or FillMode.RefillLean;

    /// <summary>True for modes that store pre-made frames.</summary>
    public static bool Preuploads(FillMode m) => m is FillMode.Preuploaded or FillMode.PreuploadedLean;

    /// <summary>True for modes that move rigid parts on the graphics card and store distinct frames once.</summary>
    public static bool Lean(FillMode m) => m is FillMode.RefillLean or FillMode.PreuploadedLean;

    /// <summary>True for modes that fill with SIMD on every processor core.</summary>
    public static bool FillsInParallel(FillMode m) => m is FillMode.RawRefillParallel or FillMode.RefillLean or FillMode.PreuploadedLean;

    /// <summary>True for modes that write every frame through the host's per-vertex objects.</summary>
    public static bool StreamRefills(FillMode m) => m is FillMode.StreamRefill or FillMode.StreamRefillShaded;

    /// <summary>True for modes that write normals.</summary>
    public static bool Shaded(FillMode m) => m is FillMode.StreamRefillShaded or FillMode.RawRefillShaded;

    /// <summary>True for modes that write straight into mapped memory.</summary>
    public static bool Raw(FillMode m) => m is FillMode.RawRefill or FillMode.RawRefillShaded or FillMode.Preuploaded
        or FillMode.RawRefillParallel or FillMode.RefillLean or FillMode.PreuploadedLean;
}

/// <summary>Collects one case's timings, frame by frame.</summary>
public sealed class CaseRecorder
{
    private readonly List<double> _interval = new(), _render = new(), _fill = new(), _refresh = new();
    private double _lastFrameStart = double.NaN;
    private double _firstRefreshEnd = double.NaN, _lastRefreshEnd = double.NaN;

    public CaseRecorder(BenchCase @case) => Case = @case;

    public BenchCase Case { get; }
    public int Frames => _render.Count;
    public double UploadMs { get; set; } = double.NaN;
    public int Triangles { get; set; }
    public int Nodes { get; set; }
    public int Chunks { get; set; }
    public int PreuploadFrames { get; set; }

    /// <summary>Share of vertices drawn from one stored copy moved as a whole (lean modes); NaN otherwise.</summary>
    public double MovedWholePercent { get; set; } = double.NaN;
    public long PrivateBytes { get; set; }
    public long ManagedBytes { get; set; }

    /// <summary>Bytes in the case's vertex and index buffers, as laid out.</summary>
    public long BufferBytes { get; set; }

    /// <summary>The card's own memory used by the whole process, in MB, with the case's buffers loaded; NaN when unknown.</summary>
    public double GpuDedicatedMb { get; set; } = double.NaN;

    /// <summary>System memory the card borrowed for the whole process, in MB; NaN when unknown.</summary>
    public double GpuSharedMb { get; set; } = double.NaN;
    public HashSet<string> ViewTypes { get; } = new(StringComparer.Ordinal);
    public List<string> Notes { get; } = new();

    /// <summary>One draw of the scene: when it started (ms on any steady clock), how long drawing and filling took.</summary>
    public void Frame(double startMs, double renderMs, double fillMs, string viewType)
    {
        if (!double.IsNaN(_lastFrameStart)) _interval.Add(startMs - _lastFrameStart);
        _lastFrameStart = startMs;
        _render.Add(renderMs);
        _fill.Add(fillMs);
        ViewTypes.Add(viewType);
    }

    /// <summary>One call asking the host to redraw: how long it took, and when it ended (ms on any steady clock).</summary>
    public void Refresh(double ms, double endMs)
    {
        _refresh.Add(ms);
        if (double.IsNaN(_firstRefreshEnd)) _firstRefreshEnd = endMs;
        _lastRefreshEnd = endMs;
    }

    /// <summary>
    /// Screen updates per second over the whole case: the frame rate the eye sees. The interval
    /// between draws reads higher, because Revit usually draws twice, close together, per update.
    /// NaN with fewer than 2 updates.
    /// </summary>
    public double ScreenFps => _refresh.Count >= 2 && _lastRefreshEnd > _firstRefreshEnd
        ? (_refresh.Count - 1) * 1000.0 / (_lastRefreshEnd - _firstRefreshEnd) : double.NaN;

    public TimingSummary Interval => TimingSummary.Of(_interval);
    public TimingSummary Render => TimingSummary.Of(_render);
    public TimingSummary Fill => TimingSummary.Of(_fill);
    public TimingSummary RefreshCall => TimingSummary.Of(_refresh);

    public IReadOnlyList<double> Intervals => _interval;
    public IReadOnlyList<double> RenderTimes => _render;
    public IReadOnlyList<double> FillTimes => _fill;

    public static string CsvHeader =>
        "target_triangles,mode,shape,triangles,nodes,chunks,frames,screen_fps,draw_fps,interval_median_ms,interval_p95_ms,render_median_ms,render_p95_ms," +
        "fill_median_ms,fill_p95_ms,refresh_call_median_ms,upload_ms,preupload_frames,moved_whole_pct,private_mb,managed_mb,buffers_mb,gpu_dedicated_mb,gpu_shared_mb,views,notes";

    public string CsvRow()
    {
        static string F(double v) => double.IsFinite(v) ? v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "";
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var i = Interval; var r = Render; var f = Fill;
        return string.Join(",",
            Case.TargetTriangles, Case.Mode, Case.Shape, Triangles, Nodes, Chunks, Frames, F(ScreenFps), F(i.PerSecond), F(i.Median), F(i.P95), F(r.Median), F(r.P95),
            F(f.Median), F(f.P95), F(RefreshCall.Median), F(UploadMs), PreuploadFrames, F(MovedWholePercent),
            F(PrivateBytes / 1048576.0), F(ManagedBytes / 1048576.0), F(BufferBytes / 1048576.0), F(GpuDedicatedMb), F(GpuSharedMb), Q(string.Join(" ", ViewTypes.Order(StringComparer.Ordinal))), Q(string.Join("; ", Notes)));
    }
}

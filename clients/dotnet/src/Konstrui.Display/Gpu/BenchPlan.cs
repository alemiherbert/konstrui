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
}

/// <summary>One measured case: a mesh size and a fill mode.</summary>
public sealed record BenchCase(int TargetTriangles, FillMode Mode);

/// <summary>The speed test's cases and limits.</summary>
public sealed class BenchPlan
{
    public static readonly int[] DefaultSizes = { 2_000, 20_000, 100_000, 500_000 };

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

    /// <summary>Every case, sizes in order, each size through every mode.</summary>
    public IReadOnlyList<BenchCase> Cases() =>
        Sizes.SelectMany(s => Modes.Select(m => new BenchCase(s, m))).ToArray();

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
    public static bool RefillsEveryFrame(FillMode m) => m is FillMode.StreamRefill or FillMode.RawRefill or FillMode.StreamRefillShaded or FillMode.RawRefillShaded;

    /// <summary>True for modes that write normals.</summary>
    public static bool Shaded(FillMode m) => m is FillMode.StreamRefillShaded or FillMode.RawRefillShaded;

    /// <summary>True for modes that write straight into mapped memory.</summary>
    public static bool Raw(FillMode m) => m is FillMode.RawRefill or FillMode.RawRefillShaded or FillMode.Preuploaded;
}

/// <summary>Collects one case's timings, frame by frame.</summary>
public sealed class CaseRecorder
{
    private readonly List<double> _interval = new(), _render = new(), _fill = new(), _refresh = new();
    private double _lastFrameStart = double.NaN;

    public CaseRecorder(BenchCase @case) => Case = @case;

    public BenchCase Case { get; }
    public int Frames => _render.Count;
    public double UploadMs { get; set; } = double.NaN;
    public int Triangles { get; set; }
    public int Nodes { get; set; }
    public int Chunks { get; set; }
    public int PreuploadFrames { get; set; }
    public long PrivateBytes { get; set; }
    public long ManagedBytes { get; set; }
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

    /// <summary>How long one call asking the host to redraw took.</summary>
    public void Refresh(double ms) => _refresh.Add(ms);

    public TimingSummary Interval => TimingSummary.Of(_interval);
    public TimingSummary Render => TimingSummary.Of(_render);
    public TimingSummary Fill => TimingSummary.Of(_fill);
    public TimingSummary RefreshCall => TimingSummary.Of(_refresh);

    public IReadOnlyList<double> Intervals => _interval;
    public IReadOnlyList<double> RenderTimes => _render;
    public IReadOnlyList<double> FillTimes => _fill;

    public static string CsvHeader =>
        "target_triangles,mode,triangles,nodes,chunks,frames,fps,interval_median_ms,interval_p95_ms,render_median_ms,render_p95_ms," +
        "fill_median_ms,fill_p95_ms,refresh_call_median_ms,upload_ms,preupload_frames,private_mb,managed_mb,views,notes";

    public string CsvRow()
    {
        static string F(double v) => double.IsFinite(v) ? v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "";
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var i = Interval; var r = Render; var f = Fill;
        return string.Join(",",
            Case.TargetTriangles, Case.Mode, Triangles, Nodes, Chunks, Frames, F(i.PerSecond), F(i.Median), F(i.P95), F(r.Median), F(r.P95),
            F(f.Median), F(f.P95), F(RefreshCall.Median), F(UploadMs), PreuploadFrames,
            F(PrivateBytes / 1048576.0), F(ManagedBytes / 1048576.0), Q(string.Join(" ", ViewTypes.Order(StringComparer.Ordinal))), Q(string.Join("; ", Notes)));
    }
}

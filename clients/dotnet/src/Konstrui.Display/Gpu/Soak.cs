using System.Globalization;
using System.Text;

namespace Konstrui.Display.Gpu;

/// <summary>
/// A long run of one big animated mesh that throws its graphics buffers away and builds them again
/// at a fixed interval, switching fill mode each time. Memory that grows from one rebuild to the
/// next is a leak; frame rates that fall over time are a slowdown.
/// </summary>
public sealed class SoakPlan
{
    public int TargetTriangles { get; init; } = 5_000_000;
    public BenchShape Shape { get; init; } = BenchShape.SwayAndSag;
    public TimeSpan Duration { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>How long each build of the buffers is kept before it is thrown away and built again.</summary>
    public TimeSpan RebuildEvery { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Fill modes used in turn, one per build.</summary>
    public IReadOnlyList<FillMode> Modes { get; init; } = new[] { FillMode.PreuploadedLean, FillMode.RefillLean };

    public int PreuploadFramesPerCycle { get; init; } = 24;
    public long PreuploadBudgetBytes { get; init; } = 768L << 20;

    /// <summary>Which build (0, 1, 2 …) is showing <paramref name="elapsed"/> into the run.</summary>
    public int BuildAt(TimeSpan elapsed)
    {
        if (RebuildEvery <= TimeSpan.Zero) throw new InvalidOperationException("The rebuild interval must be positive.");
        if (elapsed < TimeSpan.Zero) return 0;
        return (int)Math.Min(int.MaxValue, elapsed.Ticks / RebuildEvery.Ticks);
    }

    /// <summary>The fill mode of build <paramref name="build"/>.</summary>
    public FillMode ModeOf(int build)
    {
        if (Modes.Count == 0) throw new InvalidOperationException("A soak needs at least one mode.");
        return Modes[(int)((uint)build % (uint)Modes.Count)];
    }

    /// <summary>Builds in the whole run.</summary>
    public int Builds => (int)Math.Ceiling(Duration.Ticks / (double)RebuildEvery.Ticks);
}

/// <summary>One second of a soak run.</summary>
public sealed record SoakSecond(int Second, int Build, FillMode Mode, int Draws, int ScreenUpdates, double DrawMedianMs, double FillMedianMs,
    double PrivateMb, double ManagedMb, double GpuDedicatedMb, double GpuSharedMb, double BuffersMb, int Rebuilds, int Lost, string Note)
{
    public static string CsvHeader =>
        "second,build,mode,draws,screen_updates,draw_median_ms,fill_median_ms,private_mb,managed_mb,gpu_dedicated_mb,gpu_shared_mb,buffers_mb,rebuilds,lost,note";

    public string CsvRow()
    {
        static string F(double v) => double.IsFinite(v) ? v.ToString("0.###", CultureInfo.InvariantCulture) : "";
        return string.Join(",", Second, Build, Mode, Draws, ScreenUpdates, F(DrawMedianMs), F(FillMedianMs), F(PrivateMb), F(ManagedMb),
            F(GpuDedicatedMb), F(GpuSharedMb), F(BuffersMb), Rebuilds, Lost, "\"" + Note.Replace("\"", "\"\"") + "\"");
    }
}

/// <summary>Memory read at one moment: process private bytes, managed heap, and the graphics card's memory used by the process (NaN when unknown).</summary>
public readonly record struct MemorySample(double PrivateMb, double ManagedMb, double GpuDedicatedMb, double GpuSharedMb, double BuffersMb);

/// <summary>
/// Turns a soak run's draws, screen updates and memory readings into one row per second, and a
/// summary of how memory and frame rate moved over the run. Safe to call from two threads: Revit
/// can draw on its own thread while the add-in ticks on the main one.
/// </summary>
public sealed class SoakRecorder
{
    private readonly object _gate = new();
    private readonly List<SoakSecond> _rows = new();
    private readonly List<double> _draw = new(), _fill = new();
    private readonly List<(int Build, FillMode Mode, MemorySample Memory)> _settled = new();
    private int _second = -1, _updates, _build;
    private FillMode _mode;
    private string _note = "";

    public IReadOnlyList<SoakSecond> Rows => _rows;

    /// <summary>One draw of the scene.</summary>
    public void Draw(double drawMs, double fillMs)
    {
        lock (_gate)
        {
            _draw.Add(drawMs);
            _fill.Add(fillMs);
        }
    }

    /// <summary>One screen update: a finished redraw request that drew something.</summary>
    public void ScreenUpdate()
    {
        lock (_gate) _updates++;
    }

    /// <summary>Adds a note to the current second (for example a rebuild or an error).</summary>
    public void Note(string text)
    {
        lock (_gate) _note = _note.Length == 0 ? text : _note + "; " + text;
    }

    /// <summary>
    /// Call about once a second with the run's elapsed second: when the second has moved on, the
    /// previous one is closed with <paramref name="memory"/> and the counters given.
    /// </summary>
    /// <returns>True when a row was closed.</returns>
    public bool Tick(int second, int build, FillMode mode, MemorySample memory, int rebuilds, int lost)
    {
        if (second < 0) throw new ArgumentOutOfRangeException(nameof(second));
        lock (_gate)
        {
            if (_second < 0) { _second = second; _build = build; _mode = mode; return false; }
            if (second <= _second) return false;
            _rows.Add(new SoakSecond(_second, _build, _mode, _draw.Count, _updates, TimingSummary.Of(_draw).Median, TimingSummary.Of(_fill).Median,
                memory.PrivateMb, memory.ManagedMb, memory.GpuDedicatedMb, memory.GpuSharedMb, memory.BuffersMb, rebuilds, lost, _note));
            _draw.Clear(); _fill.Clear(); _updates = 0; _note = "";
            _second = second; _build = build; _mode = mode;
            return true;
        }
    }

    /// <summary>
    /// Records memory once a build has settled (its buffers made and drawn for a while), so builds
    /// of the same mode can be compared like for like.
    /// </summary>
    public void Settled(int build, FillMode mode, MemorySample memory) => _settled.Add((build, mode, memory));

    /// <summary>
    /// Growth per build, in MB, of a memory reading across settled builds of each mode: the slope
    /// of a straight line through them. NaN with fewer than 3 builds of a mode or no readings.
    /// </summary>
    public IReadOnlyDictionary<FillMode, double> GrowthPerBuild(Func<MemorySample, double> reading)
    {
        var r = new Dictionary<FillMode, double>();
        foreach (var g in _settled.GroupBy(s => s.Mode))
        {
            var pts = g.Select((s, i) => (X: (double)i, Y: reading(s.Memory))).Where(p => double.IsFinite(p.Y)).ToArray();
            r[g.Key] = Slope(pts);
        }
        return r;
    }

    /// <summary>Least-squares slope; NaN with fewer than 3 points.</summary>
    public static double Slope(IReadOnlyList<(double X, double Y)> pts)
    {
        if (pts.Count < 3) return double.NaN;
        double mx = pts.Average(p => p.X), my = pts.Average(p => p.Y);
        double sxx = 0, sxy = 0;
        foreach (var (x, y) in pts) { sxx += (x - mx) * (x - mx); sxy += (x - mx) * (y - my); }
        return sxx == 0 ? double.NaN : sxy / sxx;
    }

    /// <summary>Median screen updates per second per mode over the first and last fifth of the run's rows.</summary>
    public IReadOnlyDictionary<FillMode, (double First, double Last)> ScreenFpsDrift()
    {
        var r = new Dictionary<FillMode, (double, double)>();
        foreach (var g in _rows.GroupBy(x => x.Mode))
        {
            var rows = g.ToArray();
            if (rows.Length == 0) continue;
            var fifth = Math.Max(1, rows.Length / 5);
            r[g.Key] = (TimingSummary.Of(rows.Take(fifth).Select(x => (double)x.ScreenUpdates).ToList()).Median,
                TimingSummary.Of(rows.Skip(rows.Length - fifth).Select(x => (double)x.ScreenUpdates).ToList()).Median);
        }
        return r;
    }

    public string Csv()
    {
        var sb = new StringBuilder();
        sb.AppendLine(SoakSecond.CsvHeader);
        foreach (var row in _rows) sb.AppendLine(row.CsvRow());
        return sb.ToString();
    }

    /// <summary>A few lines for the end-of-run dialog.</summary>
    public string Summary()
    {
        static string Mb(double v) => double.IsFinite(v) ? (v >= 0 ? "+" : "") + v.ToString("0.0", CultureInfo.InvariantCulture) + " MB" : "not enough builds";
        var sb = new StringBuilder();
        var priv = GrowthPerBuild(m => m.PrivateMb);
        var gpu = GrowthPerBuild(m => m.GpuDedicatedMb);
        foreach (var (mode, (first, last)) in ScreenFpsDrift())
        {
            sb.AppendLine($"{mode}: {first:0.#} screen updates/s at the start, {last:0.#} at the end; " +
                          $"memory per rebuild {Mb(priv.GetValueOrDefault(mode, double.NaN))} in Revit, {Mb(gpu.GetValueOrDefault(mode, double.NaN))} on the graphics card");
        }
        return sb.ToString();
    }
}

namespace Konstrui.Display;

/// <summary>Summary numbers for a set of timings, in milliseconds.</summary>
public readonly record struct TimingSummary(int Count, double Median, double P95, double Max, double Mean)
{
    public static TimingSummary Empty => new(0, double.NaN, double.NaN, double.NaN, double.NaN);

    /// <summary>Frames per second when the values are frame intervals.</summary>
    public double PerSecond => Count == 0 || !(Median > 0) ? double.NaN : 1000.0 / Median;

    /// <summary>Summarises the values (which are copied, not changed). NaN and infinite values are left out.</summary>
    public static TimingSummary Of(IEnumerable<double> values)
    {
        var v = values.Where(double.IsFinite).ToArray();
        if (v.Length == 0) return Empty;
        Array.Sort(v);
        return new TimingSummary(v.Length, Percentile(v, 0.5), Percentile(v, 0.95), v[^1], v.Average());
    }

    /// <summary>Linear-interpolated percentile of sorted values, p from 0 to 1.</summary>
    public static double Percentile(ReadOnlySpan<double> sorted, double p)
    {
        if (sorted.Length == 0) return double.NaN;
        if (p <= 0) return sorted[0];
        if (p >= 1) return sorted[^1];
        var x = p * (sorted.Length - 1);
        var i = (int)Math.Floor(x);
        var f = x - i;
        return i + 1 < sorted.Length ? sorted[i] + f * (sorted[i + 1] - sorted[i]) : sorted[i];
    }
}

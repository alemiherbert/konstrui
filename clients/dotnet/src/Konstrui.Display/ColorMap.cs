namespace Konstrui.Display;

/// <summary>An RGB colour, 0-255 per channel.</summary>
public readonly record struct Rgb(byte R, byte G, byte B);

/// <summary>
/// A banded colour scale for contours: values from <see cref="Min"/> to <see cref="Max"/> fall into
/// <see cref="Bands"/> equal bands, blue (lowest) through cyan, green and yellow to red (highest).
/// Values outside the range take the end colours.
/// </summary>
public sealed class ColorMap
{
    private static readonly Rgb[] Ramp =
    {
        new(0, 0, 255), new(0, 255, 255), new(0, 255, 0), new(255, 255, 0), new(255, 0, 0),
    };

    private readonly Rgb[] _bandColors;

    public ColorMap(double min, double max, int bands = 12)
    {
        if (!double.IsFinite(min) || !double.IsFinite(max)) throw new ArgumentException("The range must be finite.");
        if (bands is < 2 or > 64) throw new ArgumentOutOfRangeException(nameof(bands));
        if (max < min) (min, max) = (max, min);
        Min = min;
        Max = max;
        Bands = bands;
        _bandColors = new Rgb[bands];
        for (var i = 0; i < bands; i++) _bandColors[i] = Smooth((double)i / (bands - 1));
    }

    /// <summary>A scale with colours of its own, one for each equal band from the lowest up.</summary>
    public ColorMap(double min, double max, params Rgb[] colours) : this(min, max, colours.Length) => colours.CopyTo(_bandColors, 0);

    /// <summary>How hard members work: grey for one that was not checked, then a colour for each tenth of a check used up, and red for more than all of it. Values as <see cref="Shade"/> gives them.</summary>
    public static ColorMap Utilisation { get; } = new(0, 1.2,
        new(150, 150, 150), new(49, 104, 189), new(58, 141, 200), new(72, 176, 190), new(88, 190, 150), new(110, 196, 105),
        new(160, 205, 80), new(205, 210, 70), new(240, 205, 60), new(246, 170, 50), new(240, 130, 40), new(214, 40, 40));

    /// <summary>The value that stands for a part of a check on <see cref="Utilisation"/>; null for a member that was not checked.</summary>
    public static double Shade(double? use) => use is not { } part ? 0.05 : part > 1 ? 1.15 : 0.1 + Math.Clamp(part, 0, 0.9999);

    public double Min { get; }
    public double Max { get; }
    public int Bands { get; }

    /// <summary>The band (0 to Bands - 1) a value falls in.</summary>
    public int BandOf(double value)
    {
        if (double.IsNaN(value)) return 0;
        if (Max == Min) return Bands / 2;
        var t = (value - Min) / (Max - Min);
        var band = (int)Math.Floor(t * Bands);
        return Math.Clamp(band, 0, Bands - 1);
    }

    public Rgb ColorOf(double value) => _bandColors[BandOf(value)];

    public Rgb BandColor(int band) => _bandColors[band];

    /// <summary>The value at each band boundary, lowest first (Bands + 1 values), for the legend.</summary>
    public double[] BandEdges()
    {
        var e = new double[Bands + 1];
        for (var i = 0; i <= Bands; i++) e[i] = Min + (Max - Min) * i / Bands;
        return e;
    }

    private static Rgb Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1) * (Ramp.Length - 1);
        var i = Math.Min((int)t, Ramp.Length - 2);
        var f = t - i;
        Rgb a = Ramp[i], b = Ramp[i + 1];
        byte L(byte x, byte y) => (byte)Math.Round(x + (y - x) * f);
        return new Rgb(L(a.R, b.R), L(a.G, b.G), L(a.B, b.B));
    }
}

/// <summary>Turns element corner results into one value per node.</summary>
public static class NodalAveraging
{
    /// <summary>
    /// Averages corner values over the elements that meet at each node. <paramref name="cornerNodes"/>
    /// and <paramref name="cornerValues"/> run in step (one entry per element corner, engine node ids);
    /// nodes with no corner get NaN.
    /// </summary>
    public static double[] Average(DisplayMesh mesh, ReadOnlySpan<int> cornerNodes, ReadOnlySpan<double> cornerValues)
    {
        if (cornerNodes.Length != cornerValues.Length) throw new ArgumentException("One value per corner.");
        var sum = new double[mesh.NodeCount];
        var count = new int[mesh.NodeCount];
        for (var k = 0; k < cornerNodes.Length; k++)
        {
            var i = mesh.IndexOf(cornerNodes[k]);
            if (i < 0) throw new ArgumentException($"Corner node {cornerNodes[k]} is not in the mesh.");
            if (!double.IsFinite(cornerValues[k])) continue;
            sum[i] += cornerValues[k];
            count[i]++;
        }
        for (var i = 0; i < sum.Length; i++) sum[i] = count[i] > 0 ? sum[i] / count[i] : double.NaN;
        return sum;
    }
}

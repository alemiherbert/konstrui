using System.Globalization;
using Konstrui.Scene;

namespace Konstrui.Analysis;

/// <summary>Puts what the analysis found into words and plain numbers, for Revit's side and for the panel beside the 3D window.</summary>
public static class FrameReports
{
    /// <summary>What the forces each member was checked with are called.</summary>
    public const string Hardest = "Each member's hardest combination";

    /// <param name="seconds">How long the analysis took.</param>
    /// <param name="amounts">The loads to offer when the file has none, to say what it lacks.</param>
    public static FrameReport Of(FrameResults r, double seconds, UsualAmounts? amounts = null)
    {
        var count = r.Members.Count;
        ForcesUnder All(long element, string name, bool own, Func<int, MemberDiagram?> of) => new(element, name, own, Enumerable.Range(0, count).Select(m => Rows(of(m))).ToArray());
        var acting = r.Loading.Cases.Where(c => !c.IsEmpty).Select(c => c.Case).ToList();
        var dead = r.Structure.Input.Cases.FirstOrDefault(c => c.Nature == LoadNature.Dead);
        var own = r.Loading.Own.Case;
        var forces = new List<ForcesUnder> { All(0, Hardest, false, m => r.Governing(m)) };
        // Revit adds up load cases by their factors in its own combinations. The own weight goes with the first dead one, as it does in ours.
        if (dead == null) forces.Add(All(0, own.Name, true, m => r.Along(m, own)));
        else forces.Add(All(dead.Element, dead.Name, true, m => r.Along(m, dead, own)));
        foreach (var c in acting.Where(c => c != dead)) forces.Add(All(c.Element, c.Name, false, m => r.Along(m, c)));
        return new(r.Headline, r.Failing > 0 ? ReportState.Fails : r.Complete ? ReportState.Passes : ReportState.Incomplete, seconds, Acts(r), Facts(r).ToArray(), r.Problems, r.Notes,
            UsualLoads.Describe(UsualLoads.For(r.Structure, amounts ?? new())), r.Members.Select(m => new MemberReport(m.Use ?? double.NaN, m.Check, m.Forces, m.Combination, m.NotChecked ?? "")).ToArray(), forces);
    }

    private static float[] Rows(MemberDiagram? d)
    {
        if (d == null) return Array.Empty<float>();
        var columns = new[] { d.At, d.N, d.Vy, d.Vz, d.T, d.My, d.Mz, d.Ux, d.Uy, d.Uz };
        var rows = new float[d.At.Length * ForcesUnder.Numbers];
        for (var i = 0; i < d.At.Length; i++)
            for (var c = 0; c < columns.Length; c++) rows[i * ForcesUnder.Numbers + c] = (float)columns[c][i];
        return rows;
    }

    /// <summary>The loads that act and how they combine, in a sentence or two.</summary>
    public static string Acts(FrameResults r)
    {
        static string Size(Point3 t) => string.Create(CultureInfo.InvariantCulture, $"{t.Length:N0} kN") + (Math.Abs(t.Z) > 0.7 * t.Length ? t.Z > 0 ? " up" : "" : " sideways");
        var cases = r.Loading.Cases.Where(c => !c.IsEmpty).Select(c => $"{c.Case.Name} {Size(c.Total)}").Prepend($"own weight {Size(r.Loading.Own.Total)}");
        var strong = r.Combinations.Count(c => c.State != LimitState.Serviceability);
        return $"Acts on it: {string.Join(", ", cases)}. {(strong == 1 ? "1 combination" : $"{strong} combinations")} for strength{(r.CombinationsFromRevit ? ", from Revit" : "")}.";
    }

    /// <summary>How the frame as a whole does.</summary>
    public static IEnumerable<string> Facts(FrameResults r)
    {
        string N(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
        foreach (var (name, move, height) in r.Sway)
            if (move > 1e-6) yield return N($"{name} moves the top {move * 1000:0.#} mm (its height / {height / move:N0}).");
        if (r.Members.Where(m => m.Sags != null).MaxBy(m => m.Sags!.Value.Down / m.Sags!.Value.Length) is { Sags: var (down, length) } b && r.Loaded)
            yield return N($"{r.NameOf(b)} sags most in all: {down * 1000:0} mm in {length:0.#} m (its length / {length / down:N0}), with dead and live loads and no factors. Only the live part is checked.");
        if (r.SwayFactor is { } f) yield return f >= 10 ? N($"Stiff against leaning: sway factor {f:0.#}, and 10 is enough.") : N($"Soft against leaning: sway factor {f:0.#}, under 10. This is allowed for in the forces.");
        if (r.Shapes.FirstOrDefault(s => s.Kind == ShapeKind.Mode) is { } m) yield return N($"Sways by itself in {m.Period:0.00} s.");
        if (r.Feet.Down > 0) yield return N($"Column feet carry up to {r.Feet.Down:N0} kN{(r.Feet.Up > 1 ? N($", and one is lifted by {r.Feet.Up:N0} kN: hold it down") : "")}.");
    }
}

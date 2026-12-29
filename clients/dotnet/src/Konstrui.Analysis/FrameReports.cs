using System.Globalization;
using Konstrui.Scene;

namespace Konstrui.Analysis;

/// <summary>Puts what the analysis found into words and plain numbers, for Revit's side and for the panel beside the 3D window.</summary>
public static class FrameReports
{
    /// <summary>What the forces each member was checked with are called, and the largest of all strength combinations.</summary>
    public const string Governing = "Governing combination", Envelope = "ULS envelope";

    /// <param name="seconds">How long the analysis took.</param>
    /// <param name="amounts">The loads to offer when the file has none, to say what it lacks.</param>
    public static FrameReport Of(FrameResults r, double seconds, UsualAmounts? amounts = null)
    {
        var count = r.Members.Count;
        ForcesUnder All(UnderKind kind, long element, string name, Func<int, float[]> rows, float[] reactions, double[]? moves = null)
        {
            var along = new float[count][];
            Parallel.For(0, count, m => along[m] = r.Structure.InWall[m] ? Array.Empty<float>() : rows(m)); // what a beam in a wall carries is the wall's own business
            return new(element, name, false, along) { Kind = kind, Reactions = reactions, Drift = moves == null ? Array.Empty<float>() : r.DriftOf(moves).SelectMany(d => new[] { (float)d.Move, (float)d.Height }).ToArray() };
        }

        // For a foot, the run that pushes it down hardest; and how much it is lifted, for whoever designs what holds it down.
        var feet = r.Runs.Select(x => (x.Combination, Held: r.Held(new[] { (x.Feet, 1.0) }))).ToArray();
        float[] Pushed(IEnumerable<float[]> of)
        {
            var all = of.ToArray();
            var most = new float[6 * r.Supports.Count];
            if (all.Length > 0) for (var i = 0; i < r.Supports.Count; i++) Array.Copy(all.MaxBy(h => h[6 * i + 2])!, 6 * i, most, 6 * i, 6);
            return most;
        }

        var forces = new List<ForcesUnder>();
        if (r.Runs.Count > 0)
        {
            var hard = Pushed(feet.Select(f => f.Held));
            forces.Add(All(UnderKind.Governing, 0, Governing, m => Rows(r.Governing(m)), hard));
            forces.Add(All(UnderKind.Envelope, 0, Envelope, m => Rows(r.Envelope(m)), hard));
            foreach (var c in r.Combinations.Where(c => c.State != LimitState.Serviceability)) forces.Add(All(UnderKind.Ultimate, c.Element, c.Name, m => Rows(r.Worst(m, c)?.Diagram), Pushed(feet.Where(f => f.Combination == c.Name).Select(f => f.Held))));
        }
        foreach (var c in r.Combinations.Where(c => c.State == LimitState.Serviceability))
        {
            var (runs, moves) = (r.RunsOf(c), r.MovesUnder(c));
            if (runs.Length > 0) forces.Add(All(UnderKind.Serviceability, c.Element, c.Name, m => Rows(r.Along(m, runs, moves)), r.Held(runs.Select(x => (x.Run.Feet, x.Factor))), moves));
        }

        // Revit adds up load cases by their factors in its own combinations. The own weight goes with the first dead one, as it does in ours.
        var dead = r.Structure.Input.Cases.FirstOrDefault(c => c.Nature == LoadNature.Dead);
        var own = r.Loading.Own.Case;
        void Case(long element, string name, bool weight, params FrameCase[] of)
        {
            var runs = r.CaseRuns.Where(c => of.Contains(c.Case.Case)).Select(c => (Run: c, Factor: 1.0)).ToArray();
            var moves = new double[6 * r.Structure.Nodes.Length];
            foreach (var x in runs) for (var i = 0; i < moves.Length; i++) moves[i] += x.Run.Moves[i];
            forces.Add(All(UnderKind.Case, element, name, m => Rows(r.Along(m, runs, moves)), r.Held(runs.Select(x => (x.Run.Feet, x.Factor))), moves) with { WithOwnWeight = weight });
        }
        if (dead == null) Case(0, own.Name, true, own);
        else Case(dead.Element, dead.Name, true, dead, own);
        foreach (var c in r.Loading.Cases.Where(c => !c.IsEmpty && c.Case != dead)) Case(c.Case.Element, c.Case.Name, false, c.Case);

        var standing = new Dictionary<int, string>();
        for (var m = 0; m < count; m++)
            if (r.Structure.Roles[m] == MemberRole.Column && r.Structure.PiecesOf[m] is { Length: > 0 } p)
                foreach (var n in new[] { r.Structure.Pieces[p[0]].I, r.Structure.Pieces[p[^1]].J }) standing.TryAdd(n, r.Structure.Input.Members[m].Name);
        double Of(int support, Func<IEnumerable<float>, float> which) => feet.Length == 0 ? 0 : which(feet.Select(f => f.Held[6 * support + 2]));
        var fails = r.Failing > 0 || r.WorstDrift is { Part: > 1 };
        return new(r.Headline, fails ? ReportState.Fails : r.Complete ? ReportState.Passes : ReportState.Incomplete, seconds, Acts(r), Facts(r).ToArray(), r.Problems, r.Notes,
            UsualLoads.Describe(UsualLoads.For(r.Structure, amounts ?? new())), r.Members.Select(m => new MemberReport(m.Use ?? double.NaN, m.Check, m.Forces, m.Combination, m.NotChecked ?? "") { Checks = m.Checks }).ToArray(), forces)
        {
            Engine = "Stabileo", Storeys = r.Storeys,
            Supports = r.Supports.Select((n, i) => new SupportReport(r.Structure.Nodes[n], standing.GetValueOrDefault(n, $"Support {i + 1}"), Of(i, h => h.Max()), Of(i, h => h.Min()))).ToArray(),
        };
    }

    private static float[] Rows(MemberDiagram? d) => Rows(d == null ? null : new[] { d.At, d.N, d.Vy, d.Vz, d.T, d.My, d.Mz, d.Ux, d.Uy, d.Uz });

    private static float[] Rows(double[][]? columns)
    {
        if (columns == null) return Array.Empty<float>();
        var rows = new float[columns[0].Length * ForcesUnder.Numbers];
        for (var i = 0; i < columns[0].Length; i++)
            for (var c = 0; c < columns.Length; c++) rows[i * ForcesUnder.Numbers + c] = (float)columns[c][i];
        return rows;
    }

    /// <summary>The loads that act and how they combine, in a sentence or two.</summary>
    public static string Acts(FrameResults r)
    {
        static string Size(Point3 t) => string.Create(CultureInfo.InvariantCulture, $"{t.Length:N0} kN") + (Math.Abs(t.Z) > 0.7 * t.Length ? t.Z > 0 ? " upwards" : "" : " horizontal");
        var cases = r.Loading.Cases.Where(c => !c.IsEmpty).Select(c => $"{c.Case.Name} {Size(c.Total)}").Prepend($"self-weight {Size(r.Loading.Own.Total)}");
        var strong = r.Combinations.Count(c => c.State != LimitState.Serviceability);
        return $"Applied loads: {string.Join(", ", cases)}. {(strong == 1 ? "1 strength combination" : $"{strong} strength combinations")}{(r.CombinationsFromRevit ? ", from Revit" : "")}, {(r.Structure.Input.Settings.SecondOrder ? "with second-order effects" : "first order")}.";
    }

    /// <summary>How the frame as a whole does.</summary>
    public static IEnumerable<string> Facts(FrameResults r)
    {
        string N(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
        var set = r.Structure.Input.Settings;
        foreach (var (name, move, height) in r.Sway)
            if (move > 1e-6) yield return N($"{name}: {move * 1000:0.#} mm at the roof (h / {height / move:N0}).");
        if (r.WorstDrift is { Move: > 1e-6 } d) yield return N($"Storey drift up to h / {d.Height / d.Move:N0}, in the storey below level {d.Level:0.0##} m, under {d.Under}. Limit h / {set.DriftLimit:0}.");
        if (r.Members.Where(m => m.Sags != null).MaxBy(m => m.Sags!.Value.Down / m.Sags!.Value.Length) is { Sags: var (down, length) } b && r.Loaded)
            yield return N($"Largest total deflection: {r.NameOf(b)}, {down * 1000:0} mm in {length:0.#} m (L / {length / down:N0}), under dead and live load without factors.{(set.TotalDeflection > 0 ? "" : " Only the live part is checked.")}");
        var rule = r.Structure.Input.Members.Any(m => r.Structure.Input.Materials[m.Material].Steel) ? "EN 1993-1-1, 5.2.1" : "as EN 1992-1-1, 5.8.2";
        if (r.SwayFactor is { } f) yield return f >= 10 ? N($"Critical load factor for sway {f:0.#}, above 10: second-order effects are small ({rule}).")
            : N($"Critical load factor for sway {f:0.#}, below 10: second-order effects matter ({rule}){(set.SecondOrder ? " and are included" : ", but the analysis is first order")}.");
        if (r.Shapes.FirstOrDefault(s => s.Kind == ShapeKind.Mode) is { } m) yield return N($"First natural period {m.Period:0.00} s.");
        if (r.Feet.Down > 0) yield return N($"Column base reactions up to {r.Feet.Down:N0} kN{(r.Feet.Up > 1 ? N($", with uplift up to {r.Feet.Up:N0} kN") : "")}.");
    }
}

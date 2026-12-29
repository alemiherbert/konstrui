using System.Globalization;
using Konstrui.Engine.Model;
using Konstrui.Scene;

namespace Konstrui.Analysis;

/// <summary>How one member does: the part of its hardest check used up, or why it was not checked.</summary>
public sealed record MemberResult(int Member, double? Use, string Check, string Forces, string Combination, string? NotChecked = null)
{
    /// <summary>How far a beam sags under its dead and live loads together, without factors, and over what length: of its spans, the one that sags most for its length. Metres.</summary>
    public (double Down, double Length)? Sags { get; init; }
    /// <summary>Every check that was made, the hardest first.</summary>
    public IReadOnlyList<CheckReport> Checks { get; init; } = Array.Empty<CheckReport>();
}

/// <summary>A way the frame moves: six numbers a node (metres, then radians), and for a natural sway its period in seconds.</summary>
public sealed record FrameShape(string Name, ShapeKind Kind, double[] Moves, double Period = 0);

/// <summary>What the analysis found.</summary>
public sealed class FrameResults
{
    public required FrameStructure Structure { get; init; }
    public required FrameLoading Loading { get; init; }
    public required IReadOnlyList<FrameCombination> Combinations { get; init; }
    /// <summary>The combinations are Revit's; if not, they are the usual Eurocode ones.</summary>
    public required bool CombinationsFromRevit { get; init; }
    /// <summary>One for each member of the input, in its order.</summary>
    public required IReadOnlyList<MemberResult> Members { get; init; }
    public required IReadOnlyList<FrameShape> Shapes { get; init; }
    /// <summary>Most sideways movement at the top under each wind case, metres, and the height it is at.</summary>
    public required IReadOnlyList<(string Case, double Move, double Height)> Sway { get; init; }
    /// <summary>EN 1993-1-1 5.2.1, the lowest of any storey: 10 or more is a stiff frame. Null when there is nothing to work it out from.</summary>
    public required double? SwayFactor { get; init; }
    /// <summary>The hardest any foot is pushed down, and pulled up (0 when none is), kN.</summary>
    public required (double Down, double Up) Feet { get; init; }
    public required IReadOnlyList<string> Problems { get; init; }
    public required IReadOnlyList<string> Notes { get; init; }

    public int Checked => Members.Count(m => m.Use != null);
    public int Failing => Members.Count(m => m.Use > 1);
    public MemberResult? Hardest => Members.Where(m => m.Use != null).MaxBy(m => m.Use);
    /// <summary>There is something to check it for besides its own weight.</summary>
    public bool Loaded => Structure.Input.Loads.Count > 0;
    /// <summary>There are loads, everything drawn was used and every member was checked. Without it the frame is not said to pass.</summary>
    public bool Complete => Loaded && Problems.Count == 0 && Checked == Members.Count;

    public string NameOf(MemberResult m) => Structure.Input.Members[m.Member].Name;

    /// <summary>The answer in a sentence.</summary>
    public string Headline
    {
        get
        {
            var worst = Hardest is { } h ? $"Critical member {NameOf(h)}, {Percent(h.Use!.Value)} utilised." : "";
            var missing = Members.Count - Checked;
            var drift = WorstDrift is { Part: > 1 } d ? string.Create(CultureInfo.InvariantCulture, $"Storey drift is over the limit: h / {d.Height / d.Move:0} under {d.Under}, limit h / {Structure.Input.Settings.DriftLimit:0}. ") : "";
            if (Failing > 0 || drift.Length > 0) return $"{(Failing > 0 ? $"{Failing:N0} of {Checked:N0} steel members {(Failing == 1 ? "fails" : "fail")}. " : "")}{drift}{worst}{(Complete ? "" : " Not everything could be used or checked: see below.")}";
            if (Complete) return $"All {Checked:N0} steel members pass. {worst}";
            if (!Loaded) return $"There are no loads in Revit yet, so only self-weight acts.{(worst.Length > 0 ? $" {worst}" : "")}";
            var why = Problems.Count > 0 ? $"{FrameStructure.Count(Problems.Count, "issue")} in the model {(Problems.Count == 1 ? "needs" : "need")} review" : $"{FrameStructure.Count(missing, "member")} could not be checked";
            return $"Design is not complete: {why}.{(worst.Length > 0 ? $" {worst}" : "")}";
        }
    }

    /// <summary>How far each storey may lean, and does: of the serviceability combinations, or of the wind cases by themselves when there are none, the storey that uses most of its limit. Metres.</summary>
    public (double Part, double Move, double Height, double Level, string Under)? WorstDrift
    {
        get
        {
            var under = Combinations.Where(c => c.State == LimitState.Serviceability).Select(c => (c.Name, Drift: DriftOf(MovesUnder(c)))).ToArray();
            if (under.Length == 0) under = MovesOf.Where(m => m.Case.Nature == LoadNature.Wind).Select(m => (m.Case.Name, Drift: DriftOf(m.Moves))).ToArray();
            (double Part, double, double, double, string)? worst = null;
            foreach (var (name, drift) in under)
                for (var i = 0; i < drift.Length; i++)
                    if (drift[i] is { Height: > 0 } d && d.Move * Structure.Input.Settings.DriftLimit / d.Height is var part && !(part <= worst?.Part)) worst = (part, d.Move, d.Height, Storeys[i], name);
            return worst;
        }
    }

    /// <summary>For each storey, how far the column that leans most does so between its floors, and over what height, when the joints move like this.</summary>
    internal (double Move, double Height)[] DriftOf(double[] moves)
    {
        var all = new (double Move, double Height)[Storeys.Count];
        for (var m = 0; m < Structure.PiecesOf.Length; m++)
        {
            if (Structure.Roles[m] != MemberRole.Column || Structure.PiecesOf[m].Length == 0) continue;
            var joints = Structure.JointsOf[m].Select(j => j == 0 ? Structure.Pieces[Structure.PiecesOf[m][0]].I : Structure.Pieces[Structure.PiecesOf[m][j - 1]].J).ToArray();
            for (var j = 1; j < joints.Length; j++)
            {
                var (a, b) = (joints[j - 1], joints[j]);
                var height = Math.Abs(Structure.Nodes[b].Z - Structure.Nodes[a].Z);
                var top = Math.Max(Structure.Nodes[b].Z, Structure.Nodes[a].Z);
                var storey = Enumerable.Range(0, all.Length).FirstOrDefault(i => top <= Storeys[i] + 0.1, -1);
                if (storey < 0 || height < 0.5) continue;
                var move = Math.Sqrt(Math.Pow(moves[6 * b] - moves[6 * a], 2) + Math.Pow(moves[6 * b + 1] - moves[6 * a + 1], 2));
                if (all[storey].Height == 0 || move / height > all[storey].Move / all[storey].Height) all[storey] = (move, height);
            }
        }
        return all;
    }

    /// <summary>The load cases of a combination with their factors, the frame's own weight with the dead ones. What acts in none of them is left out.</summary>
    internal (CaseRun Run, double Factor)[] RunsOf(FrameCombination c)
    {
        var parts = PartsOf(c);
        return CaseRuns.Select(r => (Run: r, Factor: parts.Where(p => p.Case == r.Case).Sum(p => p.Factor))).Where(r => r.Factor != 0).ToArray();
    }

    internal double[] MovesUnder(FrameCombination c)
    {
        var all = new double[6 * Structure.Nodes.Length];
        foreach (var (run, by) in RunsOf(c)) for (var i = 0; i < all.Length; i++) all[i] += by * run.Moves[i];
        return all;
    }

    /// <summary>What each support gives back, six numbers for each of <see cref="Supports"/>.</summary>
    internal float[] Held(IEnumerable<(IReadOnlyList<Reaction3D> Feet, double Factor)> of)
    {
        var all = new double[6 * Supports.Count];
        var place = Enumerable.Range(0, Supports.Count).ToDictionary(i => Supports[i] + 1);
        foreach (var (feet, by) in of)
            foreach (var r in feet)
                if (place.TryGetValue(r.NodeId, out var i))
                    foreach (var (v, k) in new[] { r.Fx, r.Fy, r.Fz, r.Mx, r.My, r.Mz }.Select((v, k) => (v, k))) all[6 * i + k] += by * v;
        return all.Select(v => (float)v).ToArray();
    }

    /// <summary>The nodes the frame stands on, in a fixed order.</summary>
    internal IReadOnlyList<int> Supports => _supports ??= Structure.Supports.Keys.Order().ToArray();
    private int[]? _supports;
    /// <summary>How high each floor, or where there are none each joint of the columns, is; from the lowest.</summary>
    public IReadOnlyList<double> Storeys { get; init; } = Array.Empty<double>();
    internal Func<FrameCombination, IReadOnlyList<(CaseLoads Case, double Factor)>> PartsOf { get; init; } = _ => Array.Empty<(CaseLoads, double)>();

    /// <summary>A part as a percentage. Just over the limit reads as over it.</summary>
    public static string Percent(double use) => $"{(use > 1 ? Math.Max(101, Math.Round(use * 100)) : Math.Min(100, Math.Round(use * 100))).ToString("0", CultureInfo.InvariantCulture)}%";

    /// <summary>Forces and movement along a member under some load cases together, each once and by first-order sums, or null when nothing acts in them or the member was left out. The frame's own weight is a case of its own (<see cref="FrameLoading.Own"/>).</summary>
    public MemberDiagram? Along(int member, params FrameCase[] of) => Along(member, CaseRuns.Where(c => of.Contains(c.Case.Case)).Select(c => (c, 1.0)).ToArray());

    /// <summary>The same with factors, as a serviceability combination has them.</summary>
    internal MemberDiagram? Along(int member, (CaseRun Run, double Factor)[] runs, double[]? moves = null)
    {
        if (runs.Length == 0) return null;
        if (runs is [(var only, 1.0)]) return MemberDiagrams.Of(Structure, member, only.Forces, new[] { (only.Case, 1.0) }, only.Moves);
        var forces = new Dictionary<int, ElementForces3D>();
        foreach (var p in Structure.PiecesOf[member])
        {
            var sum = new ElementForces3D();
            foreach (var (run, by) in runs)
            {
                var f = run.Forces[p];
                (sum.NStart, sum.NEnd, sum.VyStart, sum.VyEnd) = (sum.NStart + by * f.NStart, sum.NEnd + by * f.NEnd, sum.VyStart + by * f.VyStart, sum.VyEnd + by * f.VyEnd);
                (sum.VzStart, sum.VzEnd, sum.MxStart, sum.MxEnd) = (sum.VzStart + by * f.VzStart, sum.VzEnd + by * f.VzEnd, sum.MxStart + by * f.MxStart, sum.MxEnd + by * f.MxEnd);
                (sum.MyStart, sum.MyEnd, sum.MzStart, sum.MzEnd) = (sum.MyStart + by * f.MyStart, sum.MyEnd + by * f.MyEnd, sum.MzStart + by * f.MzStart, sum.MzEnd + by * f.MzEnd);
            }
            forces[p] = sum;
        }
        if (moves == null)
        {
            moves = new double[runs[0].Run.Moves.Length];
            foreach (var (run, by) in runs) for (var i = 0; i < moves.Length; i++) moves[i] += by * run.Moves[i];
        }
        return MemberDiagrams.Of(Structure, member, p => forces[p], runs.Select(r => (r.Run.Case, r.Factor)).ToArray(), moves);
    }

    /// <summary>Forces and movement along a member under a combination with second-order effects, the frame leaning the way that is worst for it, and what that run is called.</summary>
    public (MemberDiagram Diagram, string Name)? Worst(int member, FrameCombination of) => Worst(member, Runs.Where(r => r.Combination == of.Name).ToArray());

    /// <summary>The forces a member was checked with: under the combination that is hardest on it, or its live loads when it is how far it sags.</summary>
    public MemberDiagram? Governing(int member)
    {
        var live = Structure.Input.Cases.Where(c => c.Nature is LoadNature.Live or LoadNature.RoofLive or LoadNature.Snow).ToArray();
        return Members[member].Combination switch
        {
            FrameChecks.LiveAlone => Along(member, live),
            FrameChecks.DeadAndLive => Along(member, live.Concat(Structure.Input.Cases.Where(c => c.Nature == LoadNature.Dead)).Append(Loading.Own.Case).Distinct().ToArray()),
            _ => Worst(member, Runs)?.Diagram,
        };
    }

    /// <summary>At each place along a member the largest of all strength combinations, with its sign, however the frame leans.</summary>
    internal double[][]? Envelope(int member)
    {
        if (Runs.Count == 0 || Structure.PiecesOf[member].Length == 0) return null;
        var each = Runs.Select(r => MemberDiagrams.Of(Structure, member, r.Forces, r.Parts, r.Moves)!).Select(d => new[] { d.At, d.N, d.Vy, d.Vz, d.T, d.My, d.Mz, d.Ux, d.Uy, d.Uz }).ToArray();
        var places = each.SelectMany(d => d[0]).Select(x => Math.Round(x, 6)).Distinct().Order().ToArray();
        var all = new double[each[0].Length][];
        all[0] = places;
        for (var c = 1; c < all.Length; c++) all[c] = new double[places.Length];
        foreach (var d in each)
        {
            var row = 0;
            for (var i = 0; i < places.Length; i++)
            {
                while (row < d[0].Length - 1 && d[0][row] < places[i] - 1e-6) row++;
                void Take(int c, double v) { if (Math.Abs(v) > Math.Abs(all[c][i])) all[c][i] = v; }
                if (Math.Abs(d[0][row] - places[i]) < 2e-6)
                    for (var same = row; same < d[0].Length && Math.Abs(d[0][same] - places[i]) < 2e-6; same++) for (var c = 1; c < all.Length; c++) Take(c, d[c][same]);
                else if (row > 0 && (places[i] - d[0][row - 1]) / (d[0][row] - d[0][row - 1]) is var t) // another combination's place: between two of this one's
                    for (var c = 1; c < all.Length; c++) Take(c, d[c][row - 1] + t * (d[c][row] - d[c][row - 1]));
            }
        }
        return all;
    }

    private (MemberDiagram Diagram, string Name)? Worst(int member, IReadOnlyList<FrameRun> runs)
    {
        if (runs.Count == 0 || Structure.PiecesOf[member].Length == 0) return null;
        // The run its check found hardest, if it is one of these; else the one that stresses it most.
        var worst = runs.FirstOrDefault(r => r.Name == Members[member].Combination) ?? runs.MaxBy(r => Structure.PiecesOf[member].Max(p => Stress(r.Forces[p])))!;
        return (MemberDiagrams.Of(Structure, member, worst.Forces, worst.Parts, worst.Moves)!, worst.Name);

        double Stress(ElementForces3D f)
        {
            var v = Structure.Sections[Structure.Input.Members[member].Section];
            double Part(double n, double my, double mz) => Math.Abs(n) / v.Area + Math.Abs(my) / Math.Max(v.ElasticY, 1e-6) + Math.Abs(mz) / Math.Max(v.ElasticZ, 1e-6);
            return Math.Max(Part(f.NStart, f.MyStart, f.MzStart), Part(f.NEnd, f.MyEnd, f.MzEnd));
        }
    }

    /// <summary>The moment about the strong axis at the start of a piece under a combination, kNm.</summary>
    internal double MomentAt(string combination, int piece) => Runs.First(r => r.Combination == combination).Forces[piece].MyStart;

    /// <summary>The moments about the strong and the weak axis in the middle of a piece under a combination, kNm.</summary>
    internal (double My, double Mz) MiddleOf(string combination, int piece) => Runs.First(r => r.Combination == combination).Middle(piece);

    /// <summary>A member's sag between its ends under a set of cases, metres. For tests and lists.</summary>
    public double Sag(int member, Func<FrameCase, bool> cases)
    {
        var pieces = Structure.PiecesOf[member];
        if (pieces.Length == 0) return 0;
        var chain = pieces.Select(p => Structure.Pieces[p].I).Append(Structure.Pieces[pieces[^1]].J).ToArray();
        return FrameChecks.Sag(Structure, chain, n => MovesOf.Where(m => cases(m.Case)).Sum(m => m.Moves[6 * n + 2]), false);
    }

    /// <summary>How the joints move under each load case by itself.</summary>
    internal IReadOnlyList<(FrameCase Case, double[] Moves)> MovesOf { get; init; } = Array.Empty<(FrameCase, double[])>();
    /// <summary>Each load case worked out by itself, the frame's own weight last.</summary>
    internal IReadOnlyList<CaseRun> CaseRuns { get; init; } = Array.Empty<CaseRun>();
    internal IReadOnlyList<FrameRun> Runs { get; init; } = Array.Empty<FrameRun>();
}

/// <summary>One load case worked out by itself: the forces in each piece, and how the joints move.</summary>
internal sealed record CaseRun(CaseLoads Case, ElementForces3D[] Forces, double[] Moves, IReadOnlyList<Reaction3D> Feet);

/// <summary>One combination worked out with second-order effects, the frame leaning one way out of plumb.</summary>
internal sealed record FrameRun(string Combination, string Lean, ElementForces3D[] Forces, IReadOnlyList<Reaction3D> Feet, IReadOnlyList<(CaseLoads Case, double Factor)> Parts, double[] Moves)
{
    /// <summary>The moments in the middle of a piece: half way between its ends', and what its own loads add there. The engine's signs: a push along +z hogs My, one along +y adds to Mz.</summary>
    public (double My, double Mz) Middle(int piece)
    {
        double web = 0, across = 0;
        foreach (var (c, by) in Parts)
            if (c.Middle.Length > 0) (web, across) = (web + by * c.Middle[piece].Web, across + by * c.Middle[piece].Across);
        return ((Forces[piece].MyStart + Forces[piece].MyEnd) / 2 - web, (Forces[piece].MzStart + Forces[piece].MzEnd) / 2 + across);
    }

    public string Name => Lean.Length > 0 ? $"{Combination}, imperfection {Lean}" : Combination;
}

using System.Globalization;
using Konstrui.Engine.Model;
using Konstrui.Scene;

namespace Konstrui.Analysis;

/// <summary>How one member does: the part of its hardest check used up, or why it was not checked.</summary>
public sealed record MemberResult(int Member, double? Use, string Check, string Forces, string Combination, string? NotChecked = null)
{
    /// <summary>How far a beam sags under its dead and live loads together, without factors, and over what length: of its spans, the one that sags most for its length. Metres.</summary>
    public (double Down, double Length)? Sags { get; init; }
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
            var worst = Hardest is { } h ? $"the hardest worked is {NameOf(h)} at {Percent(h.Use!.Value)}" : "";
            var missing = Members.Count - Checked;
            if (Failing > 0) return $"{Failing:N0} of {Checked:N0} steel members {(Failing == 1 ? "does" : "do")} not pass a first check; {worst}.{(Complete ? "" : " Not everything could be used or checked: see below.")}";
            if (Complete) return $"All {Checked:N0} steel members pass a first check; {worst}.";
            if (!Loaded) return $"There are no loads in Revit yet, so only the frame's own weight acts on it.{(worst.Length > 0 ? $" Under that, {worst}." : "")}";
            var why = Problems.Count > 0 ? $"{FrameStructure.Count(Problems.Count, "issue")} in the model {(Problems.Count == 1 ? "needs" : "need")} review" : $"{FrameStructure.Count(missing, "member")} could not be checked";
            return $"Not complete: {why}.{(worst.Length > 0 ? $" Of the {Checked:N0} members checked, {worst}." : "")}";
        }
    }

    /// <summary>A part as a percentage. Just over the limit reads as over it.</summary>
    public static string Percent(double use) => $"{(use > 1 ? Math.Max(101, Math.Round(use * 100)) : Math.Min(100, Math.Round(use * 100))).ToString("0", CultureInfo.InvariantCulture)}%";

    /// <summary>Forces and movement along a member under some load cases together, each once and by first-order sums, or null when nothing acts in them or the member was left out. The frame's own weight is a case of its own (<see cref="FrameLoading.Own"/>).</summary>
    public MemberDiagram? Along(int member, params FrameCase[] of)
    {
        var runs = CaseRuns.Where(c => of.Contains(c.Case.Case)).ToArray();
        if (runs.Length == 0) return null;
        if (runs.Length == 1) return MemberDiagrams.Of(Structure, member, runs[0].Forces, new[] { (runs[0].Case, 1.0) }, runs[0].Moves);
        var forces = new Dictionary<int, ElementForces3D>();
        foreach (var p in Structure.PiecesOf[member])
        {
            var sum = new ElementForces3D();
            foreach (var f in runs.Select(r => r.Forces[p]))
            {
                (sum.NStart, sum.NEnd, sum.VyStart, sum.VyEnd) = (sum.NStart + f.NStart, sum.NEnd + f.NEnd, sum.VyStart + f.VyStart, sum.VyEnd + f.VyEnd);
                (sum.VzStart, sum.VzEnd, sum.MxStart, sum.MxEnd) = (sum.VzStart + f.VzStart, sum.VzEnd + f.VzEnd, sum.MxStart + f.MxStart, sum.MxEnd + f.MxEnd);
                (sum.MyStart, sum.MyEnd, sum.MzStart, sum.MzEnd) = (sum.MyStart + f.MyStart, sum.MyEnd + f.MyEnd, sum.MzStart + f.MzStart, sum.MzEnd + f.MzEnd);
            }
            forces[p] = sum;
        }
        var moves = new double[runs[0].Moves.Length];
        foreach (var r in runs) for (var i = 0; i < moves.Length; i++) moves[i] += r.Moves[i];
        return MemberDiagrams.Of(Structure, member, p => forces[p], runs.Select(r => (r.Case, 1.0)).ToArray(), moves);
    }

    /// <summary>Forces and movement along a member under a combination with second-order effects, the frame leaning the way that is worst for it, and what that run is called.</summary>
    public (MemberDiagram Diagram, string Name)? Worst(int member, FrameCombination of) => Worst(member, Runs.Where(r => r.Combination == of.Name).ToArray());

    /// <summary>The forces a member was checked with: under the combination that is hardest on it, or its live loads when it is how far it sags.</summary>
    public MemberDiagram? Governing(int member)
    {
        var live = Structure.Input.Cases.Where(c => c.Nature is LoadNature.Live or LoadNature.RoofLive or LoadNature.Snow).ToArray();
        return Members[member].Combination == FrameChecks.LiveAlone ? Along(member, live) : Worst(member, Runs)?.Diagram;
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
internal sealed record CaseRun(CaseLoads Case, ElementForces3D[] Forces, double[] Moves);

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

    public string Name => Lean.Length > 0 ? $"{Combination}, leaning {Lean}" : Combination;
}

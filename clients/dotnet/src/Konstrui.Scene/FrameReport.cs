namespace Konstrui.Scene;

/// <summary>Whether the frame passes its first check. <see cref="Incomplete"/>: something could not be used or checked, or there are no loads, so it is not said to pass.</summary>
public enum ReportState : byte { Passes, Fails, Incomplete }

/// <summary>
/// What a stretch of a member is checked for, kN, kNm and m: compression and tension as separate sizes, moments as the
/// largest along it, the two end moments about the strong axis with their signs, and the lengths free to buckle about
/// the strong and the weak axis (0 when a slab holds it).
/// </summary>
public readonly record struct Demand(double Compression, double Tension, double Shear, double My, double Mz, double MyStart, double MyEnd, double Strong, double Weak);

/// <summary>One check of a member, where and when it is hardest.</summary>
/// <param name="Clause">Of EN 1993-1-1, or NA for its UK National Annex.</param>
/// <param name="Unit">Of demand and capacity. Empty for a check that adds several parts up, which has neither.</param>
/// <param name="Part">How much of it is used up: 1 is all of it.</param>
/// <param name="Of">What it was checked for. All zero for a deflection.</param>
public sealed record CheckReport(string Name, string Clause, double Demand, double Capacity, string Unit, double Part, string Combination, Demand Of);

/// <summary>How one member does: the part of its hardest check used up (not a number when it was not checked, with the reason why).</summary>
public sealed record MemberReport(double Use, string Check, string Forces, string Combination, string NotChecked)
{
    public bool Checked => !double.IsNaN(Use);
    /// <summary>Every check that was made, the hardest first.</summary>
    public IReadOnlyList<CheckReport> Checks { get; init; } = Array.Empty<CheckReport>();
}

/// <summary>What forces are the forces of.</summary>
public enum UnderKind : byte
{
    /// <summary>For each member, the combination that governs it.</summary>
    Governing,
    /// <summary>At each place, the largest of all strength combinations, with its sign.</summary>
    Envelope,
    Ultimate, Serviceability,
    /// <summary>One load case by itself.</summary>
    Case,
}

/// <summary>A point the frame stands on, what stands there, and the most and least any strength combination pushes it down, kN (below zero it is lifted).</summary>
public sealed record SupportReport(Point3 At, string Name, double Most, double Least);

/// <summary>
/// The forces and movement along every member under one load. One entry for each member of the frame that was
/// analysed, in its order, empty for one that was left out: rows of <see cref="Numbers"/> numbers, one row for each
/// place along the member. Where a force jumps the place comes twice.
/// </summary>
/// <param name="Element">Revit's load case, or 0 for forces that belong to no one case.</param>
/// <param name="WithOwnWeight">The frame's own weight is in it as well.</param>
public sealed record ForcesUnder(long Element, string Name, bool WithOwnWeight, IReadOnlyList<float[]> Along)
{
    /// <summary>Metres from the start; N, Vy, Vz (kN), T, My, Mz (kNm); Ux, Uy, Uz (m). As in the analysis: tension and sagging are positive, z is the way the web runs.</summary>
    public const int Numbers = 10;
    public UnderKind Kind { get; init; } = UnderKind.Case;
    /// <summary>What each support gives back, in the report's order of supports: Fx, Fy, Fz (kN), Mx, My, Mz (kNm), in the building's directions. For the governing combination and the envelope, where it is pushed down hardest.</summary>
    public float[] Reactions { get; init; } = Array.Empty<float>();
    /// <summary>For each storey, how far the column that leans most does so between its floors, and over what height (both m). Empty for the governing combination and the envelope.</summary>
    public float[] Drift { get; init; } = Array.Empty<float>();
}

/// <summary>What an analysis found, in a form that Revit's side can show and keep without knowing how it was done.</summary>
public sealed record FrameReport(string Headline, ReportState State, double Seconds, string Acts, IReadOnlyList<string> Facts, IReadOnlyList<string> Problems, IReadOnlyList<string> Notes,
    IReadOnlyList<string> Lacks, IReadOnlyList<MemberReport> Members, IReadOnlyList<ForcesUnder> Forces)
{
    /// <summary>What worked it out.</summary>
    public string Engine { get; init; } = "";
    public IReadOnlyList<SupportReport> Supports { get; init; } = Array.Empty<SupportReport>();
    /// <summary>How high the top of each storey is, from the lowest, m.</summary>
    public IReadOnlyList<double> Storeys { get; init; } = Array.Empty<double>();
}

/// <summary>What the analysing program tells Revit's side, in this order: any number of <see cref="Progress"/>, then one of the others.</summary>
public enum FromAnalysis : byte
{
    /// <summary>What it is working on, in words.</summary>
    Progress = 1,
    /// <summary>It is done (<see cref="FrameReport"/>).</summary>
    Report,
    /// <summary>The frame cannot be analysed as it is, and why, for the user.</summary>
    Problem,
    /// <summary>Something went wrong in the analysis itself.</summary>
    Failed,
    /// <summary>The loads and combinations the file lacks, of the sizes asked for (<see cref="FrameLoadings"/>). Nothing was analysed.</summary>
    Loads,
}

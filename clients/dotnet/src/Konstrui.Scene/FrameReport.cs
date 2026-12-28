namespace Konstrui.Scene;

/// <summary>Whether the frame passes its first check. <see cref="Incomplete"/>: something could not be used or checked, or there are no loads, so it is not said to pass.</summary>
public enum ReportState : byte { Passes, Fails, Incomplete }

/// <summary>How one member does: the part of its hardest check used up (not a number when it was not checked, with the reason why).</summary>
public sealed record MemberReport(double Use, string Check, string Forces, string Combination, string NotChecked)
{
    public bool Checked => !double.IsNaN(Use);
}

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
}

/// <summary>What an analysis found, in a form that Revit's side can show and keep without knowing how it was done.</summary>
public sealed record FrameReport(string Headline, ReportState State, double Seconds, string Acts, IReadOnlyList<string> Facts, IReadOnlyList<string> Problems, IReadOnlyList<string> Notes,
    IReadOnlyList<string> Lacks, IReadOnlyList<MemberReport> Members, IReadOnlyList<ForcesUnder> Forces);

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

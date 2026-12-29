using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>What of an analysis to show in a Revit view.</summary>
internal enum Shown { Utilisation, Status, Sections, Bending, Shear, Axial, MinorBending, Deflection, Reactions, Drift }

/// <summary>The numbers behind each drawing, the same for the drawing, the lists and the member's diagrams. Knows nothing of Revit's own types.</summary>
internal static class ShownValues
{
    public static string Name(Shown what) => what switch
    {
        Shown.Utilisation => "Utilisation", Shown.Status => "Design status", Shown.Sections => "Section sizes", Shown.Bending => "Bending moment", Shown.MinorBending => "Minor-axis bending", Shown.Shear => "Shear force", Shown.Axial => "Axial force",
        Shown.Deflection => "Deflection", Shown.Reactions => "Reactions", _ => "Storey drift",
    };

    /// <summary>What belongs to a member's design and not to one load.</summary>
    public static bool IsDesign(Shown what) => what is Shown.Utilisation or Shown.Status or Shown.Sections;

    public static string Unit(Shown what) => what switch { Shown.Utilisation or Shown.Status => "%", Shown.Sections => "", Shown.Bending or Shown.MinorBending => "kNm", Shown.Deflection or Shown.Drift => "mm", _ => "kN" };

    /// <summary>The value at one row of a member's numbers, in the unit it is shown in. Deflection is how far down, whichever way the member lies.</summary>
    public static double At(Shown what, FrameMember member, float[] rows, int row)
    {
        if (what is Shown.Bending or Shown.MinorBending or Shown.Shear or Shown.Axial) return rows[row + what switch { Shown.Bending => 5, Shown.MinorBending => 6, Shown.Shear => 3, _ => 1 }];
        return -1000 * Moved(member, rows, row).Z;
    }

    /// <summary>How a place on a member moves, in the building's directions, metres.</summary>
    public static Point3 Moved(FrameMember member, float[] rows, int row)
    {
        var x = (member.End - member.Start).Unit();
        var (y, z) = MemberAxes.Of(member);
        return rows[row + 7] * x + rows[row + 8] * y + rows[row + 9] * z;
    }

    /// <summary>The value of the largest size along a member, with its sign.</summary>
    public static double Peak(Shown what, FrameMember member, float[] rows)
    {
        var most = 0.0;
        for (var r = 0; r < rows.Length; r += ForcesUnder.Numbers) if (At(what, member, rows, r) is var v && Math.Abs(v) > Math.Abs(most)) most = v;
        return most;
    }

    /// <summary>
    /// The load to show something under: the one that is chosen if it suits. Deflection and drift are serviceability's, so from a
    /// strength combination they go to a serviceability one (for drift, the one that drifts most) or else a load case. Forces go back
    /// to the governing combination.
    /// </summary>
    public static int Suited(FrameReport report, Shown what, int chosen)
    {
        var kind = report.Forces[chosen].Kind;
        var service = kind is UnderKind.Serviceability or UnderKind.Case;
        if (what is not (Shown.Deflection or Shown.Drift)) return kind == UnderKind.Serviceability ? 0 : chosen;
        if (service && (what == Shown.Deflection || DriftOf(report.Forces[chosen]) > 1e-6)) return chosen;
        var fit = Enumerable.Range(0, report.Forces.Count).Where(i => report.Forces[i].Kind == UnderKind.Serviceability).ToArray();
        if (fit.Length == 0) fit = Enumerable.Range(0, report.Forces.Count).Where(i => report.Forces[i].Kind == UnderKind.Case).ToArray();
        return fit.Length == 0 ? chosen : what == Shown.Deflection ? fit[0] : fit.MaxBy(i => DriftOf(report.Forces[i]));
    }

    /// <summary>The largest lean of any storey, as a part of its height.</summary>
    private static double DriftOf(ForcesUnder f) => Enumerable.Range(0, f.Drift.Length / 2).Select(i => f.Drift[2 * i + 1] > 0 ? f.Drift[2 * i] / f.Drift[2 * i + 1] : 0.0).DefaultIfEmpty(0).Max();
}

/// <summary>A frame member's own directions, as the analysis takes them: z the way its web runs, y across.</summary>
internal static class MemberAxes
{
    public static (Point3 Y, Point3 Z) Of(FrameMember m)
    {
        var x = (m.End - m.Start).Unit();
        var z = m.Web - m.Web.Dot(x) * x;
        if (z.Length < 1e-3) z = Math.Abs(x.Z) < 0.9 ? new Point3(0, 0, 1) - x.Z * x : new Point3(0, 1, 0) - x.Y * x;
        z = z.Unit();
        return (z.Cross(x), z);
    }
}

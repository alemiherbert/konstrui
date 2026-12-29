using Konstrui.Scene;

namespace Konstrui.Analysis;

/// <summary>What a stretch of a member feels, kN and kNm: compression and tension as separate sizes, moments as the largest along it, and the two end moments about y with their signs.</summary>
public readonly record struct Forces(double Compression, double Tension, double Shear, double My, double Mz, double MyStart, double MyEnd);

/// <summary>How much of a check is used up (1 is all of it), and which one it is.</summary>
public readonly record struct Use(double Part, string Check);

/// <summary>
/// Checks of a steel member to EN 1993-1-1 with the UK National Annex values (both factors 1.0).
/// Unknown shapes and Class 4 sections are not covered: they give null, never a pass.
/// </summary>
public static class SteelCheck
{
    private static readonly double[] Thicknesses = { 0.016, 0.040, 0.063, 0.080, 0.100 };
    private static readonly Dictionary<int, double[]> Grades = new()
    {
        [235] = new double[] { 235, 225, 215, 215, 215 }, [275] = new double[] { 275, 265, 255, 245, 235 },
        [355] = new double[] { 355, 345, 335, 325, 315 }, [460] = new double[] { 460, 440, 430, 410, 400 },
    };

    /// <summary>Yield strength for a thickness in metres (EN 10025, as the UK annex asks), or as given for grades it does not know.</summary>
    public static double Yield(double grade, double thick)
    {
        if (!Grades.TryGetValue((int)Math.Round(grade), out var by) || Math.Abs(grade - by[0]) > 0.5) return grade;
        var i = Array.FindIndex(Thicknesses, t => thick <= t + 1e-9);
        return by[i < 0 ? ^1 : i];
    }

    private static double Epsilon(double fy) => Math.Sqrt(235 / fy);

    /// <summary>Section class with this axial force, 1 to 4 (Table 5.2).</summary>
    public static int Class(FrameSection s, SectionValues v, double fy, double compression)
    {
        var e = Epsilon(fy);
        static int By(double slender, double one, double two, double three) => slender <= one ? 1 : slender <= two ? 2 : slender <= three ? 3 : 4;
        // A part held at both edges, bent and squeezed together: how much of it is in compression decides.
        int Web(double deep, double thick, int webs)
        {
            var a = Math.Min(1, 0.5 * (1 + compression / (webs * deep * thick * fy * 1000)));
            var spread = Math.Min(1, 2 * compression / (v.Area * fy * 1000) - 1);
            return By(deep / thick, a > 0.5 ? 396 * e / (13 * a - 1) : 36 * e / a, a > 0.5 ? 456 * e / (13 * a - 1) : 41.5 * e / a, 42 * e / (0.67 + 0.33 * spread));
        }
        return s.Shape switch
        {
            SectionShape.I => Math.Max(By((s.Width - s.Web - 2 * s.Radius) / 2 / s.Flange, 9 * e, 10 * e, 14 * e), Web(s.Depth - 2 * s.Flange - 2 * s.Radius, s.Web, 1)),
            SectionShape.Tube => Math.Max(By((s.Width - 3 * s.Web) / s.Web, 33 * e, 38 * e, 42 * e), Web(s.Depth - 3 * s.Web, s.Web, 2)),
            SectionShape.Pipe => By(s.Depth / s.Web, 50 * e * e, 70 * e * e, 90 * e * e),
            SectionShape.Bar or SectionShape.Rod => 1,
            _ => 4,
        };
    }

    /// <summary>Resistance to buckling sideways about each axis, kN (6.3.1). Hollow sections are taken as hot finished.</summary>
    public static (double Y, double Z) Buckling(FrameSection s, SectionValues v, double fy, double e, double ly, double lz)
    {
        var (y, z) = Slenderness(v, fy, e, ly, lz);
        var (ay, az) = s.Shape switch
        {
            SectionShape.I when s.Depth / s.Width > 1.2 => s.Flange <= 0.04 ? (0.21, 0.34) : (0.34, 0.49),
            SectionShape.I => s.Flange <= 0.1 ? (0.34, 0.49) : (0.76, 0.76),
            SectionShape.Pipe or SectionShape.Tube => (0.21, 0.21),
            _ => (0.49, 0.49),
        };
        var all = v.Area * fy * 1000;
        return (Reduction(y, ay) * all, Reduction(z, az) * all);
    }

    private static (double Y, double Z) Slenderness(SectionValues v, double fy, double e, double ly, double lz)
    {
        var one = Math.PI * Math.Sqrt(e / fy);
        return (ly / Math.Sqrt(v.Iy / v.Area) / one, lz / Math.Sqrt(v.Iz / v.Area) / one);
    }

    private static double Reduction(double slender, double imperfection)
    {
        if (slender <= 0.2) return 1;
        var p = 0.5 * (1 + imperfection * (slender - 0.2) + slender * slender);
        return Math.Min(1, 1 / (p + Math.Sqrt(p * p - slender * slender)));
    }

    /// <summary>
    /// Resistance to bending when the beam can twist sideways over a length, kNm (6.3.2.3 with the UK annex;
    /// 6.3.2.2 for a solid bar). <paramref name="c1"/> is for the moment's shape. Tubes do not twist.
    /// </summary>
    public static double SideBuckling(FrameSection s, SectionValues v, double fy, double e, double length, double c1, double? modulus = null)
    {
        var full = (modulus ?? v.PlasticY) * fy * 1000;
        if (length <= 0 || s.Shape is not (SectionShape.I or SectionShape.Bar)) return full;
        double ek = e * 1000, gk = ek / 2.6;
        var critical = c1 * Math.PI * Math.PI * ek * v.Iz / (length * length) * Math.Sqrt(v.Iw / v.Iz + length * length * gk * v.It / (Math.PI * Math.PI * ek * v.Iz));
        var slender = Math.Sqrt(full / critical);
        var (imperfection, from, b) = s.Shape == SectionShape.Bar ? (0.76, 0.2, 1.0) : (s.Depth / s.Width) switch { <= 2 => (0.34, 0.4, 0.75), <= 3.1 => (0.49, 0.4, 0.75), _ => (0.76, 0.4, 0.75) };
        if (slender <= from) return full;
        var p = 0.5 * (1 + imperfection * (slender - from) + b * slender * slender);
        var most = Math.Min(1, 1 / (slender * slender));
        var x = Math.Min(most, 1 / (p + Math.Sqrt(p * p - b * slender * slender)));
        if (s.Shape == SectionShape.I) x = Math.Min(most, x / Math.Min(1, 1 - 0.5 * (1 - 1 / Math.Sqrt(c1)) * (1 - 2 * Math.Pow(slender - 0.8, 2))));
        return x * full;
    }

    // SCI NCCI SN003b, Table 3.1: end moments only, for the ratio of the smaller to the larger from 1 (the same all along) to -1.
    private static readonly double[] Shapes = { 1.00, 1.14, 1.31, 1.52, 1.77, 2.05, 2.33, 2.57, 2.55 };

    /// <summary>C1 for a moment that runs in a straight line between two end moments.</summary>
    public static double MomentShape(double one, double other)
    {
        var (large, small) = Math.Abs(one) >= Math.Abs(other) ? (one, other) : (other, one);
        if (large == 0) return 1;
        var at = (1 - Math.Clamp(small / large, -1, 1)) * 4;
        var i = Math.Min((int)at, Shapes.Length - 2);
        return Shapes[i] + (Shapes[i + 1] - Shapes[i]) * (at - i);
    }

    /// <summary>The hardest check on a stretch of a member, or null when the section is not covered.</summary>
    /// <param name="ly">Length free to buckle about the strong axis, m.</param>
    /// <param name="lz">The same about the weak axis, and to twist; 0 when a slab holds it.</param>
    public static Use? Of(FrameSection s, SectionValues v, FrameMaterial m, Forces f, double ly, double lz)
    {
        var rows = new List<CheckRow>();
        return All(s, v, m, f, ly, lz, rows) ? Hardest(rows) : null;
    }

    public static Use Hardest(List<CheckRow> rows)
    {
        var worst = new Use(0, "");
        foreach (var r in rows) if (r.Part > worst.Part * (1 + 1e-9)) worst = new(r.Part, r.Mostly ?? r.Name);
        return worst;
    }

    /// <summary>Every check on a stretch of a member, added to a list. False when the section is not covered: unknown, or Class 4.</summary>
    public static bool All(FrameSection s, SectionValues v, FrameMaterial m, Forces f, double ly, double lz, List<CheckRow> rows)
    {
        if (!m.Steel || m.Yield <= 0 || s.Shape == SectionShape.Other) return false;
        var fy = Yield(m.Yield, s.Shape switch { SectionShape.I => Math.Max(s.Flange, s.Web), SectionShape.Bar => Math.Min(s.Depth, s.Width), SectionShape.Rod => s.Depth, _ => s.Web });
        var kind = Class(s, v, fy, f.Compression);
        if (kind == 4) return false;
        var (wy, wz) = kind <= 2 ? (v.PlasticY, v.PlasticZ) : (v.ElasticY, v.ElasticZ);
        var vc = v.ShearZ * fy * 1000 / Math.Sqrt(3);
        var shear = f.Shear / vc;
        var left = shear > 0.5 ? Math.Max(1 - Math.Pow(2 * shear - 1, 2), 0.01) : 1; // 6.2.8, taken on the whole section
        double my = wy * fy * 1000 * left, mz = wz * fy * 1000 * left, n = v.Area * fy * 1000;
        void Row(string name, string clause, double demand, double capacity, string unit) { if (demand > 0) rows.Add(new(name, clause, demand, capacity, unit, demand / capacity)); }
        void Sum(string name, string clause, double part, string? mostly) => rows.Add(new(name, clause, 0, 0, "", part, mostly));

        // The cross-section itself.
        var bending = left < 1 ? "6.2.8" : "6.2.5";
        Row("Compression", "6.2.4", f.Compression, n, "kN");
        Row("Tension", "6.2.3", f.Tension, n, "kN");
        Row("Bending", bending, f.My, my, "kNm");
        Row("Minor-axis bending", bending, f.Mz, mz, "kNm");
        Row("Shear", "6.2.6", f.Shear, vc, "kN");
        double bent = f.My / my + f.Mz / mz, axial = Math.Max(f.Compression, f.Tension) / n;
        if (axial > 0 && bent > 0 || f.My > 0 && f.Mz > 0) // the parts added up
            Sum("Axial and bending", "6.2.1(7)", axial + bent, bent < 0.02 * axial ? f.Compression > f.Tension ? "Compression" : "Tension" : axial < 0.02 * bent ? "Bending" : null);

        // Bent and free to twist.
        var atEnd = f.My <= 1.02 * Math.Max(Math.Abs(f.MyStart), Math.Abs(f.MyEnd));
        var mb = SideBuckling(s, v, fy, m.E, lz, atEnd ? MomentShape(f.MyStart, f.MyEnd) : 1, wy) * left;
        const string twist = "Lateral torsional buckling";
        if (mb < my * (1 - 1e-9))
        {
            Row(twist, "6.3.2", f.My, mb, "kNm");
            if (f.My > 0 && f.Mz > 0) Sum("Bending about both axes, buckling", "6.3.3", f.My / mb + f.Mz / mz, f.Mz / mz < 0.1 * f.My / mb ? twist : null);
        }

        // Squeezed: 6.3.3 with Annex B, and 0.9 for the moment's shape, as for a frame that sways.
        if (f.Compression > 0)
        {
            const double cm = 0.9;
            var r = Buckling(s, v, fy, m.E, ly, lz);
            var (ny, nz) = (f.Compression / r.Y, f.Compression / r.Z);
            Row("Flexural buckling", "6.3.1", f.Compression, Math.Min(r.Y, r.Z), "kN");
            if (bent == 0) return true;
            var (y, z) = Slenderness(v, fy, m.E, ly, lz);
            var open = s.Shape is SectionShape.I or SectionShape.Bar; // can twist: Table B.2, else B.1
            double kyy, kzz, kyz, kzy;
            if (kind <= 2)
            {
                kyy = cm * (1 + Math.Clamp(y - 0.2, 0, 0.8) * ny);
                kzz = open ? cm * (1 + Math.Clamp(2 * z - 0.6, 0, 1.4) * nz) : cm * (1 + Math.Clamp(z - 0.2, 0, 0.8) * nz);
                kyz = 0.6 * kzz;
                kzy = !open ? 0.6 * kyy : z < 0.4 ? Math.Min(0.6 + z, 1 - 0.1 * z * nz / (cm - 0.25)) : 1 - 0.1 * Math.Min(z, 1) * nz / (cm - 0.25);
            }
            else
            {
                kyy = cm * (1 + 0.6 * Math.Min(y, 1) * ny);
                kzz = cm * (1 + 0.6 * Math.Min(z, 1) * nz);
                kyz = kzz;
                kzy = open ? 1 - 0.05 * Math.Min(z, 1) * nz / (cm - 0.25) : 0.8 * kyy;
            }
            var one = ny + kyy * f.My / mb + kyz * f.Mz / mz;
            var two = nz + kzy * f.My / mb + kzz * f.Mz / mz;
            Sum("Axial and bending, buckling", "6.3.3", Math.Max(one, two), f.My / mb + f.Mz / mz < 0.02 * Math.Max(ny, nz) ? "Flexural buckling" : null);
        }
        return true;
    }
}

/// <summary>One check of one stretch: the names are the standard's. A check that adds several parts up has no demand or capacity of its own, and says when it is nearly all one of them.</summary>
public readonly record struct CheckRow(string Name, string Clause, double Demand, double Capacity, string Unit, double Part, string? Mostly = null);

/// <summary>What another section would do for a member, with the forces it has now. An estimate: stiffer members draw more, so only a new analysis settles it.</summary>
public static class SectionTrial
{
    /// <summary>The part used of its hardest check, and which. Null when the member was not checked or the section can't be.</summary>
    public static Use? Of(MemberReport member, FrameSection now, FrameSection next, FrameMaterial material)
    {
        if (!member.Checked || SectionValues.Of(next) is not { } v || SectionValues.Of(now) is not { } was) return null;
        var worst = new Use(0, member.Check);
        var rows = new List<CheckRow>();
        foreach (var c in member.Checks)
        {
            var use = new Use(c.Part * was.Iy / v.Iy, c.Name); // a deflection goes with the stiffness
            if (c.Of != default)
            {
                rows.Clear();
                var d = c.Of;
                if (!SteelCheck.All(next, v, material, new(d.Compression, d.Tension, d.Shear, d.My, d.Mz, d.MyStart, d.MyEnd), d.Strong, d.Weak, rows)) return null;
                use = SteelCheck.Hardest(rows);
            }
            if (use.Part > worst.Part) worst = use;
        }
        return worst;
    }
}

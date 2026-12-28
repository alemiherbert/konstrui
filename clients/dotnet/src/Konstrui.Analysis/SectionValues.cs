using Konstrui.Scene;

namespace Konstrui.Analysis;

/// <summary>
/// What the analysis and the checks need of a cross-section, in metres. y is the strong axis of an I
/// section (its web is along z); a shear area goes with the direction of the force.
/// </summary>
public sealed record SectionValues(double Area, double Iy, double Iz, double It, double Iw, double PlasticY, double PlasticZ, double ElasticY, double ElasticZ, double ShearY, double ShearZ)
{
    /// <summary>Works them out from the section's sizes, or takes Revit's own for other shapes. Null when the sizes make no section.</summary>
    public static SectionValues? Of(FrameSection s)
    {
        double h = s.Depth, b = s.Width, w = s.Web, f = s.Flange;
        return s.Shape switch
        {
            SectionShape.I when w > 0 && f > 0 && w < b && 2 * f < h => ISection(h, b, w, f, Math.Clamp(s.Radius, 0, Math.Min((h - 2 * f) / 2, (b - w) / 2))),
            SectionShape.Tube when w > 0 && 2 * w < Math.Min(h, b) => // corners not given: as EN 10210-2 has them
                s.Radius > w ? Tube(h, b, w, s.Radius, s.Radius - w) : Tube(h, b, w, 1.5 * w, w),
            SectionShape.Pipe when w > 0 && 2 * w < h => Round(h, h - 2 * w),
            SectionShape.Rod when h > 0 => Round(h, 0),
            SectionShape.Bar when h > 0 && b > 0 => Bar(h, b),
            SectionShape.Other when s.Area > 0 && s.Strong > 0 && s.Weak > 0 => new(s.Area, s.Strong, s.Weak, s.Torsion > 0 ? s.Torsion : Math.Pow(s.Area, 4) / (40 * (s.Strong + s.Weak)), 0, 0, 0, 0, 0, s.Area / 2, s.Area / 2),
            _ => null,
        };
    }

    private static SectionValues ISection(double h, double b, double w, double f, double r)
    {
        // The fillet between two edges at right angles: its area, how far its centre is from them, and its own stiffness.
        var fillet = (1 - Math.PI / 4) * r * r;
        var off = r * (10 - 3 * Math.PI) / (12 - 3 * Math.PI);
        var own = Math.Pow(r, 4) * (1.0 / 3 - Math.PI / 16 - Math.Pow(10 - 3 * Math.PI, 2) / (36 * (4 - Math.PI)));
        var d = h - 2 * f;
        var area = 2 * b * f + d * w + 4 * fillet;
        var iy = (b * h * h * h - (b - w) * d * d * d) / 12 + 4 * (own + fillet * Math.Pow(d / 2 - off, 2));
        var iz = (2 * f * b * b * b + d * w * w * w) / 12 + 4 * (own + fillet * Math.Pow(w / 2 + off, 2));
        // Torsion of a rolled section with fillets: El Darwish and Johnston, as in SCI P385.
        var a = -0.042 + 0.2204 * w / f + 0.1355 * r / f - 0.0865 * r * w / (f * f) - 0.0725 * w * w / (f * f);
        var circle = (Math.Pow(f + r, 2) + (r + 0.25 * w) * w) / (2 * r + f);
        var it = 2.0 / 3 * b * f * f * f + d * w * w * w / 3 + 2 * a * Math.Pow(circle, 4) - 0.420 * Math.Pow(f, 4);
        var plasticY = b * f * (h - f) + w * d * d / 4 + 4 * fillet * (d / 2 - off);
        var plasticZ = b * b * f / 2 + d * w * w / 4 + 4 * fillet * (w / 2 + off);
        return new(area, iy, iz, it, iz * Math.Pow(h - f, 2) / 4, plasticY, plasticZ, 2 * iy / h, 2 * iz / b, 2 * b * f, Math.Max(area - 2 * b * f + (w + 2 * r) * f, d * w)); // EN 1993-1-1 6.2.6(3)
    }

    private static SectionValues Tube(double h, double b, double t, double outer, double inner)
    {
        outer = Math.Min(outer, Math.Min(h, b) / 2);
        inner = Math.Min(inner, Math.Min(h, b) / 2 - t);
        // A rectangle with rounded corners: the full rectangle less four corner pieces.
        static (double Area, double Iy, double Iz, double Sy, double Sz) Rounded(double h, double b, double r)
        {
            var c = (1 - Math.PI / 4) * r * r;
            var off = r * (10 - 3 * Math.PI) / (12 - 3 * Math.PI);
            var own = Math.Pow(r, 4) * (1.0 / 3 - Math.PI / 16 - Math.Pow(10 - 3 * Math.PI, 2) / (36 * (4 - Math.PI)));
            return (b * h - 4 * c, b * h * h * h / 12 - 4 * (own + c * Math.Pow(h / 2 - off, 2)), h * b * b * b / 12 - 4 * (own + c * Math.Pow(b / 2 - off, 2)),
                b * h * h / 4 - 4 * c * (h / 2 - off), h * b * b / 4 - 4 * c * (b / 2 - off));
        }
        var (x, i) = (Rounded(h, b, outer), Rounded(h - 2 * t, b - 2 * t, inner));
        var area = x.Area - i.Area;
        var (iy, iz) = (x.Iy - i.Iy, x.Iz - i.Iz);
        // Torsion of a tube: EN 10210-2, annex A.
        var middle = (outer + inner) / 2;
        var round = 2 * (b - t + (h - t)) - 2 * middle * (4 - Math.PI);
        var within = (b - t) * (h - t) - middle * middle * (4 - Math.PI);
        var k = 2 * within * t / round;
        return new(area, iy, iz, t * t * t * round / 3 + 2 * k * within, 0, x.Sy - i.Sy, x.Sz - i.Sz, 2 * iy / h, 2 * iz / b, area * b / (b + h), area * h / (b + h));
    }

    private static SectionValues Round(double outer, double inner)
    {
        var area = Math.PI / 4 * (outer * outer - inner * inner);
        var i = Math.PI / 64 * (Math.Pow(outer, 4) - Math.Pow(inner, 4));
        var plastic = (Math.Pow(outer, 3) - Math.Pow(inner, 3)) / 6;
        var shear = inner > 0 ? 2 * area / Math.PI : 0.9 * area;
        return new(area, i, i, 2 * i, 0, plastic, plastic, 2 * i / outer, 2 * i / outer, shear, shear);
    }

    private static SectionValues Bar(double h, double b)
    {
        var (thin, wide) = (Math.Min(h, b), Math.Max(h, b));
        var it = wide * thin * thin * thin * (1.0 / 3 - 0.21 * thin / wide * (1 - Math.Pow(thin / wide, 4) / 12));
        return new(b * h, b * h * h * h / 12, h * b * b * b / 12, it, 0, b * h * h / 4, h * b * b / 4, b * h * h / 6, h * b * b / 6, 5 * b * h / 6, 5 * b * h / 6);
    }
}

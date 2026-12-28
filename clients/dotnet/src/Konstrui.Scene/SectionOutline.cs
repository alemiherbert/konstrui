namespace Konstrui.Scene;

/// <summary>
/// What a cross-section's outline measures: area, stiffness about the level axis through its middle (strong
/// for a section standing on edge) and about the upright one, and its overall size. In the units given.
/// </summary>
public sealed record SectionOutline(double Area, double Strong, double Weak, double Depth, double Width)
{
    /// <summary>Measures outlines given as corners (across, up). The largest is the outside; the others are holes. Null when they enclose nothing.</summary>
    public static SectionOutline? Measure(IReadOnlyList<(double Y, double Z)[]> loops)
    {
        // Each edge with the first corner makes a triangle; signed, they add up to the outline (Green's theorem).
        // Measured from that corner, so a section drawn far from the origin loses no precision.
        var sums = loops.Where(l => l.Length > 2).Select(l =>
        {
            var (y0, z0) = l[0];
            double a = 0, y = 0, z = 0, yy = 0, zz = 0;
            for (var i = 0; i < l.Length; i++)
            {
                var (p, q) = (l[i], l[(i + 1) % l.Length]);
                double py = p.Y - y0, pz = p.Z - z0, qy = q.Y - y0, qz = q.Z - z0, c = (py * qz - qy * pz) / 2;
                a += c;
                y += c * (py + qy) / 3;
                z += c * (pz + qz) / 3;
                yy += c * (py * py + py * qy + qy * qy) / 6;
                zz += c * (pz * pz + pz * qz + qz * qz) / 6;
            }
            var way = a < 0 ? -1 : 1;
            return (Loop: l, Y0: y0, Z0: z0, A: way * a, Y: way * y, Z: way * z, YY: way * yy, ZZ: way * zz);
        }).OrderByDescending(s => s.A).ToArray();
        if (sums.Length == 0 || !(sums[0].A > 0)) return null;

        // All about the outside's first corner, holes taken away.
        var o = sums[0];
        double area = 0, my = 0, mz = 0, iyy = 0, izz = 0;
        foreach (var s in sums)
        {
            double sign = s.Loop == o.Loop ? 1 : -1, dy = s.Y0 - o.Y0, dz = s.Z0 - o.Z0;
            area += sign * s.A;
            my += sign * (s.Y + dy * s.A);
            mz += sign * (s.Z + dz * s.A);
            iyy += sign * (s.YY + 2 * dy * s.Y + dy * dy * s.A);
            izz += sign * (s.ZZ + 2 * dz * s.Z + dz * dz * s.A);
        }
        var scale = (o.Loop.Max(p => p.Z) - o.Loop.Min(p => p.Z)) * (o.Loop.Max(p => p.Y) - o.Loop.Min(p => p.Y));
        if (!(area > 1e-9 * scale)) return null;
        return new(area, izz - mz * mz / area, iyy - my * my / area, o.Loop.Max(p => p.Z) - o.Loop.Min(p => p.Z), o.Loop.Max(p => p.Y) - o.Loop.Min(p => p.Y));
    }
}

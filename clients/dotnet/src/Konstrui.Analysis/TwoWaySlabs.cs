using Konstrui.Scene;

namespace Konstrui.Analysis;

/// <summary>
/// Slabs that carry both ways: every spot of the floor goes to the member nearest to it. Between four beams that is what yield
/// lines at 45° give: triangles for the short sides and trapezoids for the long ones. It holds for bays of any shape and round openings.
/// </summary>
internal static class TwoWaySlabs
{
    /// <summary>Where a member's strip of floor stops being a straight line is looked for this closely, metres.</summary>
    private const double Fine = 0.02;

    /// <summary>What each member holds of a load over an outline. The area none holds goes in <paramref name="unheld"/>.</summary>
    public static List<Held> Spread(FrameStructure s, IReadOnlyList<Point3[]> loops, IReadOnlyList<Point3[]> slab, Point3 normal, out double unheld)
    {
        var origin = loops[0][0];
        var u = Math.Abs(normal.X) < 0.9 ? (new Point3(1, 0, 0) - normal.X * normal).Unit() : (new Point3(0, 1, 0) - normal.Y * normal).Unit();
        var v = normal.Cross(u);
        (double X, double Y) Flat(Point3 p) => ((p - origin).Dot(u), (p - origin).Dot(v));
        bool InPlane(Point3 p) => Math.Abs((p - origin).Dot(normal)) < FrameStructure.Together;
        var outline = loops.Select(l => l.Select(Flat).ToArray()).ToArray();
        var lines = Enumerable.Range(0, s.Pieces.Length).Where(i => s.Pieces[i] is var p && s.Roles[p.Member] != MemberRole.Brace && InPlane(s.Nodes[p.I]) && InPlane(s.Nodes[p.J])
                && Outline.Covers(slab[0], 0.5 * (s.Nodes[p.I] + s.Nodes[p.J]), normal, Slabs.Edge))
            .Select(i => (Piece: i, A: Flat(s.Nodes[s.Pieces[i].I]), B: Flat(s.Nodes[s.Pieces[i].J]))).ToArray();
        var area = outline.Select((l, i) => (i == 0 ? 1 : -1) * Math.Abs(Area(l))).Sum();
        var far = Math.Sqrt(outline[0].Max(p => p.X * p.X + p.Y * p.Y)) * 2 + 1;

        var all = new List<Held>();
        foreach (var line in lines)
        {
            double length = Math.Sqrt(Math.Pow(line.B.X - line.A.X, 2) + Math.Pow(line.B.Y - line.A.Y, 2)), dx = (line.B.X - line.A.X) / length, dy = (line.B.Y - line.A.Y) / length;
            // How wide the strip is that this member holds, both sides of it together, at a place along it.
            double Width(double t)
            {
                double x = line.A.X + t * dx, y = line.A.Y + t * dy, sum = 0;
                foreach (var (nx, ny) in new[] { (-dy, dx), (dy, -dx) })
                {
                    // Out to where another is as near. How much nearer this one is only gets less on the way.
                    double near = 0, end = far;
                    bool Mine(double d) { foreach (var o in lines) if (o.Piece != line.Piece && Away(x + d * nx, y + d * ny, o.A, o.B) < d - 1e-9) return false; return true; }
                    if (!Mine(1e-4)) continue;
                    if (Mine(far)) near = far;
                    else for (var i = 0; i < 40; i++) { var d = (near + end) / 2; if (Mine(d)) near = d; else end = d; }
                    sum += Inside(outline, x, y, nx, ny, near);
                }
                return sum;
            }
            var parts = new List<(double A, double B, double Wa, double Wb)>();
            void Cut(double a, double b, double wa, double wb)
            {
                double m = (a + b) / 2, wm = Width(m), slack = 1e-5 * (1 + wa + wb);
                var straight = Math.Abs(wm - (wa + wb) / 2) < slack && Math.Abs(Width((a + m) / 2) - (wa + wm) / 2) < slack && Math.Abs(Width((m + b) / 2) - (wm + wb) / 2) < slack;
                if (straight || b - a < Fine) { parts.Add((a, b, wa, wb)); return; }
                Cut(a, m, wa, wm);
                Cut(m, b, wm, wb);
            }
            const double hair = 1e-6; // at its very ends others are as near
            Cut(0, length, Width(hair), Width(length - hair));
            foreach (var p in Joined(parts)) if (p.Wa + p.Wb > 1e-6) all.Add(new(line.Piece, p.A, p.B, p.Wa, p.Wb));
        }
        // What lies off the corner of a member is nearest to its end, where nothing is straight across from it: a sliver, which goes with the rest.
        var held = all.Sum(h => h.Area);
        unheld = Math.Max(0, area - held);
        if (held > 0 && Math.Abs(area - held) < 0.03 * area)
        {
            var by = area / held;
            unheld = 0;
            return all.Select(h => h with { Wa = by * h.Wa, Wb = by * h.Wb }).ToList();
        }
        return all;
    }

    /// <summary>Stretches that go on in one straight line, as one.</summary>
    private static List<(double A, double B, double Wa, double Wb)> Joined(List<(double A, double B, double Wa, double Wb)> parts)
    {
        var all = new List<(double A, double B, double Wa, double Wb)>();
        foreach (var p in parts)
        {
            if (all.Count > 0 && all[^1] is var last && Math.Abs(last.Wb - p.Wa) < 1e-4 && Math.Abs((last.Wb - last.Wa) / (last.B - last.A) - (p.Wb - p.Wa) / (p.B - p.A)) < 1e-2) all[^1] = (last.A, p.B, last.Wa, p.Wb);
            else if (p.B - p.A < 2 * Fine && all.Count > 0 && Math.Abs(all[^1].Wb - p.Wa) < 2 * Fine && Math.Abs(p.Wb - p.Wa) < 3 * Fine) all[^1] = (all[^1].A, p.B, all[^1].Wa, p.Wb); // the few centimetres round a corner
            else all.Add(p);
        }
        return all;
    }

    private static double Away(double x, double y, (double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, t = Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / (dx * dx + dy * dy), 0, 1), px = x - a.X - t * dx, py = y - a.Y - t * dy;
        return Math.Sqrt(px * px + py * py);
    }

    /// <summary>How much of a way from a point lies within an outline and out of its openings.</summary>
    private static double Inside((double X, double Y)[][] loops, double x, double y, double nx, double ny, double length)
    {
        var cuts = new List<double> { 0, length };
        foreach (var l in loops)
            for (int i = 0, j = l.Length - 1; i < l.Length; j = i++)
            {
                double ex = l[i].X - l[j].X, ey = l[i].Y - l[j].Y, cross = nx * ey - ny * ex;
                if (Math.Abs(cross) < 1e-12) continue;
                double wx = l[j].X - x, wy = l[j].Y - y, d = (wx * ey - wy * ex) / cross, at = (wx * ny - wy * nx) / cross;
                if (at >= 0 && at <= 1 && d > 1e-9 && d < length) cuts.Add(d);
            }
        cuts.Sort();
        var sum = 0.0;
        for (var i = 1; i < cuts.Count; i++)
        {
            if (cuts[i] - cuts[i - 1] < 1e-9) continue;
            double m = (cuts[i] + cuts[i - 1]) / 2, px = x + m * nx, py = y + m * ny;
            var inside = false;
            foreach (var l in loops)
                for (int a = 0, b = l.Length - 1; a < l.Length; b = a++)
                    if (l[a].Y > py != l[b].Y > py && px < (l[b].X - l[a].X) * (py - l[a].Y) / (l[b].Y - l[a].Y) + l[a].X) inside = !inside;
            if (inside) sum += cuts[i] - cuts[i - 1];
        }
        return sum;
    }

    private static double Area((double X, double Y)[] l)
    {
        var a = 0.0;
        for (int i = 0, j = l.Length - 1; i < l.Length; j = i++) a += l[j].X * l[i].Y - l[i].X * l[j].Y;
        return a / 2;
    }
}

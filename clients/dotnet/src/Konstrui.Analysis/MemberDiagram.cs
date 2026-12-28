using Konstrui.Engine.Model;
using Konstrui.Scene;

namespace Konstrui.Analysis;

/// <summary>
/// Forces and movement along a member, at places from its start (metres). In the member's own directions: x along
/// it, z the way its web runs, y across. Kilonewtons and kilonewton-metres; N is positive in tension, My is positive
/// when the member sags (its −z side is pulled) and Mz when its −y side is, and each shear is the slope of its moment.
/// Movement in metres. Where a force jumps, the same place comes twice: just before, and just after.
/// </summary>
public sealed record MemberDiagram(double[] At, double[] N, double[] Vy, double[] Vz, double[] T, double[] My, double[] Mz, double[] Ux, double[] Uy, double[] Uz);

/// <summary>Works out what happens between the ends of a member's pieces, where the engine says nothing.</summary>
internal static class MemberDiagrams
{
    /// <summary>A piece is drawn in at least this many parts.</summary>
    private const int Parts = 4;

    public static MemberDiagram? Of(FrameStructure s, int member, ElementForces3D[] forces, IReadOnlyList<(CaseLoads Case, double Factor)> loads, double[] moves) => Of(s, member, p => forces[p], loads, moves);

    public static MemberDiagram? Of(FrameStructure s, int member, Func<int, ElementForces3D> forces, IReadOnlyList<(CaseLoads Case, double Factor)> loads, double[] moves)
    {
        var pieces = s.PiecesOf[member];
        if (pieces.Length == 0) return null;
        var rows = new List<double[]>(pieces.Length * (Parts + 1));
        var from = 0.0;
        foreach (var i in pieces)
        {
            var p = s.Pieces[i];
            foreach (var row in Piece(p, i, forces(i), loads, moves))
            {
                row[0] += from;
                // The end of one piece and the start of the next are one place, unless a force jumps there.
                if (rows.Count > 0 && Math.Abs(rows[^1][0] - row[0]) < 1e-9 && Same(rows[^1], row)) continue;
                rows.Add(row);
            }
            from += p.Length;
        }
        double[] Column(int c) => rows.Select(r => r[c]).ToArray();
        return new(Column(0), Column(1), Column(2), Column(3), Column(4), Column(5), Column(6), Column(7), Column(8), Column(9));

        static bool Same(double[] a, double[] b)
        {
            for (var c = 1; c <= 6; c++) if (Math.Abs(a[c] - b[c]) > 1e-6 * Math.Max(1, Math.Abs(a[c]))) return false;
            return true;
        }
    }

    private static IEnumerable<double[]> Piece(FramePiece p, int index, ElementForces3D f, IReadOnlyList<(CaseLoads Case, double Factor)> loads, double[] moves)
    {
        var along = loads.SelectMany(l => l.Case.Along.Where(q => q.Piece == index).Select(q => (q.A, B: Math.Min(q.B, p.Length), Qa: l.Factor * q.Qa, Qb: l.Factor * q.Qb))).Where(q => q.B > q.A).ToArray();
        var points = loads.SelectMany(l => l.Case.Points.Where(q => q.Piece == index).Select(q => (At: Math.Clamp(q.At, 0, p.Length), Force: l.Factor * q.Force))).ToArray();
        var places = Enumerable.Range(0, Parts + 1).Select(k => (X: p.Length * k / Parts, After: k == 0))
            .Concat(along.SelectMany(q => new[] { (X: q.A, After: false), (X: q.B, After: false) }))
            .Concat(points.Where(q => q.At > 1e-9 && q.At < p.Length - 1e-9).SelectMany(q => new[] { (X: q.At, After: false), (X: q.At, After: true) }))
            .Select(x => (X: Math.Clamp(x.X, 0, p.Length), x.After)).OrderBy(x => x.X).ThenBy(x => x.After).ToList();
        for (var k = places.Count - 1; k > 0; k--)
            if (places[k].X - places[k - 1].X < 1e-9 && places[k].After == places[k - 1].After) places.RemoveAt(k);

        // From the start's forces and the loads, by statics. What is left over at the far end is the second-order part: shared along the piece.
        var end = At(p.Length, true);
        var gap = new[] { 0, f.NEnd - end[1], -f.VyEnd - end[2], f.VzEnd - end[3], f.MxEnd - end[4], f.MyEnd - end[5], f.MzEnd - end[6] };
        foreach (var (x, after) in places)
        {
            var row = At(x, after || x > p.Length - 1e-9);
            for (var c = 1; c <= 6; c++) row[c] += gap[c] * x / p.Length;
            yield return row;
        }

        double[] At(double x, bool after)
        {
            Point3 push = default, turn = default; // the loads up to here, and their moment about here
            foreach (var (a, b, qa, qb) in along)
            {
                var h = Math.Min(x, b) - a;
                if (h <= 0) continue;
                var slope = 1 / (b - a) * (qb - qa);
                push += h * qa + h * h / 2 * slope;
                turn += (x - a) * (h * qa + h * h / 2 * slope) - (h * h / 2 * qa + h * h * h / 3 * slope);
            }
            foreach (var (at, force) in points)
                if (at < x - 1e-9 || after && at <= x + 1e-9) { push += force; turn += (x - at) * force; }
            var row = new double[10];
            (row[0], row[1], row[4]) = (x, f.NStart - push.Dot(p.X), f.MxStart);
            (row[3], row[5]) = (f.VzStart + push.Dot(p.Z), f.MyStart + f.VzStart * x + turn.Dot(p.Z));
            (row[2], row[6]) = (-f.VyStart - push.Dot(p.Y), f.MzStart - f.VyStart * x - turn.Dot(p.Y)); // the engine's Vy is minus the slope of its Mz
            Move(x / p.Length, row);
            return row;
        }

        // Between its ends a piece bends as a beam held by them does.
        void Move(double t, double[] row)
        {
            Point3 V(int node, int first) => new(moves[6 * node + first], moves[6 * node + first + 1], moves[6 * node + first + 2]);
            Point3 a = V(p.I, 0), b = V(p.J, 0), ra = V(p.I, 3), rb = V(p.J, 3);
            double h1 = 1 - 3 * t * t + 2 * t * t * t, h2 = t - 2 * t * t + t * t * t, h3 = 1 - h1, h4 = t * t * t - t * t;
            row[7] = (1 - t) * a.Dot(p.X) + t * b.Dot(p.X);
            row[8] = h1 * a.Dot(p.Y) + h3 * b.Dot(p.Y) + p.Length * (h2 * ra.Dot(p.Z) + h4 * rb.Dot(p.Z));
            row[9] = h1 * a.Dot(p.Z) + h3 * b.Dot(p.Z) - p.Length * (h2 * ra.Dot(p.Y) + h4 * rb.Dot(p.Y));
        }
    }
}

using Konstrui.Scene;

namespace Konstrui.Analysis;

/// <summary>Metres of slab a piece holds, along it from A to B.</summary>
internal readonly record struct Held(int Piece, double A, double B, double Wa, double Wb)
{
    public double Area => (Wa + Wb) / 2 * (B - A);
}

/// <summary>
/// The panels of the analytical model as slabs that carry what lies on them to the members in their plane,
/// both ways (<see cref="TwoWaySlabs"/>) when Revit says so. Otherwise they span one way: the way Revit says, or else across the members that run furthest in one direction in
/// total (the closely spaced floor beams, or the long sides of a bay without any). Works in any plane, so
/// for floors, sloping roofs and walls.
/// </summary>
/// <remarks>
/// Lines are drawn across the slab. On each, a load between two members is shared by the lever rule, and
/// one beyond the last member goes to it. Between two corners of anything, a member's part changes smoothly;
/// two lines at Gauss's places give each such strip's total and its centre exactly.
/// </remarks>
internal sealed class Slabs
{
    /// <summary>A member this near a slab's edge carries it, though the outline stops short of it or passes it, metres.</summary>
    public const double Edge = 0.3;
    private const double Near = FrameStructure.Together;
    private readonly FrameStructure _s;
    private readonly List<Panel> _panels = new();

    private sealed record Panel(IReadOnlyList<Point3[]> Loops, Point3 Normal, Point3 Span, bool TwoWay);

    public Slabs(FrameStructure s)
    {
        _s = s;
        foreach (var f in s.Input.Floors)
            if (NormalOf(f.Loops) is { } n) _panels.Add(new(f.Loops, n, f.Span, f.TwoWay));
    }

    /// <summary>The direction an outline faces, or null when it is not flat.</summary>
    public static Point3? NormalOf(IReadOnlyList<Point3[]> loops)
    {
        if (loops.Count == 0 || loops[0].Length < 3) return null;
        var l = loops[0];
        var n = default(Point3);
        for (var i = 0; i < l.Length; i++) n += (l[i] - l[0]).Cross(l[(i + 1) % l.Length] - l[0]);
        if (n.Length < 1e-6) return null;
        n = n.Unit();
        return l.Any(p => Math.Abs((p - l[0]).Dot(n)) > Near) ? null : n;
    }

    /// <summary>How a load all over an outline goes to the members. <paramref name="unheld"/> is the area no member holds. Null when the outline is not flat.</summary>
    public List<Held>? Spread(IReadOnlyList<Point3[]> loops, out double unheld, Point3? spanOverride = null)
    {
        unheld = 0;
        if (NormalOf(loops) is not { } normal) return null;
        if (spanOverride == null && _panels.FirstOrDefault(p => Math.Abs(p.Normal.Dot(normal)) > 0.9999 && Covers(p, Middle(loops[0]), 0)) is { TwoWay: true } both) return TwoWaySlabs.Spread(_s, loops, both.Loops, normal, out unheld);
        var l = new Lines(this, loops[0][0], normal, Middle(loops[0]), loops, spanOverride);
        var on = l.Sides(loops);
        double least = on.Min(e => e.Ua), most = on.Max(e => e.Ua);
        var stops = new List<double>();
        foreach (var u in on.Concat(l.Slab).SelectMany(e => new[] { e.Ua, e.Ub }).Concat(l.Across.SelectMany(b => new[] { b.Ui, b.Uj })).Concat(l.Meetings(on)).Where(u => u >= least && u <= most).Order())
            if (stops.Count == 0 || u - stops[^1] > 1e-6) stops.Add(u);

        var share = new List<Held>();
        Dictionary<int, double> first = new(), second = new();
        const double gauss = 0.21132486540518712; // (1 - 1/√3) / 2
        for (var i = 1; i < stops.Count; i++)
        {
            double from = stops[i - 1], width = stops[i] - from;
            unheld += width / 2 * (l.Share(from + gauss * width, on, first) + l.Share(from + (1 - gauss) * width, on, second));
            foreach (var b in first.Keys.Union(second.Keys).ToArray())
            {
                double one = first.GetValueOrDefault(b), two = second.GetValueOrDefault(b), mean = (one + two) / 2;
                var lean = (two - one) / (1 - 2 * gauss) / 2; // from the two lines out to the strip's edges
                double q0 = mean - lean, q1 = mean + lean;
                if (q0 < 0) (q0, q1) = (0, 2 * mean);
                if (q1 < 0) (q0, q1) = (2 * mean, 0);
                var (piece, ui, rate) = (l.Across[b].Piece, l.Across[b].Ui, l.Across[b].Rate);
                double a = (from - ui) / rate, c = (from + width - ui) / rate;
                (q0, q1) = (q0 * Math.Abs(rate), q1 * Math.Abs(rate)); // from width of slab to length of member
                if (a > c) (a, c, q0, q1) = (c, a, q1, q0);
                if (mean > 1e-9) share.Add(new(piece, Math.Max(a, 0), Math.Min(c, _s.Pieces[piece].Length), q0, q1));
            }
        }
        return Merged(share);
    }

    /// <summary>Which members hold a point on a slab, where on them, and how much of it each. Empty when the point is on no slab, or no member holds it.</summary>
    public List<(int Piece, double At, double Part)> Lever(Point3 at)
    {
        foreach (var p in _panels)
        {
            if (!Covers(p, at, Edge)) continue;
            var l = new Lines(this, at, p.Normal, at, p.Loops);
            return l.Lever();
        }
        return new();
    }

    private static Point3 Middle(Point3[] loop)
    {
        var sum = default(Point3);
        foreach (var p in loop) sum += p;
        return 1.0 / loop.Length * sum;
    }

    private static bool Covers(Panel p, Point3 at, double near) => Math.Abs((at - p.Loops[0][0]).Dot(p.Normal)) < Near && Outline.Covers(p.Loops[0], at, p.Normal, near);

    /// <summary>Lines across a slab: u runs along the members that hold it, v the way it spans.</summary>
    private sealed class Lines
    {
        private readonly Point3 _origin, _u, _v;
        public readonly (double Ua, double Ub, double Va, double Vb)[] Slab;
        public readonly (int Piece, double Ui, double Uj, double Vi, double Vj, double Rate)[] Across;
        private readonly int[] _panelOf; // for each side in Slab, whose it is: each panel is cut on its own, then they join

        public Lines(Slabs all, Point3 origin, Point3 normal, Point3 middle, IReadOnlyList<Point3[]> outline, Point3? spanOverride = null)
        {
            var s = all._s;
            _origin = origin;
            bool InPlane(Point3 p) => Math.Abs((p - origin).Dot(normal)) < Near;
            var panels = all._panels.Where(p => Math.Abs(p.Normal.Dot(normal)) > 0.9999 && InPlane(p.Loops[0][0])).ToArray();
            var pieces = Enumerable.Range(0, s.Pieces.Length).Where(i => s.Roles[s.Pieces[i].Member] != MemberRole.Brace && InPlane(s.Nodes[s.Pieces[i].I]) && InPlane(s.Nodes[s.Pieces[i].J])).ToArray();

            // The slab under the middle of it says which way it spans; without one, the members it touches do.
            var under = panels.FirstOrDefault(p => Covers(p, middle, 0));
            var span = spanOverride ?? under?.Span ?? default;
            span -= span.Dot(normal) * normal;
            var within = under?.Loops[0] ?? outline[0];
            _u = span.Length > 0.1 ? normal.Cross(span).Unit()
                : MainDirection(pieces.Select(i => s.Pieces[i]).Where(p => new[] { s.Nodes[p.I], s.Nodes[p.J], 0.5 * (s.Nodes[p.I] + s.Nodes[p.J]) }.Any(n => Outline.Covers(within, n, normal, Edge))), normal);
            _v = normal.Cross(_u);

            var sides = panels.SelectMany((p, i) => Sides(p.Loops).Select(e => (Side: e, Panel: i))).ToArray();
            Slab = sides.Select(e => e.Side).ToArray();
            _panelOf = sides.Select(e => e.Panel).ToArray();
            Across = pieces.Select(i => (Piece: i, Ui: U(s.Nodes[s.Pieces[i].I]), Uj: U(s.Nodes[s.Pieces[i].J]), Vi: V(s.Nodes[s.Pieces[i].I]), Vj: V(s.Nodes[s.Pieces[i].J]), Rate: s.Pieces[i].X.Dot(_u)))
                .Where(b => Math.Abs(b.Rate) > 0.17).ToArray(); // those that run the way the slab spans hold none of it
        }

        private double U(Point3 p) => (p - _origin).Dot(_u);
        private double V(Point3 p) => (p - _origin).Dot(_v);

        public (double Ua, double Ub, double Va, double Vb)[] Sides(IReadOnlyList<Point3[]> loops) =>
            loops.SelectMany(l => l.Select((a, i) => (A: a, B: l[(i + 1) % l.Length]))).Select(e => (U(e.A), U(e.B), V(e.A), V(e.B))).ToArray();

        /// <summary>Where members cross the outlines, or come near enough to count.</summary>
        public IEnumerable<double> Meetings((double Ua, double Ub, double Va, double Vb)[] load)
        {
            foreach (var e in load.Concat(Slab))
            {
                if (Math.Abs(e.Ub - e.Ua) < 1e-9) continue;
                var side = (e.Vb - e.Va) / (e.Ub - e.Ua);
                foreach (var b in Across)
                {
                    var lean = (b.Vj - b.Vi) / (b.Uj - b.Ui);
                    if (Math.Abs(side - lean) < 1e-9) continue;
                    foreach (var off in new[] { -Edge, 0, Edge })
                    {
                        var u = (e.Va - side * e.Ua + off - b.Vi + lean * b.Ui) / (lean - side);
                        if (u > Math.Min(e.Ua, e.Ub) && u < Math.Max(e.Ua, e.Ub)) yield return u;
                    }
                }
            }
        }

        private static double[] Cuts(IEnumerable<(double Ua, double Ub, double Va, double Vb)> sides, double u) =>
            sides.Where(e => e.Ua > u != e.Ub > u).Select(e => e.Va + (e.Vb - e.Va) * (u - e.Ua) / (e.Ub - e.Ua)).Order().ToArray();

        /// <summary>The stretches of slab on a line. Panels that meet, or nearly, are one.</summary>
        private List<(double From, double To)> Solid(double u)
        {
            var all = new List<(double From, double To)>();
            for (int i = 0, k = 0; i < Slab.Length; i = k)
            {
                for (k = i; k < Slab.Length && _panelOf[k] == _panelOf[i];) k++;
                var cuts = Cuts(new ArraySegment<(double, double, double, double)>(Slab, i, k - i), u);
                for (var c = 0; c + 1 < cuts.Length; c += 2) all.Add((cuts[c], cuts[c + 1]));
            }
            all.Sort();
            var joined = new List<(double From, double To)>();
            foreach (var a in all)
                if (joined.Count > 0 && a.From <= joined[^1].To + 0.05) joined[^1] = (joined[^1].From, Math.Max(joined[^1].To, a.To));
                else joined.Add(a);
            return joined;
        }

        private (int Beam, double At)[] Met(double u) => Enumerable.Range(0, Across.Length).Where(b => Across[b].Ui > u != Across[b].Uj > u)
            .Select(b => (b, Across[b].Vi + (Across[b].Vj - Across[b].Vi) * (u - Across[b].Ui) / (Across[b].Uj - Across[b].Ui))).OrderBy(b => b.Item2).ToArray();

        /// <summary>One line across a load: what each member holds of it. Returns how much nobody does.</summary>
        public double Share(double u, (double Ua, double Ub, double Va, double Vb)[] load, Dictionary<int, double> holds)
        {
            holds.Clear();
            var (cuts, solid, met) = (Cuts(load, u), Solid(u), Met(u));
            var bare = 0.0;
            for (var c = 0; c + 1 < cuts.Length; c += 2)
            {
                double at = cuts[c], end = cuts[c + 1];
                foreach (var (from, to) in solid)
                {
                    if (to <= at || from >= end) continue;
                    if (from > at) bare += Between(at, from, at, from, met, holds); // before this slab, on none
                    bare += Between(Math.Max(at, from), Math.Min(end, to), from, to, met, holds);
                    at = Math.Max(at, to);
                }
                if (end > at) bare += Between(at, end, at, end, met, holds);
            }
            return bare;
        }

        /// <summary>A load from a to b on a slab that runs from lo to hi.</summary>
        private static double Between(double a, double b, double lo, double hi, (int Beam, double At)[] met, Dictionary<int, double> holds)
        {
            if (b <= a) return 0;
            var on = met.Where(m => m.At > lo - Edge && m.At < hi + Edge).ToArray();
            if (on.Length == 0) return b - a;
            void Add(int k, double part) => holds[on[k].Beam] = holds.GetValueOrDefault(on[k].Beam) + part;
            if (a < on[0].At) Add(0, Math.Min(b, on[0].At) - a);
            if (b > on[^1].At) Add(on.Length - 1, b - Math.Max(a, on[^1].At));
            for (var k = 1; k < on.Length; k++)
            {
                double p = on[k - 1].At, q = on[k].At, x = Math.Max(a, p), y = Math.Min(b, q);
                if (y <= x) continue;
                var far = ((y - p) * (y - p) - (x - p) * (x - p)) / (2 * (q - p));
                Add(k, far);
                Add(k - 1, y - x - far);
            }
            return 0;
        }

        /// <summary>The members either side of the origin, by the lever rule.</summary>
        public List<(int Piece, double At, double Part)> Lever()
        {
            if (Across.Length == 0) return new();
            var u = Math.Clamp(0, Across.Min(b => Math.Min(b.Ui, b.Uj)) + 1e-9, Across.Max(b => Math.Max(b.Ui, b.Uj)) - 1e-9);
            if (Math.Abs(u) > Edge) return new();
            var here = Solid(u).FirstOrDefault(s => s.From <= Edge && s.To >= -Edge, (0, 0));
            var on = Met(u).Where(m => m.At > here.Item1 - Edge && m.At < here.Item2 + Edge).ToArray();
            (int, double, double) Hold((int Beam, double At) m, double part) => (Across[m.Beam].Piece, (u - Across[m.Beam].Ui) / Across[m.Beam].Rate, part);
            var above = Array.FindIndex(on, m => m.At >= 0);
            if (on.Length == 0) return new();
            if (above == 0) return new() { Hold(on[0], 1) };
            if (above < 0) return new() { Hold(on[^1], 1) };
            var far = -on[above - 1].At / (on[above].At - on[above - 1].At);
            return new List<(int, double, double)> { Hold(on[above - 1], 1 - far), Hold(on[above], far) }.Where(h => h.Item3 > 1e-9).ToList();
        }
    }

    /// <summary>The direction most metres of member run in.</summary>
    private static Point3 MainDirection(IEnumerable<FramePiece> pieces, Point3 normal)
    {
        var ways = new List<(Point3 Way, double Length)>();
        foreach (var p in pieces)
        {
            var i = ways.FindIndex(w => Math.Abs(w.Way.Dot(p.X)) > 0.996); // within 5°
            if (i < 0) ways.Add((p.X, p.Length));
            else ways[i] = (ways[i].Way, ways[i].Length + p.Length);
        }
        var way = ways.Count == 0 ? Math.Abs(normal.X) < 0.9 ? new Point3(1, 0, 0) : new(0, 1, 0) : ways.MaxBy(w => w.Length).Way;
        return (way - way.Dot(normal) * normal).Unit();
    }

    /// <summary>Puts back together what the strips cut, where the slab goes on the same.</summary>
    private static List<Held> Merged(List<Held> share)
    {
        var all = new List<Held>();
        foreach (var l in share.OrderBy(l => l.Piece).ThenBy(l => l.A))
            if (all.Count > 0 && all[^1] is var last && last.Piece == l.Piece && Math.Abs(last.B - l.A) < 1e-6 && Math.Abs(last.Wa - last.Wb) < 1e-9 && Math.Abs(l.Wa - l.Wb) < 1e-9 && Math.Abs(last.Wa - l.Wa) < 1e-9)
                all[^1] = last with { B = l.B };
            else all.Add(l);
        return all;
    }
}

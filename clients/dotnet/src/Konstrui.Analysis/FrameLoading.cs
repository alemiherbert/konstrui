using Konstrui.Scene;

namespace Konstrui.Analysis;

/// <summary>A load along a piece, from A to B (metres from its start), in kN/m at each and in the building's directions.</summary>
public readonly record struct PieceLoad(int Piece, double A, double B, Point3 Qa, Point3 Qb)
{
    public Point3 Total => (B - A) / 2 * (Qa + Qb);
}

/// <summary>A force on a piece, metres from its start.</summary>
public readonly record struct PiecePoint(int Piece, double At, Point3 Force);

public readonly record struct NodeLoad(int Node, Point3 Force, Point3 Moment);

/// <summary>One load case, brought to the frame.</summary>
public sealed class CaseLoads
{
    public required FrameCase Case { get; init; }
    public List<PieceLoad> Along { get; } = new();
    public List<PiecePoint> Points { get; } = new();
    public List<NodeLoad> Nodes { get; } = new();
    /// <summary>All of it added up, kN.</summary>
    public Point3 Total { get; private set; }
    /// <summary>What each node takes of what pushes down, kN, for the forces a frame out of plumb feels.</summary>
    public double[] Down { get; private set; } = Array.Empty<double>();
    /// <summary>For each piece, the moment its own loads would put in its middle if it only rested on its ends, kNm, by the direction they push in: along its web, and across.</summary>
    internal (double Web, double Across)[] Middle { get; private set; } = Array.Empty<(double, double)>();
    /// <summary>The loads on each piece that has any: a diagram asks for one piece's, thousands of times.</summary>
    internal ILookup<int, PieceLoad> AlongOf => _alongOf ??= Along.ToLookup(l => l.Piece);
    internal ILookup<int, PiecePoint> PointsOf => _pointsOf ??= Points.ToLookup(l => l.Piece);
    private ILookup<int, PieceLoad>? _alongOf;
    private ILookup<int, PiecePoint>? _pointsOf;
    public bool IsEmpty => Along.Count + Points.Count + Nodes.Count == 0;

    /// <summary>Adds everything up, once all of it is in.</summary>
    internal void AddUp(FrameStructure s)
    {
        (_alongOf, _pointsOf) = (null, null);
        Down = new double[s.Nodes.Length];
        Total = default;
        void At(int piece, double from, Point3 force)
        {
            var p = s.Pieces[piece];
            Total += force;
            Down[p.I] -= force.Z * (1 - from / p.Length);
            Down[p.J] -= force.Z * from / p.Length;
        }
        foreach (var l in Along)
        {
            // Two triangles: each has its middle a third of the way from its high end.
            var w = (l.B - l.A) / 2;
            At(l.Piece, l.A + (l.B - l.A) / 3, w * l.Qa);
            At(l.Piece, l.B - (l.B - l.A) / 3, w * l.Qb);
        }
        foreach (var l in Points) At(l.Piece, l.At, l.Force);
        foreach (var l in Nodes) { Total += l.Force; Down[l.Node] -= l.Force.Z; }

        Middle = new (double, double)[s.Pieces.Length];
        void Bend(int piece, Point3 moment)
        {
            var p = s.Pieces[piece];
            Middle[piece] = (Middle[piece].Web + moment.Dot(p.Z), Middle[piece].Across + moment.Dot(p.Y));
        }
        foreach (var l in Along)
        {
            var half = s.Pieces[l.Piece].Length / 2;
            // A push at x puts half its distance to the nearer end in the middle. Simpson's rule is exact on each half.
            Point3 Part(double a, double b)
            {
                if (b <= a) return default;
                Point3 F(double x) => Math.Min(x, 2 * half - x) / 2 * (l.Qa + (x - l.A) / (l.B - l.A) * (l.Qb - l.Qa));
                return (b - a) / 6 * (F(a) + 4 * F((a + b) / 2) + F(b));
            }
            Bend(l.Piece, Part(l.A, Math.Min(l.B, half)) + Part(Math.Max(l.A, half), l.B));
        }
        foreach (var l in Points) Bend(l.Piece, Math.Min(l.At, s.Pieces[l.Piece].Length - l.At) / 2 * l.Force);
    }
}

/// <summary>What acts on the frame, case by case and before any safety factor: Revit's loads, and the weight of the members and slabs themselves.</summary>
public sealed class FrameLoading
{
    private const double Gravity = 9.81, Near = 0.05;

    /// <summary>In the order of the file's load cases.</summary>
    public IReadOnlyList<CaseLoads> Cases { get; private init; } = Array.Empty<CaseLoads>();
    /// <summary>The weight of members and slabs, which Revit has no load for.</summary>
    public required CaseLoads Own { get; init; }
    /// <summary>Members that hold a slab, which holds their top flange in return.</summary>
    public IReadOnlySet<int> UnderSlab { get; private init; } = new HashSet<int>();
    public List<string> Notes { get; } = new();
    /// <summary>What was drawn but could not be used. With any of these, the frame has not been checked for all that acts on it.</summary>
    public List<string> Problems { get; } = new();

    public static FrameLoading Of(FrameStructure s)
    {
        var slabs = new Slabs(s);
        var own = new CaseLoads { Case = new(0, "Own weight", LoadNature.Dead) };
        var underSlab = new HashSet<int>();
        var loading = new FrameLoading { Cases = s.Input.Cases.Select(c => new CaseLoads { Case = c }).ToArray(), Own = own, UnderSlab = underSlab };
        var floorOf = new Dictionary<int, int>();
        for (var f = 0; f < s.Floors.Count; f++) foreach (var n in s.Floors[f].Others.Append(s.Floors[f].Master)) floorOf[n] = f;

        // A push sideways on a member within a floor goes into the floor, joint by joint: the slab takes it, not the member in bending.
        void Along(CaseLoads c, PieceLoad l)
        {
            var p = s.Pieces[l.Piece];
            if (floorOf.TryGetValue(p.I, out var a) && floorOf.TryGetValue(p.J, out var b) && a == b)
            {
                Point3 qa = new(l.Qa.X, l.Qa.Y, 0), qb = new(l.Qb.X, l.Qb.Y, 0);
                if (qa.Length + qb.Length > 1e-9)
                {
                    double w = (l.B - l.A) / 2, third = (l.B - l.A) / 3, one = (l.A + third) / p.Length, two = (l.B - third) / p.Length;
                    c.Nodes.Add(new(p.I, w * (1 - one) * qa + w * (1 - two) * qb, default));
                    c.Nodes.Add(new(p.J, w * one * qa + w * two * qb, default));
                    l = l with { Qa = new(0, 0, l.Qa.Z), Qb = new(0, 0, l.Qb.Z) };
                }
            }
            if (l.Qa.Length + l.Qb.Length > 1e-12) c.Along.Add(l);
        }
        void OnPiece(CaseLoads c, int piece, double at, Point3 force)
        {
            var p = s.Pieces[piece];
            Point3 flat = new(force.X, force.Y, 0);
            if (flat.Length > 1e-9 && floorOf.TryGetValue(p.I, out var a) && floorOf.TryGetValue(p.J, out var b) && a == b)
            {
                c.Nodes.Add(new(p.I, (1 - at / p.Length) * flat, default));
                c.Nodes.Add(new(p.J, at / p.Length * flat, default));
                force = new(0, 0, force.Z);
            }
            if (force.Length > 1e-12) c.Points.Add(new(piece, Math.Clamp(at, 0, p.Length), force));
        }
        var inUse = s.Pieces.SelectMany(p => new[] { p.I, p.J }).Distinct().ToArray();
        // To the joint it is at, else the member it is on, else through the slab under it.
        bool Point(CaseLoads c, Point3 at, Point3 force, Point3 moment)
        {
            var node = inUse.MinBy(n => (s.Nodes[n] - at).Length);
            if ((s.Nodes[node] - at).Length < Near) { c.Nodes.Add(new(node, force, moment)); return true; }
            for (var i = 0; i < s.Pieces.Length; i++)
            {
                var p = s.Pieces[i];
                var from = (at - s.Nodes[p.I]).Dot(p.X);
                if (from < 0 || from > p.Length || (at - s.Nodes[p.I] - from * p.X).Length > Near) continue;
                OnPiece(c, i, from, force);
                if (moment.Length > 0) c.Nodes.Add(new(from < p.Length / 2 ? p.I : p.J, default, moment));
                return true;
            }
            var held = slabs.Lever(at);
            foreach (var (piece, where, part) in held) OnPiece(c, piece, where, part * force);
            if (held.Count > 0 && moment.Length > 0) c.Nodes.Add(new(s.Pieces[held[0].Piece].I, default, moment));
            return held.Count > 0;
        }

        for (var i = 0; i < s.Pieces.Length; i++)
        {
            var m = s.Input.Members[s.Pieces[i].Member];
            Point3 q = new(0, 0, -s.Sections[m.Section].Area * s.Input.Materials[m.Material].Density * Gravity / 1000);
            if (q.Z < 0) own.Along.Add(new(i, 0, s.Pieces[i].Length, q, q));
        }
        double ground = 0, hanging = 0;
        var baseLevel = s.Nodes.Min(n => n.Z);
        foreach (var f in s.Input.Floors)
        {
            if (slabs.Spread(f.Loops, out var unheld) is not { } share) { loading.Problems.Add($"The panel \"{f.Name}\" is not flat, so its weight is left out."); continue; }
            // A review prompt only. Never rotate the deck or change the load path on the user's behalf.
            if (f.Span.Length > 0.1 && Slabs.NormalOf(f.Loops) is { } normal &&
                slabs.Spread(f.Loops, out var otherBare, normal.Cross(f.Span)) is { Count: > 0 } other && otherBare <= unheld + 1e-6)
            {
                static double Widest(List<Held> held) => held.Max(h => Math.Max(h.Wa, h.Wb));
                if (share.Count == 0 || Widest(share) > 1.5 * Widest(other))
                    loading.Problems.Add($"Check the deck span direction of {f.Name} in Revit. It appears to bypass closer beams. The analysis uses the direction in the model.");
            }
            if (share.Count == 0 && f.Loops[0].All(p => p.Z <= baseLevel + FrameStructure.Together)) ground += unheld;
            else hanging += unheld;
            foreach (var h in share)
            {
                if (FrameStructure.IsLevel(f)) underSlab.Add(s.Pieces[h.Piece].Member);
                if (f.Weight > 0) Along(own, new(h.Piece, h.A, h.B, new(0, 0, -f.Weight * h.Wa), new(0, 0, -f.Weight * h.Wb)));
            }
        }
        if (ground > 0.5) loading.Notes.Add($"{ground:N0} m² of floor rest on no beam (a slab on the ground), so nothing of it acts on the frame.");
        if (hanging > 0.5) loading.Problems.Add($"{hanging:N0} m² of floor reach past the beams that should hold them, so their weight is left out.");

        var lost = new Dictionary<int, (int Loads, double Force)>();
        var turned = 0;
        foreach (var l in s.Input.Loads)
        {
            var c = loading.Cases[l.Case];
            var left = 0.0;
            switch (l.Kind)
            {
                case LoadKind.Point:
                    if (!Point(c, l.Where[0][0], l.Force[0], l.Moment.Length > 0 ? l.Moment[0] : default)) left = Math.Max(l.Force[0].Length, l.Moment.Length > 0 ? l.Moment[0].Length : 0);
                    break;
                case LoadKind.Line:
                    left = Line(s, l, x => Along(c, x), (at, force) => Point(c, at, force, default));
                    if (l.Moment.Any(m => m.Length > 0)) turned++;
                    break;
                default:
                    var w = l.Force[0];
                    if (slabs.Spread(l.Where, out var bare) is not { } share) { left = w.Length; break; }
                    if (l.Projected && w.Length > 0) w = Math.Abs(Slabs.NormalOf(l.Where)!.Value.Dot(w.Unit())) * w;
                    foreach (var h in share) Along(c, new(h.Piece, h.A, h.B, h.Wa * w, h.Wb * w));
                    left = bare * w.Length;
                    break;
            }
            if (left > 0.05) lost[l.Case] = (lost.GetValueOrDefault(l.Case).Loads + 1, lost.GetValueOrDefault(l.Case).Force + left);
        }
        foreach (var (c, (loads, force)) in lost)
            loading.Problems.Add($"{s.Input.Cases[c].Name}: {FrameStructure.Count(loads, "load")} touch{(loads == 1 ? "es" : "")} no member or slab, at least in part, so {force:N0} kN {(loads == 1 ? "of it" : "of them")} are left out.");
        if (turned > 0) loading.Problems.Add($"{FrameStructure.Count(turned, "line load")} {(turned == 1 ? "has" : "have")} moments along {(turned == 1 ? "it" : "them")}, which are left out; the forces are used.");
        foreach (var c in loading.Cases.Append(own)) c.AddUp(s);
        return loading;
    }

    /// <summary>A line load: on the members along it, and where there is none, in short lengths on what lies under it. Returns the kN that found nothing.</summary>
    private static double Line(FrameStructure s, FrameLoad l, Action<PieceLoad> along, Func<Point3, Point3, bool> point)
    {
        var (a, b) = (l.Where[0][0], l.Where[0][1]);
        var length = (b - a).Length;
        if (length < 1e-3) return 0;
        var way = (b - a).Unit();
        Point3 Q(double t) => l.Force[0] + t / length * (l.Force[1] - l.Force[0]);
        bool On(Point3 p) => (p - a - (p - a).Dot(way) * way).Length < Near;

        var on = new List<(double From, double To, int Piece, double Ti, double Tj)>();
        for (var i = 0; i < s.Pieces.Length; i++)
        {
            var p = s.Pieces[i];
            if (!On(s.Nodes[p.I]) || !On(s.Nodes[p.J])) continue;
            double ti = (s.Nodes[p.I] - a).Dot(way), tj = (s.Nodes[p.J] - a).Dot(way), from = Math.Max(0, Math.Min(ti, tj)), to = Math.Min(length, Math.Max(ti, tj));
            if (to - from > 1e-6) on.Add((from, to, i, ti, tj));
        }
        on.Sort((x, y) => x.From.CompareTo(y.From));
        var lost = 0.0;
        var done = 0.0;
        void Bare(double to)
        {
            if (to - done < 0.01) return;
            var parts = (int)Math.Ceiling((to - done) / 0.25);
            var part = (to - done) / parts;
            for (var k = 0; k < parts; k++)
            {
                var t = done + (k + 0.5) * part;
                if (!point(a + t * way, part * Q(t))) lost += part * Q(t).Length;
            }
        }
        foreach (var x in on)
        {
            Bare(x.From);
            var from = Math.Max(x.From, done); // two members in one place: the first has it
            if (x.To - from > 1e-6)
            {
                var length1 = s.Pieces[x.Piece].Length;
                double At(double t) => Math.Clamp((t - x.Ti) / (x.Tj - x.Ti) * length1, 0, length1);
                along(x.Ti < x.Tj ? new(x.Piece, At(from), At(x.To), Q(from), Q(x.To)) : new(x.Piece, At(x.To), At(from), Q(x.To), Q(from)));
            }
            done = Math.Max(done, x.To);
        }
        Bare(length);
        return lost;
    }
}

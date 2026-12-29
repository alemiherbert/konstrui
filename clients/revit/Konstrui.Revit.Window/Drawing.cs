using Konstrui.Display;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>Triangles or lines of one kind, metres. Where it moves, each corner is drawn at its place plus a share of its movement.</summary>
/// <param name="At">Three numbers a corner.</param>
/// <param name="Moves">The same, or null for what stands still. Magnified already.</param>
/// <param name="Colours">One a corner, shaded already.</param>
/// <param name="Transparency">0 is solid, 255 can't be seen.</param>
/// <param name="Indices">Three corners a triangle, or two a line.</param>
internal sealed record DrawnLayer(float[] At, float[]? Moves, Rgb[] Colours, byte Transparency, int[] Indices, bool Lines);

/// <summary>What a colour stands for.</summary>
internal readonly record struct LegendItem(Rgb Colour, string Words);

/// <summary>
/// One result of an analysis as shapes: members as they are, coloured or bent, diagrams beside them, arrows under supports.
/// What the graphics card is given to draw in Revit's views. Knows nothing of Revit's own types.
/// </summary>
internal sealed class Drawing
{
    /// <summary>How to draw it.</summary>
    /// <param name="Numbers">With the largest value written at each member.</param>
    /// <param name="Scale">How large diagrams and movements are: 1 is the usual size.</param>
    /// <param name="Only">The members to look at by utilisation, status or section, or null for all.</param>
    public readonly record struct How(bool Numbers, double Scale, IReadOnlyCollection<int>? Only);

    public static readonly Rgb Good = new(44, 140, 85), Warn = new(227, 157, 12), Bad = new(208, 45, 30), Steel = new(150, 156, 164), Push = new(60, 120, 200);
    private static readonly Rgb Outline = new(70, 78, 90);
    private static readonly Rgb[] Kinds = { new(79, 127, 176), new(181, 83, 60), new(92, 154, 106), new(176, 138, 46), new(128, 95, 170), new(60, 160, 165), new(200, 110, 150), new(120, 130, 60), new(95, 105, 190), new(170, 120, 90), new(50, 120, 110), new(150, 70, 100) };

    /// <summary>Solids are this much larger than the real ones, so those do not flicker through, metres.</summary>
    private const double Skin = 0.004;
    /// <summary>A bent member is drawn in no more than this many straight parts.</summary>
    private const int Parts = 12;
    /// <summary>Seconds for once there and back.</summary>
    public const double Period = 2.4;

    private readonly Dictionary<int, Rgb> _colours = new();
    private Func<int, Point3> _place = _ => default;
    /// <summary>Among the real members, which would hide what starts in their middle.</summary>
    private bool _amongReal;

    public IReadOnlyList<DrawnLayer> Layers { get; private set; } = Array.Empty<DrawnLayer>();
    public IReadOnlyList<LegendItem> Legend { get; private set; } = Array.Empty<LegendItem>();
    /// <summary>How many times larger than life movements are drawn. 0 when nothing moves.</summary>
    public double Magnified { get; private set; }
    public (Point3 Low, Point3 High) Bounds { get; private set; }
    /// <summary>The largest values and where they are drawn, the largest first: as many as can be read.</summary>
    public IReadOnlyList<(Point3 At, double Value)> Labels { get; private set; } = Array.Empty<(Point3, double)>();
    private const int Readable = 100;
    private void Write(IEnumerable<(Point3 At, double Value)> all) => Labels = all.OrderByDescending(l => Math.Abs(l.Value)).Take(Readable).ToArray();
    public bool CanMove => Layers.Any(l => l.Moves != null);
    public bool IsEmpty => Layers.Count == 0;

    /// <summary>The colour of a member, before light and shade.</summary>
    public Rgb ColourOf(int member) => _colours[member];

    /// <summary>The share of its movement at a time: from none to all and back, slowly at the turns.</summary>
    public static double Swing(double seconds) => 0.5 - 0.5 * Math.Cos(2 * Math.PI * seconds / Period);

    /// <param name="within">Whether a member shows in the view, for a plan. Null for all.</param>
    /// <param name="place">How far from its line a member is drawn. Null for on it.</param>
    public static Drawing Of(FrameInput frame, FrameReport report, ForcesUnder under, Shown what, How how, Func<FrameMember, bool>? within = null, Func<int, Point3>? place = null)
    {
        var d = new Drawing();
        if (place != null) (d._place, d._amongReal) = (place, true);
        var here = Enumerable.Range(0, frame.Members.Count).Where(m => (frame.Members[m].End - frame.Members[m].Start).Length > 0.01 && within?.Invoke(frame.Members[m]) != false).ToArray();
        switch (what)
        {
            case Shown.Utilisation or Shown.Status or Shown.Sections: d.Coloured(frame, report, what, how, here); break;
            case Shown.Deflection or Shown.Drift: d.Moved(frame, report, under, what, how, here); break;
            case Shown.Reactions: d.Arrows(frame, report, under, how, here, within != null); break;
            default: d.Diagrams(frame, under, what, how, here); break;
        }
        d.Layers = d.Layers.Where(l => l.Indices.Length > 0).ToArray();
        d.Measure();
        return d;
    }

    // ---------- Members in colour ----------

    private void Coloured(FrameInput frame, FrameReport report, Shown what, How how, int[] here)
    {
        var (solid, faint) = (new Maker(), new Maker());
        var looked = how.Only is { } only ? here.Where(only.Contains).ToArray() : here;
        var warning = frame.Settings.Warning;
        var sections = looked.GroupBy(m => frame.Sections[frame.Members[m].Section].Name).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select((g, i) => (g.Key, Colour: Kinds[i % Kinds.Length], Count: g.Count())).ToArray();
        var ofSection = sections.ToDictionary(s => s.Key, s => s.Colour);
        foreach (var m in here)
        {
            var part = report.Members[m];
            var colour = _colours[m] = what switch
            {
                Shown.Sections => ofSection.GetValueOrDefault(frame.Sections[frame.Members[m].Section].Name, Steel),
                _ when !part.Checked => Steel,
                Shown.Status => Status(part.Use, warning),
                _ => ColorMap.Utilisation.ColorOf(ColorMap.Shade(part.Use)),
            };
            if (how.Only?.Contains(m) == false) faint.Solid(frame, m, _place(m), null, 0, _ => Steel);
            else solid.Solid(frame, m, _place(m), null, 0, _ => colour);
        }
        Layers = new[] { solid.Layer(0), faint.Layer(205) };
        if (what != Shown.Sections) Write(looked.Where(m => report.Members[m].Checked).Select(m => (_place(m) + 0.5 * (frame.Members[m].Start + frame.Members[m].End), 100 * report.Members[m].Use)));
        string Many(string name, int n) => $"{name} ({n:N0})";
        int Count(Func<MemberReport, bool> which) => looked.Count(m => which(report.Members[m]));
        var unchecked_ = Count(r => !r.Checked);
        Legend = (what switch
        {
            Shown.Sections => sections.Select(s => new LegendItem(s.Colour, Many(s.Key, s.Count))),
            Shown.Status => new[] { (Good, "Pass", Count(r => r.Use < warning)), (Warn, "Warning", Count(r => r.Use >= warning && r.Use <= 1)), (Bad, "Fail", Count(r => r.Use > 1)) }.Where(x => x.Item3 > 0).Select(x => new LegendItem(x.Item1, Many(x.Item2, x.Item3))),
            _ => new[] { (0.05, "0%"), (0.35, ""), (0.55, "50%"), (0.75, ""), (0.95, "100%") }.Select(x => new LegendItem(ColorMap.Utilisation.ColorOf(ColorMap.Shade(x.Item1)), x.Item2)).Append(new(Bad, Many("Over 100%", Count(r => r.Use > 1)))),
        }).Concat(what != Shown.Sections && unchecked_ > 0 ? new[] { new LegendItem(Steel, Many("Not checked", unchecked_)) } : Array.Empty<LegendItem>()).ToArray();
    }

    private static Rgb Status(double part, double warning) => part > 1 ? Bad : part >= warning ? Warn : Good;

    // ---------- Movement ----------

    private void Moved(FrameInput frame, FrameReport report, ForcesUnder under, Shown what, How how, int[] here)
    {
        var drift = what == Shown.Drift;
        // In the building's directions, at places along each member. Drift is sideways only. A beam inside a wall has no movement of its own: the wall shows it.
        var paths = here.Where(m => under.Along[m].Length > 0).Select(m => (Member: m, Path: PathOf(frame.Members[m], under.Along[m], drift))).ToArray();
        var most = paths.SelectMany(p => p.Path).Select(p => p.Move.Length).DefaultIfEmpty(0).Max();
        if (most < 1e-6) return;
        var ends = frame.Members.SelectMany(m => new[] { m.Start, m.End }).ToArray();
        var size = new Point3(ends.Max(p => p.X) - ends.Min(p => p.X), ends.Max(p => p.Y) - ends.Min(p => p.Y), ends.Max(p => p.Z) - ends.Min(p => p.Z)).Length;
        Magnified = Round(0.04 * size * how.Scale / most);
        var (solid, was) = (new Maker(), new Maker());
        var (limit, warning) = (frame.Settings.DriftLimit, frame.Settings.Warning);
        foreach (var (m, path) in paths)
        {
            var member = frame.Members[m];
            was.Line(_place(m) + member.Start, _place(m) + member.End, Outline);
            if (!drift)
            {
                _colours[m] = Heat(path.Max(p => p.Move.Length) / most);
                solid.Solid(frame, m, _place(m), path, Magnified, k => Heat(path[k].Move.Length / most));
                continue;
            }
            _colours[m] = Steel;
            var rise = member.End.Z - member.Start.Z;
            if (member.Role is not (MemberRole.Column or MemberRole.Wall) || Math.Abs(rise) < 0.1) { solid.Solid(frame, m, _place(m), path, Magnified, _ => Steel); continue; }
            // A column by the storey: each part has a drift of its own.
            var length = (member.End - member.Start).Length;
            var cuts = report.Storeys.Select(z => (z - member.Start.Z) / rise * length).Where(x => x > 0.05 && x < length - 0.05).Append(0).Append(length).Order().ToArray();
            var worst = 0.0;
            for (var i = 1; i < cuts.Length; i++)
            {
                var part = Between(path, cuts[i - 1], cuts[i]);
                var used = (part[^1].Move - part[0].Move).Length * limit / (Math.Abs(rise) * (cuts[i] - cuts[i - 1]) / length);
                worst = Math.Max(worst, used);
                solid.Solid(frame, m, _place(m), part, Magnified, _ => Status(used, warning));
            }
            _colours[m] = Status(worst, warning);
        }
        Layers = new[] { solid.Layer(0), was.Layer(0, lines: true) };
        Write(paths.Select(p =>
        {
            var (at, move) = p.Path.MaxBy(x => x.Move.Length);
            var member = frame.Members[p.Member];
            return (_place(p.Member) + member.Start + at * (member.End - member.Start).Unit() + Magnified * move, 1000 * (drift ? move.Length : -move.Z));
        }).Where(l => Math.Abs(l.Item2) > 100 * most));
        Legend = drift ? new LegendItem[] { new(Good, $"Within h / {limit:0}"), new(Warn, $"Over {warning * 100:0.#}% of it"), new(Bad, $"Over h / {limit:0}") }
            : new LegendItem[] { new(Heat(0), "0"), new(Heat(0.5), ""), new(Heat(1), $"{AnalysisPane.Size(most * 1000)} mm") };
    }

    /// <summary>Two figures are enough to read.</summary>
    private static double Round(double v) => v <= 0 ? 0 : Math.Pow(10, Math.Floor(Math.Log10(v)) - 1) is var step ? Math.Max(step, Math.Round(v / step) * step) : v;

    private static Rgb Heat(double t)
    {
        t = Math.Clamp(t, 0, 1);
        Rgb Mix(Rgb a, Rgb b, double f) { byte L(byte x, byte y) => (byte)Math.Round(x + (y - x) * f); return new(L(a.R, b.R), L(a.G, b.G), L(a.B, b.B)); }
        return t < 0.5 ? Mix(Push, new(240, 205, 60), 2 * t) : Mix(new(240, 205, 60), Bad, 2 * t - 1);
    }

    /// <summary>Places along a member and how they move: no more than are needed to look bent.</summary>
    private static (double At, Point3 Move)[] PathOf(FrameMember member, float[] rows, bool level)
    {
        var all = new List<(double At, Point3 Move)>();
        for (var r = 0; r < rows.Length; r += ForcesUnder.Numbers)
        {
            if (all.Count > 0 && rows[r] - all[^1].At < 1e-4) continue; // a force that jumps comes twice
            var u = ShownValues.Moved(member, rows, r);
            all.Add((rows[r], level ? new(u.X, u.Y, 0) : u));
        }
        if (all.Count < 2) return new[] { (0.0, default(Point3)), ((member.End - member.Start).Length, default) };
        return all.Count <= Parts + 1 ? all.ToArray() : Enumerable.Range(0, Parts + 1).Select(i => all[(int)Math.Round(i * (all.Count - 1.0) / Parts)]).ToArray();
    }

    private static (double At, Point3 Move)[] Between((double At, Point3 Move)[] path, double from, double to)
    {
        Point3 Move(double x)
        {
            var i = Math.Clamp(Array.FindIndex(path, p => p.At >= x), 1, path.Length - 1);
            var (a, b) = (path[i - 1], path[i]);
            return a.Move + Math.Clamp((x - a.At) / (b.At - a.At), 0, 1) * (b.Move - a.Move);
        }
        return path.Where(p => p.At > from + 0.01 && p.At < to - 0.01).Prepend((from, Move(from))).Append((to, Move(to))).ToArray();
    }

    // ---------- Forces ----------

    private void Diagrams(FrameInput frame, ForcesUnder under, Shown what, How how, int[] here)
    {
        double frames = 0, walls = 0, high = 0, low = 0, wall = 0;
        // As large in a plan as in the whole: by all members, not only the ones that show.
        for (var m = 0; m < frame.Members.Count; m++)
        {
            var peak = Math.Abs(ShownValues.Peak(what, frame.Members[m], under.Along[m]));
            if (frame.Members[m].Role == MemberRole.Wall) walls = Math.Max(walls, peak);
            else frames = Math.Max(frames, peak);
        }
        // A wall can carry many times what a beam does, whose diagram would be too small to see: it gets a scale of its own.
        var apart = frames > 1e-3 && walls > 1.5 * frames;
        if (!apart) frames = walls = Math.Max(frames, walls);
        if (frames < 1e-3) return;
        // The largest as deep as a fifth of a usual beam: columns are cut at every floor, and say less of the size of a building.
        var beams = frame.Members.Where(m => m.Role == MemberRole.Beam).ToArray();
        var lengths = (beams.Length > 0 ? beams : frame.Members).Select(m => (m.End - m.Start).Length).Order().ToArray();
        var deep = how.Scale * 0.2 * lengths[lengths.Length / 2];
        var (fill, lines, labels) = (new Maker(), new Maker(), new List<(Point3, double)>());
        foreach (var m in here)
        {
            var (member, rows, start) = (frame.Members[m], under.Along[m], _place(m) + frame.Members[m].Start);
            lines.Line(start, _place(m) + member.End, Outline);
            var isWall = member.Role == MemberRole.Wall;
            var most = isWall ? walls : frames;
            var by = deep / most;
            if (rows.Length < 2 * ForcesUnder.Numbers || Math.Abs(ShownValues.Peak(what, member, rows)) < 0.005 * most) continue;
            var x = (member.End - member.Start).Unit();
            var (y, z) = MemberAxes.Of(member);
            var side = what switch { Shown.Bending => -1.0 * z, Shown.MinorBending => -1.0 * y, _ => z }; // a moment on the side it pulls
            // From the member's face where the real one is there, from its line where only that is.
            var section = frame.Sections[member.Section];
            var face = !_amongReal ? 0 : Skin + (what == Shown.MinorBending ? section.Width : section.Depth) / 2;
            Point3 On(double at, double sign) => start + at * x + Math.Sign(sign) * face * side;
            Rgb Of(double v) => what == Shown.Axial && v < 0 ? Push : Bad;
            var deepest = Enumerable.Range(0, rows.Length / ForcesUnder.Numbers).Select(r => (At: (double)rows[r * ForcesUnder.Numbers], V: ShownValues.At(what, member, rows, r * ForcesUnder.Numbers))).MaxBy(p => Math.Abs(p.V));
            if (Math.Abs(deepest.V) > 0.1 * most) labels.Add((On(deepest.At, deepest.V) + by * deepest.V * side, deepest.V));
            (double At, double V) before = (rows[0], ShownValues.At(what, member, rows, 0));
            void To((double At, double V) next)
            {
                var (a, b) = (before, next);
                if (a.V * b.V < 0) // through nothing, on the member itself
                {
                    var zero = (At: a.At + (b.At - a.At) * a.V / (a.V - b.V), V: 0.0);
                    To(zero);
                    before = zero;
                    To(b);
                    return;
                }
                var sign = Math.Abs(a.V) > Math.Abs(b.V) ? a.V : b.V;
                var colour = Of(sign);
                (Point3 a0, Point3 b0) = (On(a.At, sign), On(b.At, sign));
                (Point3 a1, Point3 b1) = (a0 + by * a.V * side, b0 + by * b.V * side);
                if (b.At - a.At > 1e-6) fill.Quad(a0, b0, b1, a1, colour);
                lines.Line(a1, b1, colour);
                before = b;
            }
            lines.Line(On(before.At, before.V), On(before.At, before.V) + by * before.V * side, Of(before.V));
            for (var r = ForcesUnder.Numbers; r < rows.Length; r += ForcesUnder.Numbers) To((rows[r], ShownValues.At(what, member, rows, r)));
            lines.Line(On(before.At, before.V), On(before.At, before.V) + by * before.V * side, Of(before.V));
            for (var r = 0; r < rows.Length; r += ForcesUnder.Numbers) 
            {
                var v = ShownValues.At(what, member, rows, r);
                if (isWall && apart) wall = Math.Max(wall, Math.Abs(v));
                else (high, low) = (Math.Max(high, v), Math.Min(low, v));
            }
        }
        if (fill.IsEmpty) return;
        Layers = new[] { lines.Layer(0, lines: true), fill.Layer(150) };
        Write(labels);
        var unit = ShownValues.Unit(what);
        Legend = what == Shown.Axial ? new[] { (high, Bad, "Tension"), (-low, Push, "Compression") }.Where(l => l.Item1 > 0.05).Select(l => new LegendItem(l.Item2, $"{l.Item3} up to {AnalysisPane.Size(l.Item1)} {unit}")).ToArray()
            : new[] { new LegendItem(Bad, $"Up to {AnalysisPane.Size(Math.Max(high, -low))} {unit}") };
        if (wall > 0) Legend = Legend.Append(new(Outline, $"Walls up to {AnalysisPane.Size(wall)} {unit}, on a scale of their own")).ToArray();
    }

    private void Arrows(FrameInput frame, FrameReport report, ForcesUnder under, How how, int[] here, bool some)
    {
        var feet = Enumerable.Range(0, Math.Min(report.Supports.Count, under.Reactions.Length / 6)).Select(i => (report.Supports[i].At, Up: (double)under.Reactions[6 * i + 2]))
            .Where(f => Math.Abs(f.Up) > 0.05 && (!some || here.Any(m => (frame.Members[m].Start - f.At).Length < 0.1 || (frame.Members[m].End - f.At).Length < 0.1))).ToArray();
        if (feet.Length == 0) return;
        var most = feet.Max(f => Math.Abs(f.Up));
        var (solid, lines) = (new Maker(), new Maker());
        foreach (var (at, up) in feet) solid.Arrow(at, 3.2 * how.Scale * Math.Abs(up) / most, up > 0, 0.13 * Math.Sqrt(how.Scale), up > 0 ? Push : Warn);
        foreach (var m in here) lines.Line(frame.Members[m].Start, frame.Members[m].End, Outline);
        Layers = new[] { solid.Layer(0), lines.Layer(0, lines: true) };
        Write(feet.Select(f => (f.At - 3.2 * how.Scale * Math.Abs(f.Up) / most * new Point3(0, 0, 1), f.Up)));
        Legend = new[] { (feet.Max(f => f.Up), Push, "Up to"), (-feet.Min(f => f.Up), Warn, "Uplift up to") }.Where(l => l.Item1 > 0.05).Select(l => new LegendItem(l.Item2, $"{l.Item3} {AnalysisPane.Size(l.Item1)} kN")).ToArray();
    }

    private void Measure()
    {
        double[] low = { double.MaxValue, double.MaxValue, double.MaxValue }, high = { double.MinValue, double.MinValue, double.MinValue };
        foreach (var l in Layers)
            for (var i = 0; i < l.At.Length; i++)
            {
                double a = l.At[i], b = a + (l.Moves?[i] ?? 0);
                (low[i % 3], high[i % 3]) = (Math.Min(low[i % 3], Math.Min(a, b)), Math.Max(high[i % 3], Math.Max(a, b)));
            }
        Bounds = IsEmpty ? default : (new(low[0], low[1], low[2]), new(high[0], high[1], high[2]));
    }

    /// <summary>Puts corners, triangles and lines together.</summary>
    private sealed class Maker
    {
        private readonly List<float> _at = new(), _moves = new();
        private readonly List<Rgb> _colours = new();
        private readonly List<int> _indices = new();
        private bool _moving;

        public bool IsEmpty => _indices.Count == 0;

        public DrawnLayer Layer(byte transparency, bool lines = false) => new(_at.ToArray(), _moving ? _moves.ToArray() : null, _colours.ToArray(), transparency, _indices.ToArray(), lines);

        private int Corner(Point3 p, Rgb colour, Point3 move = default)
        {
            _at.Add((float)p.X); _at.Add((float)p.Y); _at.Add((float)p.Z);
            _moves.Add((float)move.X); _moves.Add((float)move.Y); _moves.Add((float)move.Z);
            _colours.Add(colour);
            return _colours.Count - 1;
        }

        public void Line(Point3 a, Point3 b, Rgb colour) { _indices.Add(Corner(a, colour)); _indices.Add(Corner(b, colour)); }

        private void Face(int a, int b, int c, int d) { foreach (var i in new[] { a, b, c, a, c, d }) _indices.Add(i); }

        public void Quad(Point3 a, Point3 b, Point3 c, Point3 d, Rgb colour) => Face(Corner(a, colour), Corner(b, colour), Corner(c, colour), Corner(d, colour));

        // Light from over the shoulder: worked out here, so that the card has nothing to know of it.
        private static readonly Point3 Light = new Point3(0.35, -0.55, 0.76).Unit();
        private static Rgb Lit(Rgb c, Point3 normal)
        {
            var f = 0.60 + 0.40 * Math.Max(0, normal.Dot(Light)) + 0.12 * Math.Max(0, -normal.Dot(Light));
            byte By(byte x) => (byte)Math.Clamp(Math.Round(x * f), 0, 255);
            return new(By(c.R), By(c.G), By(c.B));
        }

        /// <summary>A member with its real cross-section, or the part of it that a path covers, bent the way the path says.</summary>
        public void Solid(FrameInput frame, int member, Point3 place, (double At, Point3 Move)[]? path, double magnified, Func<int, Rgb> colour)
        {
            var m = frame.Members[member];
            var x = (m.End - m.Start).Unit();
            var (y, z) = MemberAxes.Of(m);
            var (corners, ends) = SectionOutline.Of(frame.Sections[m.Section], Skin);
            path ??= new[] { (0.0, default(Point3)), ((m.End - m.Start).Length, default) };
            _moving |= magnified > 0;
            // Each section turns with the line of the member there.
            Point3 Turn(int k)
            {
                var (a, b) = (path[Math.Max(k - 1, 0)], path[Math.Min(k + 1, path.Length - 1)]);
                return x.Cross(1 / Math.Max(b.At - a.At, 1e-6) * (b.Move - a.Move));
            }
            (Point3 At, Point3 Move) Place(int k, int corner)
            {
                var off = corners[corner].Y * y + corners[corner].Z * z;
                return (place + m.Start + path[k].At * x + off, magnified * (path[k].Move + Turn(k).Cross(off)));
            }
            for (var c = 0; c < corners.Length; c++)
            {
                var next = (c + 1) % corners.Length;
                var (dy, dz) = (corners[next].Y - corners[c].Y, corners[next].Z - corners[c].Z);
                var normal = (dz * y - dy * z).Unit(); // the corners go round against the clock
                var before = 0;
                for (var k = 0; k < path.Length; k++)
                {
                    var (one, two) = (Place(k, c), Place(k, next));
                    var ink = Lit(colour(k), normal);
                    var here = Corner(one.At, ink, one.Move);
                    Corner(two.At, ink, two.Move);
                    if (k > 0) Face(before, before + 1, here + 1, here);
                    before = here;
                }
            }
            foreach (var (k, way) in new[] { (0, -1.0), (path.Length - 1, 1.0) })
            {
                var ink = Lit(colour(k), way * x);
                var first = _colours.Count;
                for (var c = 0; c < corners.Length; c++) { var p = Place(k, c); Corner(p.At, ink, p.Move); }
                for (var i = 0; i < ends.Length; i += 4) Face(first + ends[i], first + ends[i + 1], first + ends[i + 2], first + ends[i + 3]);
            }
        }

        /// <summary>An upright arrow that ends under a point: its head there when it pushes, at its foot when it pulls down.</summary>
        public void Arrow(Point3 at, double length, bool up, double thick, Rgb colour)
        {
            var head = Math.Min(4 * thick, 0.45 * length);
            double tip = up ? 0 : -length, neck = up ? -head : -length + head, tail = up ? -length : 0;
            const int sides = 8;
            Point3 Ring(int i, double r, double z) => at + new Point3(r * Math.Cos(2 * Math.PI * i / sides), r * Math.Sin(2 * Math.PI * i / sides), z);
            for (var i = 0; i < sides; i++)
            {
                var ink = Lit(colour, new Point3(Math.Cos(2 * Math.PI * (i + 0.5) / sides), Math.Sin(2 * Math.PI * (i + 0.5) / sides), 0));
                Quad(Ring(i, thick / 3, neck), Ring(i + 1, thick / 3, neck), Ring(i + 1, thick / 3, tail), Ring(i, thick / 3, tail), ink);
                Quad(Ring(i, 1.3 * thick, neck), Ring(i + 1, 1.3 * thick, neck), Ring(0, 0, tip), Ring(0, 0, tip), ink);
                Quad(Ring(i, 1.3 * thick, neck), Ring(i + 1, 1.3 * thick, neck), Ring(0, 0, neck), Ring(0, 0, neck), Lit(colour, new Point3(0, 0, up ? -1 : 1)));
            }
        }
    }
}

using Konstrui.Scene;

namespace Konstrui.Analysis;

/// <summary>The frame cannot be analysed as it is; the message says why, for the user.</summary>
public sealed class FrameProblemException : Exception
{
    public FrameProblemException(string message) : base(message) { }
}

/// <summary>A straight piece of a member between two nodes. The axes are the piece's own: X along it, Z the way its web runs.</summary>
/// <param name="Section">Its place in <see cref="FrameStructure.Sections"/>: the member's own, or a wall's for a beam that lies in one.</param>
public sealed record FramePiece(int Member, int I, int J, double Length, Point3 X, Point3 Y, Point3 Z, Directions StartFree, Directions EndFree, int Section);

/// <summary>Nodes of a floor that move together in plan.</summary>
public sealed record RigidFloor(double Height, int Master, int[] Others, int[] Panels);

/// <summary>The frame ready for the engine.</summary>
public sealed class FrameStructure
{
    /// <summary>Things this near each other touch, metres.</summary>
    public const double Together = 0.02;

    public FrameInput Input { get; private init; } = FrameInput.Empty;
    public Point3[] Nodes { get; private init; } = Array.Empty<Point3>();
    public FramePiece[] Pieces { get; private init; } = Array.Empty<FramePiece>();
    /// <summary>For each member, its pieces from start to end. Empty for one that was left out.</summary>
    public int[][] PiecesOf { get; private init; } = Array.Empty<int[]>();
    /// <summary>For each member, where along its pieces something else joins it: 0 is its start, the number of pieces its end.</summary>
    public int[][] JointsOf { get; private init; } = Array.Empty<int[]>();
    public MemberRole[] Roles { get; private init; } = Array.Empty<MemberRole>();
    /// <summary>One for each section of the input, in its order, then those of beams that lie in walls.</summary>
    public SectionValues[] Sections { get; private init; } = Array.Empty<SectionValues>();
    /// <summary>For each member, whether all of it lies in a wall and works as part of that.</summary>
    public bool[] InWall { get; private init; } = Array.Empty<bool>();
    public IReadOnlyDictionary<int, Directions> Supports { get; private init; } = new Dictionary<int, Directions>();
    public IReadOnlyList<RigidFloor> Floors { get; private init; } = Array.Empty<RigidFloor>();
    /// <summary>For each floor panel, the nodes in it.</summary>
    public int[][] NodesOfPanel { get; private init; } = Array.Empty<int[]>();
    /// <summary>What the user should know about how the model was read.</summary>
    public List<string> Notes { get; private init; } = new();
    /// <summary>What the model says that could not be followed.</summary>
    public List<string> Problems { get; private init; } = new();

    /// <summary>
    /// Joins members where one ends on another, cuts them there and in between (so bending shows), finds
    /// what they stand on, and ties each level floor together in plan. A part that nothing holds up is
    /// left out and noted. Throws <see cref="FrameProblemException"/> when there is nothing to analyse.
    /// </summary>
    public static FrameStructure Build(FrameInput input)
    {
        if (input.Members.Count == 0)
            throw new FrameProblemException(input.Problems.FirstOrDefault() ?? "This file has no analytical members to analyse. Make them in Revit with Analyze > Analytical Automation, or draw them with Analytical Member, then analyse again.");
        var notes = new List<string>(input.Notes);
        var problems = new List<string>(input.Problems);
        const Directions slides = Directions.X | Directions.Y | Directions.Z;
        if (input.Members.Count(m => ((m.StartFree | m.EndFree) & slides) != 0) is var sliding and > 0)
            problems.Add($"{Count(sliding, "member")} {(sliding == 1 ? "has" : "have")} an end that is free to slide, which Konstrui does not cover yet; it is taken as held.");
        var used = input.Members.Select(m => m.Section).Distinct().ToDictionary(i => i, i => SectionValues.Of(input.Sections[i])
            ?? throw new FrameProblemException($"Konstrui cannot work out the section \"{input.Sections[i].Name}\": Revit gives no sizes or stiffness for it."));
        var sections = input.Sections.Select((_, i) => used.GetValueOrDefault(i) ?? new SectionValues(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)).ToArray();
        foreach (var m in input.Members)
            if (input.Materials[m.Material] is { E: <= 0 } none) throw new FrameProblemException($"The material \"{none.Name}\" has no stiffness in Revit. Give it physical properties in Revit's Material Browser.");
        var roles = input.Members.Select(RoleOf).ToArray();

        var join = input.Settings.JoinWithin;
        // Joints: the ends first, then whatever ends on a member's length.
        var nodes = new NodeSet(join);
        var ends = input.Members.Select(m => (I: nodes.At(m.Start), J: nodes.At(m.End))).ToArray();
        var joints = nodes.Count;
        var storeys = input.Floors.Any(IsLevel);
        var cuts = new List<(int Node, bool Joint)>[input.Members.Count];
        for (var k = 0; k < cuts.Length; k++)
        {
            var (i, j) = ends[k];
            if (i == j) { cuts[k] = new(); notes.Add($"{input.Members[k].Name} is shorter than {join * 1000:0} mm and was left out."); continue; }
            var (a, b) = (nodes[i], nodes[j]);
            var length = (b - a).Length;
            var x = (b - a).Unit();
            var on = new List<(double At, int Node)> { (0, i) };
            for (var n = 0; n < joints; n++)
            {
                if (n == i || n == j) continue;
                var at = (nodes[n] - a).Dot(x);
                if (at > join && at < length - join && (nodes[n] - a - at * x).Length < join) on.Add((at, n));
            }
            on.Add((length, j));
            on.Sort((p, q) => p.At.CompareTo(q.At));
            var list = new List<(int, bool)> { (i, true) };
            for (var c = 1; c < on.Count; c++)
            {
                var (from, to) = (on[c - 1], on[c]);
                // Beams bend between joints, and so do columns that no floor holds: cut them so it shows, and so the moment in between is found.
                var parts = roles[k] switch
                {
                    MemberRole.Beam => Math.Max(on.Count == 2 ? 4 : 2, (int)Math.Ceiling(4 * (to.At - from.At) / length - 1e-9)),
                    MemberRole.Column when !storeys => 4,
                    _ => 1,
                };
                for (var q = 1; q < parts; q++) list.Add((nodes.Add(nodes[from.Node] + (double)q / parts * (nodes[to.Node] - nodes[from.Node])), false));
                list.Add((to.Node, true));
            }
            cuts[k] = list;
        }

        var supports = Feet(input, roles, ends, nodes, problems);
        if (supports.Count == 0) throw new FrameProblemException("Konstrui found no support to stand the frame on. Column feet are taken as supports; add columns or boundary conditions to the analytical model.");
        var held = HeldUp(nodes.Count, cuts, supports.Keys);
        var loose = Enumerable.Range(0, cuts.Length).Count(k => cuts[k].Count > 0 && !held[cuts[k][0].Node]);
        if (loose > 0) notes.Add($"{Count(loose, "member")} not joined to anything that stands on a support {(loose == 1 ? "was" : "were")} left out.");

        var pieces = new List<FramePiece>();
        var of = new int[cuts.Length][];
        var joined = new int[cuts.Length][];
        for (var k = 0; k < cuts.Length; k++)
        {
            var c = cuts[k];
            if (c.Count == 0 || !held[c[0].Node]) { of[k] = joined[k] = Array.Empty<int>(); continue; }
            var m = input.Members[k];
            of[k] = Enumerable.Range(pieces.Count, c.Count - 1).ToArray();
            joined[k] = Enumerable.Range(0, c.Count).Where(q => c[q].Joint).ToArray();
            for (var q = 1; q < c.Count; q++)
            {
                var along = nodes[c[q].Node] - nodes[c[q - 1].Node];
                var x = along.Unit();
                var z = m.Web - m.Web.Dot(x) * x;
                if (z.Length < 1e-3) z = Math.Abs(x.Z) < 0.9 ? new Point3(0, 0, 1) - x.Z * x : new Point3(0, 1, 0) - x.Y * x;
                z = z.Unit();
                pieces.Add(new(k, c[q - 1].Node, c[q].Node, along.Length, x, z.Cross(x), z, q == 1 ? m.StartFree : 0, q == c.Count - 1 ? m.EndFree : 0, m.Section));
            }
        }

        // A beam along the top of a wall, or its foot, is part of the wall there: as stiff as a storey of it, so the wall and what stands at its ends work together.
        var all = sections.ToList();
        var walled = new int[input.Members.Count];
        for (var w = 0; w < input.Members.Count; w++)
        {
            if (input.Members[w].Role != MemberRole.Wall || of[w].Length == 0) continue;
            var (wall, shape) = (input.Members[w], input.Sections[input.Members[w].Section]);
            var (way, across) = (wall.Web.Unit(), wall.Web.Cross(new(0, 0, 1)).Unit());
            bool In(Point3 p) => Math.Min(Math.Abs(p.Z - wall.Start.Z), Math.Abs(p.Z - wall.End.Z)) < join && Math.Abs((p - wall.Start).Dot(way)) < shape.Depth / 2 + shape.Width / 2 + join && Math.Abs((p - wall.Start).Dot(across)) < shape.Width / 2 + join;
            var made = -1;
            for (var i = 0; i < pieces.Count; i++)
            {
                if (roles[pieces[i].Member] != MemberRole.Beam || pieces[i].Section >= sections.Length || !In(nodes[pieces[i].I]) || !In(nodes[pieces[i].J])) continue;
                if (made < 0)
                {
                    all.Add(SectionValues.Of(new(shape.Name, SectionShape.Bar, Math.Abs(wall.End.Z - wall.Start.Z), shape.Width, 0, 0, 0))!);
                    made = all.Count - 1;
                }
                pieces[i] = pieces[i] with { Section = made, StartFree = 0, EndFree = 0 };
                walled[pieces[i].Member]++;
            }
        }

        var inUse = new bool[nodes.Count];
        foreach (var p in pieces) inUse[p.I] = inUse[p.J] = true;
        var panels = input.Floors.Select(f => IsLevel(f) ? Within(f, nodes, inUse, join) : Array.Empty<int>()).ToArray();
        var slopes = input.Floors.Count(f => !IsLevel(f) && !f.Stiffens);
        if (slopes > 0) notes.Add($"{Count(slopes, "sloping or upright panel")} {(slopes == 1 ? "is" : "are")} taken as cladding: {(slopes == 1 ? "it brings its" : "they bring their")} load to the members but {(slopes == 1 ? "does" : "do")} not stiffen the frame.");
        return new FrameStructure
        {
            Input = input, Nodes = nodes.All, Pieces = pieces.ToArray(), PiecesOf = of, JointsOf = joined, Roles = roles, Sections = all.ToArray(), InWall = walled.Select((n, m) => n > 0 && n == of[m].Length).ToArray(),
            Supports = supports.Where(s => inUse[s.Key]).ToDictionary(s => s.Key, s => s.Value), NodesOfPanel = panels, Notes = notes, Problems = problems,
            Floors = input.Settings.RigidFloors ? Tied(input, panels, supports, pieces, roles) : Array.Empty<RigidFloor>(),
        };
    }

    internal static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n:N0} {what}s";

    private static MemberRole RoleOf(FrameMember m)
    {
        if (m.Role == MemberRole.Wall) return MemberRole.Column; // it stands and carries as one
        if (m.Role != MemberRole.Other) return m.Role;
        var up = Math.Abs((m.End - m.Start).Unit().Z);
        return up > 0.9 ? MemberRole.Column : up < 0.26 ? MemberRole.Beam : MemberRole.Brace;
    }

    internal static bool IsLevel(FrameFloor f) => f.Loops.Count > 0 && f.Loops[0].Length > 2 && f.Loops[0].Max(p => p.Z) - f.Loops[0].Min(p => p.Z) < Together;

    /// <summary>What the frame stands on: the supports drawn in Revit, and a pin under every other column with nothing below it.</summary>
    private static Dictionary<int, Directions> Feet(FrameInput input, MemberRole[] roles, (int I, int J)[] ends, NodeSet nodes, List<string> problems)
    {
        var supports = new Dictionary<int, Directions>();
        var astray = 0;
        foreach (var s in input.Supports)
            if (nodes.Nearest(s.At, 0.1) is var n and >= 0) supports[n] = s.Held;
            else astray++;
        if (astray > 0) problems.Add($"{Count(astray, "support")} in Revit touch{(astray == 1 ? "es" : "")} no member and {(astray == 1 ? "was" : "were")} not used.");

        var below = new bool[nodes.Count];
        var beam = new bool[nodes.Count];
        for (var k = 0; k < ends.Length; k++)
        {
            var (i, j) = ends[k];
            var rise = nodes[j].Z - nodes[i].Z;
            if (Math.Abs(rise) > Together) below[rise > 0 ? j : i] = true;
            if (roles[k] == MemberRole.Beam) beam[i] = beam[j] = true;
        }
        // A beam that a column stands on may hold it without ending there.
        bool OnABeam(int n) => beam[n] || Enumerable.Range(0, ends.Length).Any(k => roles[k] == MemberRole.Beam && NodeSet.Between(nodes[n], nodes[ends[k].I], nodes[ends[k].J], Together));
        var lowest = Enumerable.Range(0, nodes.Count).Min(n => nodes[n].Z);
        for (var k = 0; k < ends.Length; k++)
        {
            if (roles[k] != MemberRole.Column || ends[k].I == ends[k].J) continue;
            var foot = nodes[ends[k].I].Z < nodes[ends[k].J].Z ? ends[k].I : ends[k].J;
            if (supports.ContainsKey(foot) || below[foot]) continue;
            // A wall stands on its whole length, which holds it upright.
            if (nodes[foot].Z < lowest + 0.5 || !OnABeam(foot)) supports[foot] = input.Members[k].Role == MemberRole.Wall ? Directions.All : Directions.Pinned; // near the ground, beams between feet are ground beams
        }
        return supports;
    }

    /// <summary>The nodes that some path of members joins to a support.</summary>
    private static bool[] HeldUp(int count, List<(int Node, bool Joint)>[] cuts, IEnumerable<int> supports)
    {
        var sets = new Sets(count);
        foreach (var c in cuts)
            for (var q = 1; q < c.Count; q++) sets.Join(c[0].Node, c[q].Node);
        var stand = supports.Select(sets.Of).ToHashSet();
        return Enumerable.Range(0, count).Select(n => stand.Contains(sets.Of(n))).ToArray();
    }

    private static int[] Within(FrameFloor f, NodeSet nodes, bool[] inUse, double near) =>
        Enumerable.Range(0, nodes.Count).Where(n => inUse[n] && Math.Abs(nodes[n].Z - f.Loops[0][0].Z) < Math.Max(Together, near) && Outline.Covers(f.Loops[0], nodes[n], new(0, 0, 1), Slabs.Edge)).ToArray();

    /// <summary>Panels at one height that share a node make one floor. One that rests on supports needs no tying.</summary>
    private static List<RigidFloor> Tied(FrameInput input, int[][] panels, Dictionary<int, Directions> supports, List<FramePiece> pieces, MemberRole[] roles)
    {
        var sets = new Sets(panels.Length);
        var first = new Dictionary<int, int>();
        for (var f = 0; f < panels.Length; f++)
            foreach (var n in panels[f])
                if (first.TryGetValue(n, out var other)) sets.Join(f, other);
                else first[n] = f;
        var onColumn = pieces.Where(p => roles[p.Member] == MemberRole.Column).SelectMany(p => new[] { p.I, p.J }).ToHashSet();
        var floors = new List<RigidFloor>();
        foreach (var g in Enumerable.Range(0, panels.Length).GroupBy(sets.Of))
        {
            var all = g.SelectMany(f => panels[f]).Distinct().Order().ToArray();
            if (all.Length < 2 || all.Any(supports.ContainsKey)) continue;
            var master = all.FirstOrDefault(onColumn.Contains, all[0]);
            floors.Add(new(input.Floors[g.First()].Loops[0][0].Z, master, all.Where(n => n != master).ToArray(), g.ToArray()));
        }
        return floors.OrderBy(f => f.Height).ToList();
    }

    /// <summary>Which things belong together (union and find).</summary>
    private sealed class Sets
    {
        private readonly int[] _to;
        public Sets(int n) => _to = Enumerable.Range(0, n).ToArray();
        public int Of(int i) { while (_to[i] != i) i = _to[i] = _to[_to[i]]; return i; }
        public void Join(int a, int b) => _to[Of(a)] = Of(b);
    }

    /// <summary>Points, where one near another is the same.</summary>
    private sealed class NodeSet
    {
        private readonly double _near;
        private readonly List<Point3> _all = new();
        private readonly Dictionary<(long, long, long), List<int>> _cells = new();
        public NodeSet(double near) => _near = near;
        public int Count => _all.Count;
        public Point3 this[int i] => _all[i];
        public Point3[] All => _all.ToArray();

        private (long, long, long) Cell(Point3 p, double size) => ((long)Math.Floor(p.X / size), (long)Math.Floor(p.Y / size), (long)Math.Floor(p.Z / size));

        public int At(Point3 p)
        {
            var (x, y, z) = Cell(p, _near);
            var best = -1;
            for (var i = x - 1; i <= x + 1; i++)
                for (var j = y - 1; j <= y + 1; j++)
                    for (var k = z - 1; k <= z + 1; k++)
                        foreach (var n in _cells.GetValueOrDefault((i, j, k)) ?? new())
                            if ((_all[n] - p).Length is var d && d < _near && (best < 0 || d < (_all[best] - p).Length)) best = n;
            return best >= 0 ? best : Add(p);
        }

        public int Add(Point3 p)
        {
            var c = Cell(p, _near);
            if (!_cells.TryGetValue(c, out var list)) _cells[c] = list = new List<int>(1);
            list.Add(_all.Count);
            _all.Add(p);
            return _all.Count - 1;
        }

        public int Nearest(Point3 p, double within)
        {
            var best = -1;
            for (var n = 0; n < _all.Count; n++)
                if ((_all[n] - p).Length is var d && d < within && (best < 0 || d < (_all[best] - p).Length)) best = n;
            return best;
        }

        public static bool Between(Point3 p, Point3 a, Point3 b, double near)
        {
            var along = (b - a).Unit();
            var at = (p - a).Dot(along);
            return at > -near && at < (b - a).Length + near && (p - a - at * along).Length < near;
        }
    }
}

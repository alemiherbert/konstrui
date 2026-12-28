using Konstrui.Scene;

namespace Konstrui.Analysis;

/// <summary>What the usual loads start from: kN/m², and kN per metre of floor edge for the walls. In Revit they can be changed like any other load.</summary>
public sealed record UsualAmounts(double Finishes = 0.9, double Floors = 3.3, double Roof = 1.5, double Walls = 3.6, double Wind = 1.2);

/// <summary>
/// The loads and load combinations a building usually has, for a Revit file that has none yet. Only a list:
/// Revit's side draws them as Revit's own loads. What the file already has is left alone.
/// </summary>
public static class UsualLoads
{
    /// <summary>What is missing: every load case (the file's, then new ones with element 0), the loads to draw, and combinations when the file has none.</summary>
    public static FrameLoadings For(FrameStructure s, UsualAmounts amounts)
    {
        var cases = new List<FrameCase>(s.Input.Cases);
        var loads = new List<FrameLoad>();
        bool Has(LoadNature n) => s.Input.Loads.Any(l => s.Input.Cases[l.Case].Nature == n);
        // The file's own case of a kind (or its second), else a new one named as Revit names them.
        int CaseOf(LoadNature nature, string name, int nth = 0)
        {
            var own = Enumerable.Range(0, cases.Count).Where(i => cases[i].Nature == nature).ToArray();
            if (own.Length > nth) return own[nth];
            var number = nth + 1;
            while (cases.Any(c => c.Name == name + number)) number++;
            cases.Add(new(0, name + number, nature));
            return cases.Count - 1;
        }
        var slabs = new Slabs(s);
        var goesUp = s.Pieces.Where(p => s.Roles[p.Member] == MemberRole.Column).Select(p => s.Nodes[p.I].Z < s.Nodes[p.J].Z ? p.I : p.J).ToHashSet();
        var panels = s.Input.Floors.Select((f, i) => (Floor: f, Nodes: s.NodesOfPanel[i], Normal: Slabs.NormalOf(f.Loops), Level: FrameStructure.IsLevel(f)))
            .Where(p => p.Normal is { } n && Math.Abs(n.Z) > 0.3 && slabs.Spread(p.Floor.Loops, out _) is { Count: > 0 }).ToArray(); // floors and roofs that something holds
        bool IsRoof((FrameFloor Floor, int[] Nodes, Point3? Normal, bool Level) p) => !p.Level || !p.Nodes.Any(goesUp.Contains);
        void Area(int @case, FrameFloor f, double down, bool projected) => loads.Add(new(0, @case, LoadKind.Area, f.Loops, new Point3[] { new(0, 0, -down) }, Array.Empty<Point3>(), projected, f.Element));

        var dead = CaseOf(LoadNature.Dead, "DL"); // always: the frame's own weight goes with it
        var edges = Edges(s, panels.Where(p => p.Level).Select(p => p.Floor).ToArray());
        if (!Has(LoadNature.Dead))
        {
            if (amounts.Finishes > 0) foreach (var p in panels.Where(p => p.Level)) Area(dead, p.Floor, amounts.Finishes, false);
            var walled = panels.Where(p => !IsRoof(p)).SelectMany(p => p.Nodes).ToHashSet();
            if (amounts.Walls > 0)
                foreach (var e in edges.Where(e => walled.Contains(e.From) && walled.Contains(e.To))) loads.Add(Line(dead, e, new(0, 0, -amounts.Walls)));
        }
        if (!Has(LoadNature.Live) && amounts.Floors > 0 && panels.Any(p => !IsRoof(p)))
        {
            var live = CaseOf(LoadNature.Live, "LL");
            foreach (var p in panels.Where(p => !IsRoof(p))) Area(live, p.Floor, amounts.Floors, false);
        }
        if (!Has(LoadNature.RoofLive) && amounts.Roof > 0 && panels.Any(IsRoof))
        {
            var roof = CaseOf(LoadNature.RoofLive, "LR");
            foreach (var p in panels.Where(IsRoof)) Area(roof, p.Floor, amounts.Roof, !p.Level);
        }
        if (!Has(LoadNature.Wind) && amounts.Wind > 0)
            for (var way = 0; way < 2; way++)
            {
                var push = Wind(s, edges, amounts.Wind, way == 0 ? new(1, 0, 0) : new(0, 1, 0));
                if (push.Count == 0) continue;
                var wind = CaseOf(LoadNature.Wind, "WIND", way);
                loads.AddRange(push.Select(l => l with { Case = wind }));
            }

        var used = s.Input.Loads.Concat(loads).Select(l => l.Case).Append(dead).ToHashSet();
        return new(cases, loads, s.Input.Combinations.Count > 0 ? Array.Empty<FrameCombination>() : Combinations.Eurocode(cases, used.Contains));

        FrameLoad Line(int @case, Edge e, Point3 force) => new(0, @case, LoadKind.Line, new[] { new[] { s.Nodes[e.From], s.Nodes[e.To] } }, new[] { force, force }, Array.Empty<Point3>(), false, s.Input.Members[e.Member].Element);
    }

    /// <summary>What a list of missing loads holds, in words; empty when nothing is missing.</summary>
    public static IReadOnlyList<string> Describe(FrameLoadings missing)
    {
        var kinds = missing.Loads.Select(l => missing.Cases[l.Case].Nature).ToHashSet();
        return new (bool Has, string Words)[]
        {
            (kinds.Contains(LoadNature.Dead), "dead loads"), (kinds.Contains(LoadNature.Live), "live loads"), (kinds.Contains(LoadNature.RoofLive), "roof loads"),
            (kinds.Contains(LoadNature.Wind), "wind"), (missing.Combinations.Count > 0, "load combinations"),
        }.Where(w => w.Has).Select(w => w.Words).ToArray();
    }

    /// <summary>A stretch of a beam along the outer edge of a floor, and the way that edge faces.</summary>
    private readonly record struct Edge(int Member, int From, int To, double Length, Point3 Out);

    /// <summary>Where floors end: beams with floor on one side only. Joints between panels are no edges.</summary>
    private static List<Edge> Edges(FrameStructure s, FrameFloor[] level)
    {
        bool Floor(Point3 at) => level.Any(f => Math.Abs(f.Loops[0][0].Z - at.Z) < FrameStructure.Together && Outline.Covers(f.Loops[0], at, new(0, 0, 1)));
        var edges = new List<Edge>();
        for (var m = 0; m < s.PiecesOf.Length; m++)
        {
            if (s.Roles[m] != MemberRole.Beam) continue;
            foreach (var i in s.PiecesOf[m])
            {
                var p = s.Pieces[i];
                if (Math.Abs(s.Nodes[p.I].Z - s.Nodes[p.J].Z) > FrameStructure.Together) continue;
                var middle = 0.5 * (s.Nodes[p.I] + s.Nodes[p.J]);
                var aside = new Point3(-p.X.Y, p.X.X, 0).Unit();
                bool left = Floor(middle + 0.5 * aside), right = Floor(middle - 0.5 * aside);
                if (left == right) continue;
                var outward = left ? -1 * aside : aside;
                if (edges.Count > 0 && edges[^1] is var last && last.Member == m && last.To == p.I && (last.Out - outward).Length < 1e-6) edges[^1] = last with { To = p.J, Length = last.Length + p.Length };
                else edges.Add(new(m, p.I, p.J, p.Length, outward));
            }
        }
        return edges;
    }

    /// <summary>
    /// The wind on the side it comes from, brought to the levels where columns are joined: each takes half the
    /// height to the next one, the lowest half goes to the ground, and what stands above the top level goes to
    /// it. Where there is a floor it is a line load on that floor's edge, else a force on each column.
    /// </summary>
    private static List<FrameLoad> Wind(FrameStructure s, List<Edge> edges, double pressure, Point3 way)
    {
        var joints = new Dictionary<int, int>(); // node to column
        for (var m = 0; m < s.PiecesOf.Length; m++)
            if (s.Roles[m] == MemberRole.Column)
                foreach (var j in s.JointsOf[m]) joints.TryAdd(j == 0 ? s.Pieces[s.PiecesOf[m][0]].I : s.Pieces[s.PiecesOf[m][j - 1]].J, m);
        var levels = new List<List<int>>();
        foreach (var n in joints.Keys.OrderBy(n => s.Nodes[n].Z))
            if (levels.Count > 0 && s.Nodes[n].Z - s.Nodes[levels[^1][0]].Z < 0.1) levels[^1].Add(n);
            else levels.Add(new() { n });
        double Height(int i) => s.Nodes[levels[i][0]].Z;
        double Across(Point3 p) => p.X * way.Y + p.Y * way.X;
        var push = new List<FrameLoad>();
        for (var i = 1; i < levels.Count; i++)
        {
            var z = Height(i);
            var high = (z - Height(i - 1)) / 2 + (i + 1 < levels.Count ? (Height(i + 1) - z) / 2 : s.Nodes.Max(n => n.Z) - z);
            var facing = edges.Where(e => Math.Abs(s.Nodes[e.From].Z - z) < 0.1 && e.Out.Dot(way) < -0.1).ToArray();
            foreach (var e in facing)
            {
                var q = -e.Out.Dot(way) * pressure * high * way;
                push.Add(new(0, 0, LoadKind.Line, new[] { new[] { s.Nodes[e.From], s.Nodes[e.To] } }, new[] { q, q }, Array.Empty<Point3>(), false, s.Input.Members[e.Member].Element));
            }
            if (facing.Length > 0) continue;
            var face = s.Nodes.Where(n => Math.Abs(n.Z - z) < 0.1).Select(Across).ToArray();
            var free = levels[i].Where(n => !s.Supports.ContainsKey(n)).ToArray();
            var each = pressure * (face.Max() - face.Min()) * high / Math.Max(free.Length, 1);
            if (each > 1e-6) push.AddRange(free.Select(n => new FrameLoad(0, 0, LoadKind.Point, new[] { new[] { s.Nodes[n] } }, new[] { each * way }, new Point3[1], false, s.Input.Members[joints[n]].Element)));
        }
        return push;
    }
}

/// <summary>Load combinations to EN 1990 with the UK National Annex: 6.10a and 6.10b, wind from both sides, and wind that lifts.</summary>
public static class Combinations
{
    /// <param name="used">Which cases have anything in them.</param>
    public static IReadOnlyList<FrameCombination> Eurocode(IReadOnlyList<FrameCase> cases, Func<int, bool> used)
    {
        int[] Of(params LoadNature[] n) => Enumerable.Range(0, cases.Count).Where(i => n.Contains(cases[i].Nature) && used(i)).ToArray();
        int[] dead = Of(LoadNature.Dead), imposed = Of(LoadNature.Live).Concat(Of(LoadNature.RoofLive)).ToArray(), snow = Of(LoadNature.Snow), wind = Of(LoadNature.Wind);
        var all = new List<FrameCombination>();
        int strong = 0, service = 0;
        void Add(LimitState state, string what, double d, double i, double s, int w = -1, double by = 0)
        {
            var parts = dead.Select(c => new CasePart(c, d)).Concat(imposed.Select(c => new CasePart(c, i))).Concat(snow.Select(c => new CasePart(c, s))).Where(p => p.Factor != 0).ToList();
            if (w >= 0) parts.Add(new(w, by));
            var name = $"{(state == LimitState.Ultimate ? $"ULS {++strong}" : $"SLS {++service}")} {what}";
            all.Add(new(0, string.Concat(name.Where(ch => !"\\:{}[]|;<>?`~".Contains(ch))), state, parts));
        }
        // Imposed 0.7, snow and wind 0.5 when they go along with something else: UK NA to BS EN 1990, Table NA.A1.1.
        const LimitState u = LimitState.Ultimate, v = LimitState.Serviceability;
        var live = imposed.Length > 0 ? "live" : "dead"; // Revit's word for imposed
        Add(u, $"{live} (6.10a)", 1.35, 1.05, 0.75);
        if (imposed.Length > 0) Add(u, $"{live} (6.10b)", 1.25, 1.5, 0.75);
        if (snow.Length > 0) Add(u, "snow", 1.25, 1.05, 1.5);
        foreach (var w in wind)
        {
            var name = cases[w].Name;
            var sides = new[] { (1, name), (-1, name + " reversed") };
            if (imposed.Length > 0) foreach (var (sign, side) in sides) Add(u, $"{live} with {side}", 1.25, 1.5, 0.75, w, 0.75 * sign);
            foreach (var (sign, side) in sides) Add(u, $"{side} with {live}", 1.25, 1.05, 0.75, w, 1.5 * sign);
            foreach (var (sign, side) in sides) Add(u, $"{side} lifting", 1.0, 0, 0, w, 1.5 * sign);
        }
        Add(v, live, 1, 1, 0.5);
        foreach (var w in wind)
            foreach (var (sign, side) in new[] { (1, cases[w].Name), (-1, cases[w].Name + " reversed") }) Add(v, side, 1, 0.7, 0.5, w, sign);
        return all;
    }
}

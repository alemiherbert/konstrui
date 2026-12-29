using System.Globalization;
using Konstrui.Engine.Model;
using Konstrui.Scene;

namespace Konstrui.Analysis;

/// <summary>Checks every steel member, stretch by stretch between the joints that hold it, under every combination.</summary>
internal static class FrameChecks
{
    /// <summary>How far from a column's face a pinned beam is taken to rest on it, metres (simple construction, SCI P362).</summary>
    private const double Seat = 0.1;

    /// <summary>What a member's sag is measured under.</summary>
    public const string LiveAlone = "Live load, unfactored", DeadAndLive = "Dead and live load, unfactored";

    /// <param name="sagAt">How far up a node moves under the live loads.</param>
    /// <param name="allAt">The same under dead and live loads together.</param>
    public static MemberResult[] Of(FrameStructure s, FrameLoading loading, IReadOnlyList<FrameRun> runs, Func<int, double> sagAt, Func<int, double> allAt)
    {
        var onColumn = new Dictionary<int, int>(); // how many column pieces meet at a node
        var beamsAt = new Dictionary<int, List<(int Piece, bool Start)>>();
        for (var i = 0; i < s.Pieces.Length; i++)
        {
            var p = s.Pieces[i];
            if (s.Roles[p.Member] == MemberRole.Column)
                foreach (var n in new[] { p.I, p.J }) onColumn[n] = onColumn.GetValueOrDefault(n) + 1;
            if (s.Roles[p.Member] != MemberRole.Beam) continue;
            if (p.StartFree.HasFlag(Directions.TurnY)) At(p.I).Add((i, true));
            if (p.EndFree.HasFlag(Directions.TurnY)) At(p.J).Add((i, false));
        }
        List<(int Piece, bool Start)> At(int node) => beamsAt.TryGetValue(node, out var l) ? l : beamsAt[node] = new();

        var results = new MemberResult[s.PiecesOf.Length];
        Parallel.For(0, results.Length, m => results[m] = Member(m));
        return results;

        MemberResult Member(int m)
        {
            MemberResult Not(string why) => new(m, null, "", "", "", why);
            var member = s.Input.Members[m];
            var (section, material) = (s.Input.Sections[member.Section], s.Input.Materials[member.Material]);
            if (s.PiecesOf[m].Length == 0) return Not("not joined to anything that stands on a support");
            if (s.InWall[m]) return Not("it lies in a wall and works as part of it");
            if (!material.Steel) return Not(material.Concrete ? "concrete is analysed but not checked yet" : $"{material.Name} is not steel");
            if (material.Yield <= 0) return Not($"Revit has no yield strength for the steel {material.Name}");
            if (section.Shape == SectionShape.Other) return Not($"the shape of {section.Name} is not covered yet");
            var v = s.Sections[member.Section];
            var pieces = s.PiecesOf[m];
            var chain = pieces.Select(p => s.Pieces[p].I).Append(s.Pieces[pieces[^1]].J).ToArray();
            var along = new double[chain.Length];
            for (var k = 1; k < along.Length; k++) along[k] = along[k - 1] + s.Pieces[pieces[k - 1]].Length;
            var joints = s.JointsOf[m];
            var beam = s.Roles[m] == MemberRole.Beam;
            // A beam runs from column to column (or from its ends); in between, other members and the slab hold it sideways only.
            var spans = beam ? joints.Where(j => j == 0 || j == chain.Length - 1 || onColumn.ContainsKey(chain[j])).ToArray() : joints;
            var slab = beam && s.Input.Settings.SlabRestrains && loading.UnderSlab.Contains(m);

            var best = new MemberResult(m, 0, "Nothing acts on it", "", "");
            var rows = new List<CheckRow>();
            var hardest = new List<CheckReport>(); // of each check, by its name
            void Keep(CheckRow r, string under, Demand of)
            {
                var at = hardest.FindIndex(h => h.Name == r.Name);
                if (at >= 0 && hardest[at].Part >= r.Part) return;
                var made = new CheckReport(r.Name, r.Clause, r.Demand, r.Capacity, r.Unit, r.Part, under, of);
                if (at >= 0) hardest[at] = made;
                else hardest.Add(made);
            }
            foreach (var run in runs)
                for (var j = 1; j < joints.Length; j++)
                {
                    int from = joints[j - 1], to = joints[j];
                    var ends = pieces[from..to].Select(p => run.Forces[p]).ToArray();
                    double Most(Func<ElementForces3D, double> a, Func<ElementForces3D, double> b) => ends.Max(e => Math.Max(Math.Abs(a(e)), Math.Abs(b(e))));
                    var n = ends.SelectMany(e => new[] { e.NStart, e.NEnd }).ToArray();
                    var middles = pieces[from..to].Select(run.Middle).ToArray();
                    double my = Math.Max(Most(e => e.MyStart, e => e.MyEnd), middles.Max(x => Math.Abs(x.My))), mz = Math.Max(Most(e => e.MzStart, e => e.MzEnd), middles.Max(x => Math.Abs(x.Mz)));
                    double start = ends[0].MyStart, end = ends[^1].MyEnd;
                    if (s.Roles[m] == MemberRole.Column && (Seats(run, section, chain[from], pieces[from]), Seats(run, section, chain[to], pieces[to - 1])) is var (a, b))
                    {
                        my += Math.Max(a.My, b.My);
                        mz += Math.Max(a.Mz, b.Mz);
                        start = end = my; // taken as the same all along
                    }
                    var free = along[to] - along[from];
                    var span = spans.Where(x => x >= to).Min() is var next && spans.Where(x => x <= from).Max() is var before ? along[next] - along[before] : free;
                    var f = new Forces(Math.Max(0, -n.Min()), Math.Max(0, n.Max()), Most(e => e.VzStart, e => e.VzEnd), my, mz, start, end);
                    rows.Clear();
                    if (!SteelCheck.All(section, v, material, f, span, slab ? 0 : free, rows)) return Not($"{section.Name} is too slender for these checks (Class 4) under {run.Name}");
                    var use = SteelCheck.Hardest(rows);
                    foreach (var r in rows) Keep(r, run.Name, new(f.Compression, f.Tension, f.Shear, f.My, f.Mz, f.MyStart, f.MyEnd, span, slab ? 0 : free));
                    if (use.Part > best.Use) best = new(m, use.Part, use.Check, Words(f), run.Name);
                }
            if (!beam) return Told();
            (double Down, double Length) all = (0, 1);
            for (var j = 1; j < spans.Length; j++)
            {
                var part = chain[spans[j - 1]..(spans[j] + 1)];
                var length = along[spans[j]] - along[spans[j - 1]];
                var loose = Hangs(m, part[0]) || Hangs(m, part[^1]);
                var sag = Sag(s, part, sagAt, loose);
                if (Sag(s, part, allAt, loose) is var down && down / length > all.Down / all.Length) all = (down, length);
                var set = s.Input.Settings;
                void Limit(string name, string clause, double moved, double limit, string under)
                {
                    var most = length / (loose ? limit / 2 : limit); // half the span counts for a cantilever, as in the UK annex
                    if (moved <= 0) return;
                    Keep(new(name, clause, moved * 1000, most * 1000, "mm", moved / most), under, default);
                    if (moved / most > best.Use) best = new(m, moved / most, name, string.Create(CultureInfo.InvariantCulture, $"{moved * 1000:0.0} mm in {length:0.0} m"), under);
                }
                Limit("Live load deflection", "NA 2.23", sag, set.LiveDeflection, LiveAlone);
                if (set.TotalDeflection > 0) Limit("Total deflection", "7.2.1", Sag(s, part, allAt, loose), set.TotalDeflection, DeadAndLive);
            }
            return Told() with { Sags = all.Down > 0 ? all : null };

            MemberResult Told()
            {
                hardest.Sort((a, b) => b.Part.CompareTo(a.Part));
                return best with { Checks = hardest };
            }
        }

        // An end that nothing else touches: a cantilever's.
        bool Hangs(int m, int node) => !s.Supports.ContainsKey(node) && !s.Pieces.Any(p => p.Member != m && (p.I == node || p.J == node));

        // What pinned beams' ends turn a column by, resting off its middle. The lifts above and below share it.
        (double My, double Mz) Seats(FrameRun run, FrameSection column, int node, int piece)
        {
            if (!beamsAt.TryGetValue(node, out var beams)) return default;
            var c = s.Pieces[piece];
            double y = 0, z = 0, deep = column.Depth / 2 + Seat, wide = (column.Shape == SectionShape.I ? column.Web : column.Width) / 2 + Seat;
            foreach (var (b, first) in beams)
            {
                var p = s.Pieces[b];
                var force = Math.Abs(first ? run.Forces[b].VzStart : run.Forces[b].VzEnd);
                var away = (first ? 1 : -1) * p.X;
                y += force * away.Dot(c.Z) * deep;
                z += force * away.Dot(c.Y) * wide;
            }
            var share = onColumn.GetValueOrDefault(node) > 1 ? 0.5 : 1;
            return (Math.Abs(y) * share, Math.Abs(z) * share);
        }
    }

    /// <summary>How far a run of nodes goes down below the straight line between its ends, or below its held end when one end hangs free.</summary>
    public static double Sag(FrameStructure s, int[] chain, Func<int, double> up, bool loose)
    {
        double a = up(chain[0]), b = up(chain[^1]), length = (s.Nodes[chain[^1]] - s.Nodes[chain[0]]).Length;
        if (loose) return Math.Abs(b - a);
        return Math.Max(0, chain.Max(n => a + (b - a) * (s.Nodes[n] - s.Nodes[chain[0]]).Length / length - up(n)));
    }

    private static string Words(Forces f)
    {
        var words = new List<string>();
        void Say(double size, string what, string unit) { if (size >= 0.5) words.Add(string.Create(CultureInfo.InvariantCulture, $"{what} {size:N0} {unit}")); }
        if (f.Compression >= f.Tension) Say(f.Compression, "compression", "kN");
        else Say(f.Tension, "tension", "kN");
        Say(f.My, "moment", "kNm");
        Say(f.Mz, "minor-axis moment", "kNm");
        Say(f.Shear, "shear", "kN");
        return string.Join(", ", words);
    }
}

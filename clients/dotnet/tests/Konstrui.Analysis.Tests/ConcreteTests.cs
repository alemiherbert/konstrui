using Konstrui.Scene;
using static Konstrui.Analysis.Tests.Buildings;

namespace Konstrui.Analysis.Tests;

/// <summary>What a concrete building needs of the analysis: slabs that carry both ways, walls that stiffen it, and concrete that cracks. Against sums on paper.</summary>
public class ConcreteTests
{
    private static readonly FrameMaterial C40 = new("C40/50", false, 35_000, 0.2, 2500, 0) { Concrete = true };
    private static readonly FrameSection Beam40 = new("400 x 650", SectionShape.Bar, 0.65, 0.4, 0, 0, 0), Column60 = new("600 x 600", SectionShape.Bar, 0.6, 0.6, 0, 0, 0), Wall30 = new("Wall 300", SectionShape.Bar, 7.5, 0.3, 0, 0, 0);
    private static readonly AnalysisSettings Whole = new() { ConcreteStiffness = 1 };

    private static FrameMember B(string name, Point3 a, Point3 b, Directions ends = 0) => new(name.GetHashCode(), name, MemberRole.Beam, 0, 0, a, b, Up, ends, ends);
    private static FrameMember C(string name, double x, double y, double z0, double z1) => new(name.GetHashCode(), name, MemberRole.Column, 1, 0, new(x, y, z0), new(x, y, z1), Across);
    private static FrameMember W(string name, double x, double y, double z0, double z1, Point3 along) => new(name.GetHashCode(), name, MemberRole.Wall, 2, 0, new(x, y, z0), new(x, y, z1), along);
    private static FrameInput Concrete(IEnumerable<FrameMember> members, params FrameFloor[] floors) => new(members.ToArray(), new[] { Beam40, Column60, Wall30 }, new[] { C40 }, floors, Array.Empty<FrameSupport>(), Array.Empty<string>()) { Settings = Whole };
    private static FrameFloor Slab(double x, double y, double z, params Point3[][] holes) => Floor(0, 0, x, y, z, 0) is var f ? f with { TwoWay = true, Loops = f.Loops.Concat(holes).ToArray() } : f;
    private static void Near(double expected, double actual, double part) => Assert.InRange(actual, expected - Math.Abs(expected) * part - 1e-9, expected + Math.Abs(expected) * part + 1e-9);

    // ---------- Slabs that carry both ways ----------

    /// <summary>A bay on four columns, with 5 kN/m² all over it.</summary>
    private static FrameInput Bay(double x, double y, Directions ends = 0) => Concrete(new[]
    {
        C("1", 0, 0, 0, 3), C("2", x, 0, 0, 3), C("3", x, y, 0, 3), C("4", 0, y, 0, 3),
        B("south", new(0, 0, 3), new(x, 0, 3), ends), B("north", new(0, y, 3), new(x, y, 3), ends), B("west", new(0, 0, 3), new(0, y, 3), ends), B("east", new(x, 0, 3), new(x, y, 3), ends),
    }, Slab(x, y, 3)) with
    {
        Cases = new[] { new FrameCase(1, "LL1", LoadNature.Live) }, Combinations = new[] { new FrameCombination(1, "All", LimitState.Ultimate, new CasePart[] { new(0, 1) }) },
        Loads = new[] { new FrameLoad(1, 0, LoadKind.Area, Slab(x, y, 3).Loops, new Point3[] { new(0, 0, -5) }, Array.Empty<Point3>()) },
    };

    private static Dictionary<string, (double Total, double Widest)> Carried(FrameInput f)
    {
        var s = FrameStructure.Build(f);
        var c = FrameLoading.Of(s);
        Assert.Empty(c.Problems);
        return c.Cases[0].Along.GroupBy(l => f.Members[s.Pieces[l.Piece].Member].Name).ToDictionary(g => g.Key, g => (-g.Sum(l => l.Total.Z), -g.Min(l => Math.Min(l.Qa.Z, l.Qb.Z))));
    }

    [Fact]
    public void A_square_bay_gives_each_beam_a_triangle_and_an_oblong_one_triangles_and_trapezoids()
    {
        var square = Carried(Bay(6, 6));
        Assert.All(new[] { "south", "north", "west", "east" }, b => { Near(6 * 6 * 5 / 4.0, square[b].Total, 1e-3); Near(3 * 5, square[b].Widest, 0.01); });
        var oblong = Carried(Bay(8, 6));
        foreach (var b in new[] { "west", "east" }) { Near(0.5 * 6 * 3 * 5, oblong[b].Total, 1e-3); Near(3 * 5, oblong[b].Widest, 0.01); }   // the short sides: triangles
        foreach (var b in new[] { "south", "north" }) { Near((8 + 2) / 2.0 * 3 * 5, oblong[b].Total, 1e-3); Near(3 * 5, oblong[b].Widest, 0.01); } // the long: trapezoids
        Assert.True(FrameLoading.Of(FrameStructure.Build(Bay(8, 6))).Cases[0].Along.Count <= 24, "a load every few centimetres would keep the engine busy for nothing");
    }

    [EngineFact]
    public async Task A_beam_under_a_triangle_bends_as_the_sum_on_paper_says()
    {
        // Pinned ends, so W L / 6 with W = 45 kN; own weight taken off.
        var r = await FrameAnalysis.RunAsync(Bay(6, 6, Buildings.Pinned) with { Supports = new[] { (0.0, 0.0), (6, 0), (6, 6), (0, 6) }.Select(p => new FrameSupport(new(p.Item1, p.Item2, 0), Directions.All)).ToArray() }, TestEngine.Path!);
        Near(45 * 6 / 6.0, r.Along(Array.FindIndex(r.Structure.Input.Members.ToArray(), m => m.Name == "south"), r.Structure.Input.Cases[0])!.My.Max(), 0.01);
    }

    [Fact]
    public void Bays_share_their_beams_and_an_opening_takes_nothing()
    {
        var members = new List<FrameMember>();
        for (var i = 0; i < 3; i++) for (var j = 0; j < 2; j++) members.Add(C($"{i}{j}", 6 * i, 6 * j, 0, 3));
        for (var i = 0; i < 2; i++) for (var j = 0; j < 2; j++) members.Add(B($"x{i}{j}", new(6 * i, 6 * j, 3), new(6 * i + 6, 6 * j, 3)));
        for (var i = 0; i < 3; i++) members.Add(B($"y{i}", new(6 * i, 0, 3), new(6 * i, 6, 3)));
        FrameInput With(params Point3[][] holes)
        {
            var slab = Slab(12, 6, 3, holes);
            return Concrete(members, slab) with { Cases = new[] { new FrameCase(1, "LL1", LoadNature.Live) }, Loads = new[] { new FrameLoad(1, 0, LoadKind.Area, slab.Loops, new Point3[] { new(0, 0, -5) }, Array.Empty<Point3>()) } };
        }
        var whole = Carried(With());
        Near(2 * whole["y0"].Total, whole["y1"].Total, 1e-3); // the one between has a bay on either side
        Near(12 * 6 * 5, whole.Values.Sum(v => v.Total), 1e-4);
        var hole = Carried(With(new Point3[] { new(6, 0, 3), new(12, 0, 3), new(12, 6, 3), new(6, 6, 3) }));
        Near(6 * 6 * 5, hole.Values.Sum(v => v.Total), 1e-4);
        Near(whole["y0"].Total, hole["y1"].Total, 1e-3); // one bay is left to it
        Assert.False(hole.ContainsKey("y2"));
    }

    // ---------- Walls ----------

    private static FrameLoad Push(double x, double y, double z, double force) => new(1, 0, LoadKind.Point, new[] { new[] { new Point3(x, y, z) } }, new Point3[] { new(0, force, 0) }, Array.Empty<Point3>());
    private static FrameInput Pushed(FrameInput f, FrameLoad push) => f with { Cases = new[] { new FrameCase(1, "WIND1", LoadNature.Wind) }, Loads = new[] { push }, Combinations = new[] { new FrameCombination(1, "All", LimitState.Ultimate, new CasePart[] { new(0, 1) }) } };
    private static async Task<double> Top(FrameInput f) => (await FrameAnalysis.RunAsync(f, TestEngine.Path!)).Sway.Single().Move;

    [EngineFact]
    public async Task A_wall_stands_fixed_at_its_foot_and_bends_and_shears_as_one()
    {
        // 7.5 m long, 0.3 thick, 36 m high, 1,000 kN at the top along it.
        const double h = 36, e = 35e6, i = 0.3 * 7.5 * 7.5 * 7.5 / 12, shear = 5 / 6.0 * 0.3 * 7.5;
        var paper = 1000 * h * h * h / (3 * e * i) + 1000 * h / (e / 2.4 * shear);
        var wall = Pushed(Concrete(Enumerable.Range(0, 10).Select(k => W($"W{k}", 0, 0, 3.6 * k, 3.6 * k + 3.6, Across))), Push(0, 0, h, 1000));
        // First order, as on paper: so thin a wall by itself would not stand up across its length once cracked.
        Near(paper, await Top(wall with { Settings = Whole with { SecondOrder = false } }), 0.02);
        Near(2 * paper, await Top(wall with { Settings = Whole with { SecondOrder = false, ConcreteStiffness = 0.5 } }), 0.02);
    }

    /// <summary>With a column at each end and beams along its top the wall works as one section with them, as built.</summary>
    [EngineFact]
    public async Task Columns_at_a_walls_ends_work_with_it()
    {
        const double h = 36, e = 35e6;
        var members = new List<FrameMember>();
        for (var k = 0; k < 10; k++)
        {
            members.Add(W($"W{k}", 0, 3.75, 3.6 * k, 3.6 * k + 3.6, Across));
            members.Add(C($"A{k}", 0, 0, 3.6 * k, 3.6 * k + 3.6));
            members.Add(C($"B{k}", 0, 7.5, 3.6 * k, 3.6 * k + 3.6));
            members.Add(B($"T{k}", new(0, 0, 3.6 * k + 3.6), new(0, 7.5, 3.6 * k + 3.6)));
        }
        var f = Pushed(Concrete(members) with { Supports = new[] { 0, 7.5 }.Select(y => new FrameSupport(new(0, y, 0), Directions.All)).ToArray() }, Push(0, 3.75, h, 1000));
        double i = 0.3 * 7.5 * 7.5 * 7.5 / 12 + 2 * 0.36 * 3.75 * 3.75, paper = 1000 * h * h * h / (3 * e * i) + 1000 * h / (e / 2.4 * 5 / 6.0 * 0.3 * 7.5);
        Near(paper, await Top(f), 0.1);
        // The beams are inside the wall: what they carry there is the wall's own business and no diagram of theirs.
        var r = FrameReports.Of(await FrameAnalysis.RunAsync(f, TestEngine.Path!), 0);
        var tie = members.FindIndex(m => m.Name == "T4");
        Assert.All(r.Forces, x => Assert.Empty(x.Along[tie]));
        Assert.Contains("wall", r.Members[tie].NotChecked);
        // And the wall has forces like any member: 1,000 kN of shear along it, and nearly all of the moment at its foot.
        Near(1000, Enumerable.Range(0, r.Forces[^1].Along[0].Length / ForcesUnder.Numbers).Max(k => Math.Abs(r.Forces[^1].Along[0][k * ForcesUnder.Numbers + 3])), 0.05);
    }

    [Fact]
    public void What_is_new_about_a_frame_travels_with_it()
    {
        var f = Concrete(new[] { W("W", 0, 0, 0, 3.6, Across) }, Slab(6, 6, 3), Slab(6, 6, 6) with { TwoWay = false, Stiffens = true });
        var s = new MemoryStream();
        ViewerWire.WriteFrame(s, f with { Settings = new() { ConcreteStiffness = 0.7 }, Materials = new[] { C40 with { Cylinder = 40 } } });
        s.Position = 0;
        var back = ViewerWire.ReadFrame(s);
        Assert.Equal(MemberRole.Wall, back.Members[0].Role);
        Assert.Equal((true, false, false, true), (back.Floors[0].TwoWay, back.Floors[0].Stiffens, back.Floors[1].TwoWay, back.Floors[1].Stiffens));
        Assert.Equal((true, 40), (back.Materials[0].Concrete, back.Materials[0].Cylinder));
        Assert.Equal(0.7, back.Settings.ConcreteStiffness);
        Assert.False(new AnalysisSettings { ConcreteStiffness = 0 }.IsSound);
    }

    [EngineFact]
    public async Task Concrete_that_is_not_checked_says_so_plainly()
    {
        var r = await FrameAnalysis.RunAsync(Bay(6, 6), TestEngine.Path!);
        Assert.All(r.Members, m => Assert.Contains("concrete", m.NotChecked, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(FrameReports.Of(r, 0).Notes, n => n.Contains("cracked", StringComparison.OrdinalIgnoreCase) || n.Contains("stiffness"));
    }
}

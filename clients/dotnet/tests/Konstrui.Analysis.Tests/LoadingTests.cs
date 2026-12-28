using Konstrui.Scene;
using static Konstrui.Analysis.Tests.Buildings;

namespace Konstrui.Analysis.Tests;

/// <summary>Where loads go. Whatever is drawn in Revit, every kN of it must arrive on the frame or be reported.</summary>
public class LoadingTests
{
    private static readonly FrameCase[] Cases = { new(1, "DL1", LoadNature.Dead), new(2, "LL1", LoadNature.Live), new(3, "WIND1", LoadNature.Wind) };

    /// <summary>A bay of columns with edge beams, and floor beams along x at the given y.</summary>
    private static FrameInput Bay(double wide, double deep, double[] beamsAt, params FrameFloor[] floors)
    {
        var m = new List<FrameMember> { Column("A", 0, 0, 0, 4), Column("B", wide, 0, 0, 4), Column("C", wide, deep, 0, 4), Column("D", 0, deep, 0, 4), Beam("left", new(0, 0, 4), new(0, deep, 4), 1), Beam("right", new(wide, 0, 4), new(wide, deep, 4), 1) };
        m.AddRange(beamsAt.Select(y => Beam($"y{y}", new(0, y, 4), new(wide, y, 4))));
        return Of(m, floors) with { Cases = Cases };
    }

    private static FrameInput Usual(params FrameFloor[] floors) => Bay(7.5, 6, new[] { 0.0, 3, 6 }, floors.Length > 0 ? floors : new[] { Floor(0, 0, 7.5, 6, 4) });
    private static int Member(FrameStructure s, string name) => s.Input.Members.ToList().FindIndex(m => m.Name == name);

    /// <summary>Metres of slab a member holds: the same all along it, or fails.</summary>
    private static double Holds(FrameStructure s, List<Held> share, string name)
    {
        var k = Member(s, name);
        var on = share.Where(p => s.Pieces[p.Piece].Member == k).ToArray();
        if (on.Length == 0) return 0;
        Assert.All(on, p => { Assert.Equal(on[0].Wa, p.Wa, 6); Assert.Equal(on[0].Wa, p.Wb, 6); });
        Assert.Equal(s.PiecesOf[k].Sum(p => s.Pieces[p].Length), on.Sum(p => p.B - p.A), 6);
        return on[0].Wa;
    }

    private static List<Held> Shared(FrameStructure s, int floor, out double unheld) => new Slabs(s).Spread(s.Input.Floors[floor].Loops, out unheld)!;

    // ---------- Slabs ----------

    [Fact]
    public void A_slab_spans_between_the_floor_beams()
    {
        var s = FrameStructure.Build(Usual());
        var share = Shared(s, 0, out var unheld);
        Assert.Equal(1.5, Holds(s, share, "y0"), 6);
        Assert.Equal(3.0, Holds(s, share, "y3"), 6);
        Assert.Equal(1.5, Holds(s, share, "y6"), 6);
        Assert.Equal(0, Holds(s, share, "left"));
        Assert.Equal(0, unheld, 6);
    }

    [Fact]
    public void Without_floor_beams_it_spans_the_short_way()
    {
        var s = FrameStructure.Build(Bay(4, 9, new[] { 0.0, 9 }, Floor(0, 0, 4, 9, 4)));
        var share = Shared(s, 0, out _);
        Assert.Equal(2, Holds(s, share, "left"), 6);
        Assert.Equal(2, Holds(s, share, "right"), 6);
        Assert.Equal(0, Holds(s, share, "y0"));
    }

    [Fact]
    public void When_Revit_says_which_way_it_spans_that_is_the_way()
    {
        var s = FrameStructure.Build(Bay(4, 9, new[] { 0.0, 9 }, Floor(0, 0, 4, 9, 4) with { Span = new(0, 1, 0) }));
        var share = Shared(s, 0, out _);
        Assert.Equal(4.5, Holds(s, share, "y0"), 6);
        Assert.Equal(0, Holds(s, share, "left"));
    }

    [Fact]
    public void A_deck_that_bypasses_closer_beams_needs_review_even_if_it_has_supports()
    {
        var f = FiveStorey();
        FrameStructure WithSpan(Point3 span) => FrameStructure.Build(f with { Floors = f.Floors.Select(p => p with { Span = span }).ToArray() });
        var along = WithSpan(Along);
        Assert.Equal(5, FrameLoading.Of(along).Problems.Count(p => p.Contains("span direction")));
        Assert.Empty(FrameLoading.Of(WithSpan(Across)).Problems);
        Assert.Equal(0, Holds(along, Shared(along, 0, out _), "S2-2-1"));
    }

    [Fact]
    public void What_sticks_out_goes_to_the_edge_beam()
    {
        var s = FrameStructure.Build(Usual(Floor(0, -1, 7.5, 6.15, 4)));
        var share = Shared(s, 0, out var unheld);
        Assert.Equal(2.5, Holds(s, share, "y0"), 6);
        Assert.Equal(1.65, Holds(s, share, "y6"), 6);
        Assert.Equal(0, unheld, 6);
    }

    [Fact]
    public void An_outline_a_little_inside_its_beams_still_rests_on_them()
    {
        var s = FrameStructure.Build(Usual(Floor(0, 0.1, 7.5, 5.9, 4)));
        var share = Shared(s, 0, out var unheld);
        // 2.9 m of slab from 0.1 to 3.0: its middle is 1.55 m from the edge beam, so the middle beam has 1.55/3 of it from each side.
        Assert.Equal(2.9 * 1.45 / 3, Holds(s, share, "y0"), 6);
        Assert.Equal(2 * 2.9 * 1.55 / 3, Holds(s, share, "y3"), 6);
        Assert.Equal(0, unheld, 6);
    }

    public static TheoryData<string, FrameFloor, double> Shapes => new()
    {
        { "with a stair opening", new FrameFloor(1, "f", new[] { new Point3[] { new(0, 0, 4), new(7.5, 0, 4), new(7.5, 6, 4), new(0, 6, 4) }, new Point3[] { new(2, 1, 4), new(5, 1, 4), new(5, 3, 4), new(2, 3, 4) } }, 3.5), 45 - 6 },
        { "with a slanting side", new FrameFloor(1, "f", new[] { new Point3[] { new(0, 0, 4), new(7.5, 0, 4), new(5, 6, 4), new(0, 6, 4) } }, 3.5), 37.5 },
        { "an L", new FrameFloor(1, "f", new[] { new Point3[] { new(0, 0, 4), new(7.5, 0, 4), new(7.5, 3, 4), new(3, 3, 4), new(3, 6, 4), new(0, 6, 4) } }, 3.5), 31.5 },
        { "drawn the other way round", new FrameFloor(1, "f", new[] { new Point3[] { new(0, 6, 4), new(7.5, 6, 4), new(7.5, 0, 4), new(0, 0, 4) } }, 3.5), 45 },
        { "over part of the bay only", new FrameFloor(1, "f", new[] { new Point3[] { new(1, 1, 4), new(6.1, 1, 4), new(6.1, 4, 4), new(1, 4, 4) } }, 3.5), 15.3 },
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void Nothing_of_a_floor_is_lost(string shape, FrameFloor floor, double area)
    {
        var s = FrameStructure.Build(Usual(floor));
        var share = Shared(s, 0, out var unheld);
        Assert.True(Math.Abs(area - unheld - share.Sum(p => p.Area)) < 1e-6, $"{shape}: {share.Sum(p => p.Area)} held and {unheld} not, of {area} m²");
        Assert.Equal(0, unheld, 6);
        Assert.All(share, p => Assert.True(p.Wa >= -1e-9 && p.Wb >= -1e-9 && p.A >= -1e-9 && p.B <= s.Pieces[p.Piece].Length + 1e-9));
    }

    [Fact]
    public void A_floor_turned_in_plan_shares_the_same()
    {
        var input = Usual();
        Point3 Turn(Point3 p) => new(p.X * 0.8 - p.Y * 0.6 + 100, p.X * 0.6 + p.Y * 0.8 - 50, p.Z);
        var s = FrameStructure.Build(input with
        {
            Members = input.Members.Select(m => m with { Start = Turn(m.Start), End = Turn(m.End) }).ToArray(),
            Floors = input.Floors.Select(f => f with { Loops = f.Loops.Select(l => l.Select(Turn).ToArray()).ToArray() }).ToArray(),
        });
        var share = Shared(s, 0, out var unheld);
        Assert.Equal(3.0, Holds(s, share, "y3"), 6);
        Assert.Equal(1.5, Holds(s, share, "y0"), 6);
        Assert.Equal(0, unheld, 6);
    }

    // ---------- Revit's loads ----------

    private static FrameLoad Area(int @case, double fx, double fz, params Point3[] outline) => new(9, @case, LoadKind.Area, new[] { outline }, new Point3[] { new(fx, 0, fz) }, Array.Empty<Point3>());
    private static FrameLoad Line(int @case, Point3 a, Point3 b, Point3 qa, Point3 qb) => new(9, @case, LoadKind.Line, new[] { new[] { a, b } }, new[] { qa, qb }, Array.Empty<Point3>());
    private static FrameLoad Point(int @case, Point3 at, Point3 force, Point3 moment = default) => new(9, @case, LoadKind.Point, new[] { new[] { at } }, new[] { force }, new[] { moment });
    private static readonly Point3[] Bay6 = { new(0, 0, 4), new(7.5, 0, 4), new(7.5, 6, 4), new(0, 6, 4) };

    private static void Whole(Point3 expected, CaseLoads c)
    {
        var all = c.Along.Aggregate(default(Point3), (t, l) => t + l.Total) + c.Points.Aggregate(default(Point3), (t, l) => t + l.Force) + c.Nodes.Aggregate(default(Point3), (t, l) => t + l.Force);
        Assert.True((expected - all).Length < 1e-6, $"{all} instead of {expected}");
        Assert.True((expected - c.Total).Length < 1e-6);
        Assert.Equal(-Math.Min(expected.Z, 0), c.Down.Sum(), 6);
    }

    [Fact]
    public void An_area_load_goes_the_way_of_the_slab()
    {
        var s = FrameStructure.Build(Usual() with { Loads = new[] { Area(1, 0, -2.5, Bay6) } });
        var l = FrameLoading.Of(s);
        Whole(new(0, 0, -112.5), l.Cases[1]);
        Assert.All(l.Cases[1].Along.Where(p => s.Pieces[p.Piece].Member == Member(s, "y3")), p => Assert.Equal(-7.5, p.Qa.Z, 6));
        Assert.True(l.Cases[0].IsEmpty);
        Assert.Empty(l.Problems);
        Assert.Equal(new[] { Member(s, "y0"), Member(s, "y3"), Member(s, "y6") }, l.UnderSlab.Order());
    }

    [Fact]
    public void A_patch_between_two_beams_leans_on_both()
    {
        // 4 m² of 5 kN/m², from 1.5 to 2.5 m on the way from y0 to y3: its middle is two thirds across.
        var s = FrameStructure.Build(Usual() with { Loads = new[] { Area(1, 0, -5, new(1, 1.5, 4), new(5, 1.5, 4), new(5, 2.5, 4), new(1, 2.5, 4)) } });
        var c = FrameLoading.Of(s).Cases[1];
        Whole(new(0, 0, -20), c);
        Assert.Equal(-20.0 / 3, c.Along.Where(p => s.Pieces[p.Piece].Member == Member(s, "y0")).Sum(p => p.Total.Z), 6);
        Assert.Equal(-40.0 / 3, c.Along.Where(p => s.Pieces[p.Piece].Member == Member(s, "y3")).Sum(p => p.Total.Z), 6);
    }

    [Fact]
    public void Two_loads_in_one_case_add_up()
    {
        var l = FrameLoading.Of(FrameStructure.Build(Usual() with { Loads = new[] { Area(1, 0, -2.5, Bay6), Area(1, 0, -1, new(0, 0, 4), new(3, 0, 4), new(3, 6, 4), new(0, 6, 4)) } }));
        Whole(new(0, 0, -112.5 - 18), l.Cases[1]);
    }

    [Fact]
    public void A_line_load_along_beams_stays_on_them_even_where_it_starts_and_ends_between_joints()
    {
        var s = FrameStructure.Build(Usual() with { Loads = new[] { Line(0, new(1, 3, 4), new(6, 3, 4), new(0, 0, -2), new(0, 0, -6)) } });
        var c = FrameLoading.Of(s).Cases[0];
        Whole(new(0, 0, -20), c);
        Assert.All(c.Along, p => Assert.Equal(Member(s, "y3"), s.Pieces[p.Piece].Member));
        Assert.Equal(new Point3(0, 0, -2), c.Along.MinBy(p => s.Nodes[s.Pieces[p.Piece].I].X + p.A).Qa);
        Assert.Empty(c.Points);
    }

    [Fact]
    public void A_line_drawn_from_the_other_end_is_the_same_load()
    {
        var there = FrameLoading.Of(FrameStructure.Build(Usual() with { Loads = new[] { Line(0, new(1, 3, 4), new(6, 3, 4), new(0, 0, -2), new(0, 0, -6)) } })).Cases[0];
        var back = FrameLoading.Of(FrameStructure.Build(Usual() with { Loads = new[] { Line(0, new(6, 3, 4), new(1, 3, 4), new(0, 0, -6), new(0, 0, -2)) } })).Cases[0];
        Assert.Equal(there.Along.OrderBy(p => p.Piece).Select(p => (p.Piece, Math.Round(p.A, 9), Math.Round(p.Qa.Z, 9), Math.Round(p.Qb.Z, 9))), back.Along.OrderBy(p => p.Piece).Select(p => (p.Piece, Math.Round(p.A, 9), Math.Round(p.Qa.Z, 9), Math.Round(p.Qb.Z, 9))));
    }

    [Fact]
    public void A_wall_drawn_across_a_slab_goes_to_the_beams_beside_it()
    {
        var s = FrameStructure.Build(Usual() with { Loads = new[] { Line(0, new(1, 1, 4), new(5, 1, 4), new(0, 0, -3), new(0, 0, -3)) } }); // a third of the way from y0 to y3
        var c = FrameLoading.Of(s).Cases[0];
        Whole(new(0, 0, -12), c);
        Assert.Equal(-8, c.Points.Where(p => s.Pieces[p.Piece].Member == Member(s, "y0")).Sum(p => p.Force.Z), 6);
        Assert.Equal(-4, c.Points.Where(p => s.Pieces[p.Piece].Member == Member(s, "y3")).Sum(p => p.Force.Z), 6);
    }

    [Fact]
    public void A_point_load_goes_to_a_joint_a_beam_or_through_the_slab()
    {
        var s = FrameStructure.Build(Usual() with { Loads = new[] { Point(0, new(0, 0, 4), new(1, 2, -30), new(5, 0, 0)), Point(0, new(1, 3, 4), new(0, 0, -12)), Point(1, new(2, 4, 4), new(0, 0, -9)) } });
        var l = FrameLoading.Of(s);
        Whole(new(1, 2, -42), l.Cases[0]);
        var joint = Assert.Single(l.Cases[0].Nodes, n => n.Moment.Length > 0);
        Assert.Equal(new Point3(0, 0, 4), s.Nodes[joint.Node]);
        Assert.Equal(new Point3(5, 0, 0), joint.Moment);
        var on = Assert.Single(l.Cases[0].Points);
        Assert.Equal(Member(s, "y3"), s.Pieces[on.Piece].Member);
        Assert.Equal(1, s.Nodes[s.Pieces[on.Piece].I].X + on.At, 6);
        Whole(new(0, 0, -9), l.Cases[1]);
        Assert.Equal(-6, l.Cases[1].Points.Where(p => s.Pieces[p.Piece].Member == Member(s, "y3")).Sum(p => p.Force.Z), 6);
        Assert.Empty(l.Problems);
    }

    [Fact]
    public void A_load_that_touches_nothing_is_a_problem_not_a_note()
    {
        var l = FrameLoading.Of(FrameStructure.Build(Usual() with { Loads = new[] { Point(1, new(50, 0, 4), new(0, 0, -30)), Line(1, new(50, 0, 4), new(52, 0, 4), new(0, 0, -5), new(0, 0, -5)), Area(1, 0, -1, new(50, 0, 4), new(52, 0, 4), new(52, 2, 4)) } }));
        Assert.True(l.Cases[1].IsEmpty);
        Assert.Contains(l.Problems, p => p.Contains("LL1") && p.Contains("42 kN") && p.Contains("3 loads"));
    }

    [Fact]
    public void Wind_along_an_edge_goes_into_the_floor_and_does_not_bend_the_edge_beam()
    {
        var s = FrameStructure.Build(Usual() with { Loads = new[] { Line(2, new(0, 0, 4), new(0, 6, 4), new(4, 0, 0), new(4, 0, 0)) } });
        var c = FrameLoading.Of(s).Cases[2];
        Whole(new(24, 0, 0), c);
        Assert.Empty(c.Along); // the slab takes it, joint by joint
        // Without a floor there is no slab to take it: then the beam bends.
        c = FrameLoading.Of(FrameStructure.Build(Usual() with { Floors = Array.Empty<FrameFloor>(), Loads = new[] { Line(2, new(0, 0, 4), new(0, 6, 4), new(4, 0, 0), new(4, 0, 0)) } })).Cases[2];
        Whole(new(24, 0, 0), c);
        Assert.NotEmpty(c.Along);
    }

    /// <summary>A portal frame shed: two frames 6 m apart, 10 m wide, rising from 4 to 6 m at the ridge, with purlins at the eaves, half way and the ridge.</summary>
    private static FrameInput Shed(params FrameLoad[] loads)
    {
        var m = new List<FrameMember>();
        foreach (var y in new[] { 0.0, 6 })
        {
            m.Add(Column($"c0 {y}", 0, y, 0, 4)); m.Add(Column($"c1 {y}", 10, y, 0, 4));
            m.Add(Beam($"r0 {y}", new(0, y, 4), new(5, y, 6), 1, 0)); m.Add(Beam($"r1 {y}", new(5, y, 6), new(10, y, 4), 1, 0));
        }
        foreach (var (x, z) in new[] { (0.0, 4.0), (2.5, 5), (5, 6), (7.5, 5), (10, 4) }) m.Add(Beam($"p{x}", new(x, 0, z), new(x, 6, z)));
        return Of(m, new[] { new FrameFloor(1, "Roof", new[] { new Point3[] { new(0, 0, 4), new(5, 0, 6), new(5, 6, 6), new(0, 6, 4) } }, 0.5) }) with { Cases = Cases, Loads = loads };
    }

    [Fact]
    public void A_sloping_roof_carries_its_weight_and_its_loads_to_the_purlins()
    {
        Point3[] half = { new(0, 0, 4), new(5, 0, 6), new(5, 6, 6), new(0, 6, 4) };
        var slope = Math.Sqrt(29); // metres up the slope
        var s = FrameStructure.Build(Shed(Area(1, 0, -0.6, half), Area(2, 0, -0.6, half) with { Projected = true }));
        var l = FrameLoading.Of(s);
        Whole(new(0, 0, -0.6 * slope * 6), l.Cases[1]);
        Whole(new(0, 0, -0.6 * 5 * 6), l.Cases[2]); // snow falls on the plan
        var purlin = l.Cases[1].Along.Where(p => s.Pieces[p.Piece].Member == Member(s, "p2.5")).ToArray();
        Assert.Equal(-0.6 * slope / 2, purlin[0].Qa.Z, 6);
        Assert.Empty(l.Problems);
        var steel = s.Pieces.Sum(p => p.Length * s.Sections[s.Input.Members[p.Member].Section].Area * 7850 * 9.81 / 1000);
        Assert.Equal(-steel - 0.5 * slope * 6, l.Own.Total.Z, 6);
    }

    [Fact]
    public void Wind_on_a_wall_goes_to_the_columns_and_beams_in_it()
    {
        var c = FrameLoading.Of(FrameStructure.Build(Shed(Area(2, 0.8, 0, new(0, 0, 0), new(0, 6, 0), new(0, 6, 4), new(0, 0, 4))))).Cases[2];
        Whole(new(0.8 * 24, 0, 0), c);
    }

    [Fact]
    public void Only_an_unsupported_floor_at_ground_level_can_be_treated_as_a_ground_slab()
    {
        var ground = FrameLoading.Of(FrameStructure.Build(Usual(Floor(0, 0, 7.5, 6, 4), Floor(20, 0, 25, 6, 0))));
        Assert.Contains(ground.Notes, n => n.Contains("30 m²"));
        Assert.Empty(ground.Problems);
        var raised = FrameLoading.Of(FrameStructure.Build(Usual(Floor(20, 0, 25, 6, 4))));
        Assert.Contains(raised.Problems, n => n.Contains("30 m²"));
        var part = FrameLoading.Of(FrameStructure.Build(Usual(Floor(0, 0, 9, 6, 4)))); // 1.5 m of it hangs in the air beyond the beams' ends
        Assert.Contains(part.Problems, n => n.Contains("9 m²"));
    }

    [Fact]
    public void Moments_spread_along_a_line_are_a_problem()
    {
        var turned = Line(1, new(1, 3, 4), new(6, 3, 4), new(0, 0, -2), new(0, 0, -2)) with { Moment = new Point3[] { new(0, 1, 0), new(0, 1, 0) } };
        Assert.Contains(FrameLoading.Of(FrameStructure.Build(Usual() with { Loads = new[] { turned } })).Problems, p => p.Contains("moment"));
    }
}

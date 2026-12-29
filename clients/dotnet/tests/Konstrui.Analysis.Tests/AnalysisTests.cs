using Konstrui.Scene;
using static Konstrui.Analysis.Tests.Buildings;

namespace Konstrui.Analysis.Tests;

/// <summary>
/// The whole analysis against an independent solver (a separate Python script that shares no code with this
/// or with the engine), and against sums on paper.
/// </summary>
public class AnalysisTests
{
    private static Task<FrameResults> Run(FrameInput input, CancellationToken cancel = default) => FrameAnalysis.RunAsync(input, TestEngine.Path!, null, cancel);
    private static FrameInput Loaded(FrameInput input) => UsualLoadsTests.With(input, UsualLoads.For(FrameStructure.Build(input), new()));
    private static MemberResult Of(FrameResults r, string name) => r.Members.Single(m => r.NameOf(m) == name);
    private static void Near(double expected, double actual, double part = 0.001) => Assert.InRange(actual, expected - Math.Abs(expected) * part, expected + Math.Abs(expected) * part);

    [EngineFact]
    public async Task The_five_storey_building_matches_the_independent_solver()
    {
        var r = await Run(Loaded(FiveStorey() with { Cases = UsualLoadsTests.Template }));
        Assert.True(r.Complete, string.Join("; ", r.Problems));
        Assert.Equal(275, r.Checked);
        Assert.Equal(0, r.Failing);

        Near(0.0056888, r.Sway.Single(s => s.Case == "WIND1").Move);
        Near(0.0112290, r.Sway.Single(s => s.Case == "WIND2").Move);
        Near(28.650, r.SwayFactor!.Value);
        var sways = r.Shapes.Where(s => s.Kind == ShapeKind.Mode).Select(s => s.Period).ToArray();
        Near(0.9965, sways[0], 0.002); Near(0.9247, sways[1], 0.002); Near(0.5886, sways[2], 0.005); // with dead and 0.3 of the floors' live load, and none of the roof's
        Near(0.0140399, r.Sag(Array.FindIndex(r.Structure.Input.Members.ToArray(), m => m.Name == "S3-2-4"), c => c.Nature == LoadNature.Live));
        Near(214.845, r.Feet.Up); // 1.0 dead + 1.5 wind, with what the frame's own sideways movement adds

        // Hardest worked: forces from the independent solver, resistances from the printed tables' numbers.
        Assert.Contains("363 kNm", Of(r, "P5-2A").Forces);
        Assert.Contains("225 kNm", Of(r, "S3-2-4").Forces);
        Assert.Contains("120 kN", Of(r, "S3-2-4").Forces);
        Near(224.823 / 317.9, Of(r, "S3-2-4").Use!.Value, 0.002);
        // 657.5 kN at the top and 2.9 of its own weight more at the foot, and 3.8 kNm in the middle from that weight.
        Near(0.7323, Of(r, "BY1-1").Use!.Value, 0.002);
        Assert.Contains("660 kN", Of(r, "BY1-1").Forces);
        Assert.Contains("moment 4 kNm", Of(r, "BY1-1").Forces);
        Assert.Contains("2,321 kN", Of(r, "C-B4-1").Forces); // 2,315.7 at its top, and 5.6 of its own weight by the foot
        Assert.InRange(r.Hardest!.Use!.Value, 0.77, 0.80);
        Assert.Contains("275", r.Headline);
        Assert.Contains("79%", r.Headline);
    }

    [EngineFact]
    public async Task Revits_own_combinations_are_the_ones_used()
    {
        var input = Loaded(FiveStorey() with { Cases = UsualLoadsTests.Template });
        var mine = new FrameCombination(77, "Client's combination", LimitState.Ultimate, new CasePart[] { new(0, 1.4), new(1, 1.6), new(4, 1.6) });
        var r = await Run(input with { Combinations = new[] { mine } });
        Assert.True(r.CombinationsFromRevit);
        Assert.False(r.Complete);
        Assert.Contains(r.Problems, p => p.Contains("WIND1"));
        Assert.StartsWith("Client's combination", r.Hardest!.Combination);
        // 1.4 and 1.6 instead of 1.25 and 1.5 on a floor beam: own and dead 13.694 kN/m, live 9.9 kN/m.
        Near((1.4 * 13.694 + 1.6 * 9.9) * 7.5 * 7.5 / 8 / 317.9, Of(r, "S3-2-4").Use!.Value, 0.003);
        r = await Run(input with { Combinations = Array.Empty<FrameCombination>() });
        Assert.False(r.CombinationsFromRevit);
        Assert.Contains(r.Notes, n => n.Contains("no load combinations"));
    }

    [EngineFact]
    public async Task A_model_without_loads_is_analysed_under_its_own_weight_and_says_so()
    {
        var r = await Run(FiveStorey() with { Cases = UsualLoadsTests.Template });
        Assert.False(r.Complete);
        Assert.Contains("no loads", r.Headline);
        Assert.DoesNotContain("imposed", r.Runs[0].Name); // Revit says live
        Assert.DoesNotContain("pass", r.Headline); // nobody should take this for an answer about the building
        Assert.InRange(r.Hardest!.Use!.Value, 0.05, 0.5);
    }

    [EngineFact]
    public async Task What_could_not_be_used_keeps_the_frame_from_passing()
    {
        var input = Loaded(FiveStorey() with { Cases = UsualLoadsTests.Template });
        var astray = new FrameLoad(9, 1, LoadKind.Point, new[] { new Point3[] { new(60, 60, 0) } }, new Point3[] { new(0, 0, -100) }, new Point3[1]);
        var r = await Run(input with { Loads = input.Loads.Append(astray).ToArray() });
        Assert.False(r.Complete);
        Assert.Equal(0, r.Failing);
        Assert.StartsWith("Design is not complete", r.Headline);
        Assert.DoesNotContain("pass", r.Headline);
    }

    /// <summary>One bay: columns fixed at the foot, main beams along y, and floor beams along x that rest on them.</summary>
    private static FrameInput Bay(params FrameLoad[] loads) => Buildings.Of(new[]
    {
        Column("A", 0, 0, 0, 4), Column("B", 8, 0, 0, 4), Column("C", 8, 6, 0, 4), Column("D", 0, 6, 0, 4), Beam("left", new(0, 0, 4), new(0, 6, 4), 1), Beam("right", new(8, 0, 4), new(8, 6, 4), 1),
        Beam("front", new(0, 0, 4), new(8, 0, 4)), Beam("back", new(0, 6, 4), new(8, 6, 4)), Beam("middle", new(0, 3, 4), new(8, 3, 4)),
    }, supports: new[] { (0, 0), (8, 0), (8, 6), (0, 6) }.Select(p => new FrameSupport(new(p.Item1, p.Item2, 0), Directions.All))) with
    {
        Cases = UsualLoadsTests.Template, Loads = loads, Combinations = new[] { new FrameCombination(1, "Live only", LimitState.Ultimate, new CasePart[] { new(1, 1) }) },
    };

    [EngineFact]
    public async Task Loads_that_start_and_end_anywhere_on_a_beam_bend_it_as_on_paper()
    {
        // 10 kN/m from 2 to 5 m and 40 kN at 2 m (which is a joint of the cut-up beam) and 24 kN at 3.1 m (which is not), on 8 m.
        Point3 At(double x) => new(x, 3, 4);
        var none = new Point3[1];
        var r = await Run(Bay(
            new(1, 1, LoadKind.Line, new[] { new[] { At(2), At(5) } }, new Point3[] { new(0, 0, -10), new(0, 0, -10) }, Array.Empty<Point3>()),
            new(2, 1, LoadKind.Point, new[] { new[] { At(2) } }, new Point3[] { new(0, 0, -40) }, none), new(3, 1, LoadKind.Point, new[] { new[] { At(3.1) } }, new Point3[] { new(0, 0, -24) }, none)));
        // At the middle of the beam (a joint): the left support has 30·4.5/8 + 40·6/8 + 24·4.9/8 = 61.575 kN, and own weight 0.4998 kN/m.
        var left = 30 * 4.5 / 8 + 40 * 6.0 / 8 + 24 * 4.9 / 8;
        var middle = left * 4 - 10 * 2 * 1 - 40 * 2 - 24 * 0.9 + 0.4998 * 64 / 8;
        var m = r.Structure.PiecesOf[8];
        var got = r.MomentAt("Live only", m[2]);
        Near(middle, Math.Abs(got), 0.0005);
    }

    /// <summary>
    /// A column fixed at foot and head (a storey, so the engine gets it in one piece) with a load on its length.
    /// The moment in its middle must be what cutting it there would show: q L²/24 for a load all along it.
    /// </summary>
    [EngineFact]
    public async Task A_load_on_a_columns_length_bends_it_in_the_middle_too()
    {
        foreach (var (way, big) in new[] { (Across, "moment"), (Along, "side moment") }) // along its web, and across
            foreach (var sign in new[] { 1, -1 })
            {
                var stiff = new FrameSection("Beam of great stiffness", SectionShape.Bar, 2, 1, 0, 0, 0);
                var input = Buildings.Of(new[]
                {
                    Column("A", 0, 0, 0, 4), Column("B", 8, 0, 0, 4), Column("C", 8, 6, 0, 4), Column("D", 0, 6, 0, 4),
                    Beam("left", new(0, 0, 4), new(0, 6, 4), 0, 0), Beam("right", new(8, 0, 4), new(8, 6, 4), 0, 0), Beam("front", new(0, 0, 4), new(8, 0, 4), 0, 0), Beam("back", new(0, 6, 4), new(8, 6, 4), 0, 0),
                }, new[] { Floor(0, 0, 8, 6, 4, 0) }, new[] { (0, 0), (8, 0), (8, 6), (0, 6) }.Select(p => new FrameSupport(new(p.Item1, p.Item2, 0), Directions.All)));
                input = input with
                {
                    Sections = input.Sections.Select((x, i) => i == 0 ? stiff : x).ToArray(), Cases = UsualLoadsTests.Template,
                    Combinations = new[] { new FrameCombination(1, "Push", LimitState.Ultimate, new CasePart[] { new(1, 1) }) },
                    // Pushed the same way on two columns and back on the other two, so the floor stays where it is.
                    Loads = new[] { (0, 0, 1), (8, 6, 1), (8, 0, -1), (0, 6, -1) }.Select((c, i) => new FrameLoad(i, 1, LoadKind.Line, new[] { new Point3[] { new(c.Item1, c.Item2, 0), new(c.Item1, c.Item2, 4) } },
                        new[] { sign * c.Item3 * 12 * way, sign * c.Item3 * 12 * way }, Array.Empty<Point3>())).ToArray(),
                };
                var r = await Run(input);
                var (y, z) = r.MiddleOf("Push", r.Structure.PiecesOf[0].Single());
                var (middle, other) = big == "moment" ? (y, z) : (z, y);
                Assert.InRange(Math.Abs(middle), 12 * 16 / 24.0 * 0.97, 12 * 16 / 24.0 * 1.06); // the head gives a little
                Assert.InRange(Math.Abs(other), 0, 0.4);
            }
    }

    [EngineFact]
    public async Task A_frame_nothing_holds_sideways_is_called_a_mechanism()
    {
        // Pinned feet, pinned beams, no bracing.
        var input = Of2(new[] { Column("A", 0, 0, 0, 4), Column("B", 6, 0, 0, 4), Beam("b", new(0, 0, 4), new(6, 0, 4)) });
        var ex = await Assert.ThrowsAsync<FrameProblemException>(() => Run(input));
        Assert.Contains("bracing", ex.Message);
    }

    private static FrameInput Of2(IEnumerable<FrameMember> m) => Buildings.Of(m) with { Cases = UsualLoadsTests.Template };

    [EngineFact]
    public async Task A_portal_frame_without_floors_is_analysed_too()
    {
        var m = new List<FrameMember>();
        foreach (var y in new[] { 0.0, 6 })
        {
            m.Add(Column($"c0 {y}", 0, y, 0, 5, 1) with { Web = Along }); m.Add(Column($"c1 {y}", 15, y, 0, 5, 1) with { Web = Along });
            m.Add(Beam($"r0 {y}", new(0, y, 5), new(7.5, y, 6.5), 1, 0)); m.Add(Beam($"r1 {y}", new(7.5, y, 6.5), new(15, y, 5), 1, 0));
        }
        foreach (var (x, z) in new[] { (0.0, 5.0), (7.5, 6.5), (15, 5) }) m.Add(Beam($"p{x}", new(x, 0, z), new(x, 6, z)));
        foreach (var x in new[] { 0.0, 15 }) m.Add(Diagonal($"d{x}", new(x, 0, 0), new(x, 6, 5)));
        var r = await Run(Loaded(Of2(m)));
        Assert.Empty(r.Problems);
        Assert.True(r.Sway.Single(s => s.Case == "WIND1").Move > r.Sway.Single(s => s.Case == "WIND2").Move); // it sways across, and is braced along
        Assert.Equal(r.Members.Count, r.Checked);
    }

    [EngineFact]
    public async Task Concrete_and_unknown_shapes_carry_load_but_are_not_called_checked()
    {
        var input = Loaded(FiveStorey() with { Cases = UsualLoadsTests.Template });
        FrameSection Solid(double h, double b) => new($"{h * 1000} x {b * 1000}", SectionShape.Bar, h, b, 0, 0, 0);
        var r = await Run(input with { Materials = new[] { Concrete }, Sections = new[] { Solid(0.5, 0.3), Solid(0.6, 0.4), Solid(0.5, 0.5), Solid(0.45, 0.45), Solid(0.3, 0.3) } });
        Assert.Equal(0, r.Checked);
        Assert.False(r.Complete);
        Assert.All(r.Members, m => Assert.Contains("steel", m.NotChecked));
    }

    private static readonly FrameMaterial Concrete = new("Concrete C30", false, 33_000, 0.2, 2500, 0);

    [EngineFact]
    public async Task A_frame_that_gives_way_is_said_soon()
    {
        // Slender steel shapes with the stiffness of concrete: the columns buckle under the floors.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<FrameProblemException>(() => Run(Loaded(FiveStorey() with { Cases = UsualLoadsTests.Template, Materials = new[] { Concrete } })));
        Assert.Contains("gives way", ex.Message);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 60); // not the many minutes that trying to the end would take
    }

    [EngineFact]
    public async Task It_stops_when_told()
    {
        using var stop = new CancellationTokenSource(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(Loaded(FiveStorey() with { Cases = UsualLoadsTests.Template }), stop.Token));
    }

    [Fact]
    public async Task An_engine_that_is_not_there_is_said()
    {
        var ex = await Assert.ThrowsAsync<FrameProblemException>(() => FrameAnalysis.RunAsync(FiveStorey(), Path.Combine(Path.GetTempPath(), "no-such-engine.exe")));
        Assert.Contains("engine was not found", ex.Message);
    }
}

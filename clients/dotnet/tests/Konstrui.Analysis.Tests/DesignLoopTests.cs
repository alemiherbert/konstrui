using Konstrui.Scene;
using static Konstrui.Analysis.Tests.Buildings;

namespace Konstrui.Analysis.Tests;

/// <summary>What the engineer sets, sees of each check, and tries: settings, checks with their clauses, every combination, reactions, storey drift and other sections.</summary>
public class DesignLoopTests
{
    private static FrameInput Loaded(FrameInput f) => UsualLoadsTests.With(f, UsualLoads.For(FrameStructure.Build(f), new()));
    private static readonly FrameInput Building = Loaded(FiveStorey() with { Cases = UsualLoadsTests.Template });
    private static readonly Lazy<Task<FrameResults>> Usual = new(() => FrameAnalysis.RunAsync(Building, TestEngine.Path!));
    private static Task<FrameResults> Run(FrameInput f, AnalysisSettings? s = null) => FrameAnalysis.RunAsync(s == null ? f : f with { Settings = s }, TestEngine.Path!);
    private static int At(string name) => Array.FindIndex(Building.Members.ToArray(), m => m.Name == name);
    private static void Near(double expected, double actual, double part = 0.001) => Assert.InRange(actual, expected - Math.Abs(expected) * part - 1e-9, expected + Math.Abs(expected) * part + 1e-9);
    private static float[] Col(float[] rows, int c) => Enumerable.Range(0, rows.Length / ForcesUnder.Numbers).Select(i => rows[i * ForcesUnder.Numbers + c]).ToArray();

    // ---------- Settings ----------

    /// <summary>A post fixed at its foot with 400 kN on it and 10 kN across, 6 m high.</summary>
    private static FrameInput Post() => Of(new[] { Column("post", 0, 0, 0, 6) }, supports: new[] { new FrameSupport(new(0, 0, 0), Directions.All) }) with
    {
        Cases = new[] { new FrameCase(1, "DL1", LoadNature.Dead) }, Loads = new[] { new FrameLoad(1, 0, LoadKind.Point, new[] { new[] { new Point3(0, 0, 6) } }, new[] { new Point3(0, 10, -400) }, Array.Empty<Point3>()) },
        Combinations = new[] { new FrameCombination(1, "All", LimitState.Ultimate, new CasePart[] { new(0, 1) }) },
    };

    [EngineFact]
    public async Task First_order_theory_and_the_sway_imperfection_do_as_the_sums_on_paper()
    {
        double Foot(FrameResults r) => r.Governing(0)!.My.Max(Math.Abs);
        var first = Foot(await Run(Post(), new() { SecondOrder = false }));
        Near(6 * (10 + 400 / 200.0), first, 0.01);                                              // H h, and V/200 more H
        Near(6 * (10 + 400 / 400.0), Foot(await Run(Post(), new() { SecondOrder = false, Imperfection = 400 })), 0.01);
        var i = SectionValues.Of(Lower)!.Iy;
        var critical = Math.PI * Math.PI * 210e6 * i / (4 * 6 * 6);
        var u = Math.PI / 2 * Math.Sqrt(400 / critical);
        Near(first * Math.Tan(u) / u, Foot(await Run(Post())), 0.01);                            // the exact answer for a post that leans and bows
    }

    [EngineFact]
    public async Task Each_setting_does_what_it_says()
    {
        var usual = await Usual.Value;
        var changed = await Run(Building, new() { Modes = 5, LiveInMass = 1, LiveDeflection = 720, TotalDeflection = 200, SlabRestrains = false });
        double[] Periods(FrameResults r) => r.Shapes.Where(s => s.Kind == ShapeKind.Mode).Select(s => s.Period).ToArray();
        Assert.Equal((3, 5), (Periods(usual).Length, Periods(changed).Length));
        Assert.True(Periods(changed)[0] > 1.1 * Periods(usual)[0]);
        CheckReport Row(FrameResults r, string check) => r.Members[At("S3-2-4")].Checks.Single(c => c.Name == check);
        Near(2 * Row(usual, "Live load deflection").Part, Row(changed, "Live load deflection").Part, 0.02);
        Assert.DoesNotContain(usual.Members[At("S3-2-4")].Checks, c => c.Name is "Total deflection" or "Lateral torsional buckling");
        var (down, length) = changed.Members[At("S3-2-4")].Sags!.Value;
        Near(down / (length / 200), Row(changed, "Total deflection").Part);
        Assert.True(Row(changed, "Lateral torsional buckling").Part > 1); // 7.5 m of 356x171x51 with nothing to hold it
    }

    /// <summary>Only the outer faces are braced: without the floors to tie them on, the lines between have nothing to hold them. The engine would try for minutes; it is known at once.</summary>
    [EngineFact]
    public async Task Without_rigid_floors_the_lines_without_bracing_give_way_and_that_is_said_at_once()
    {
        var loose = new AnalysisSettings { RigidFloors = false };
        Assert.Empty(FrameStructure.Build(Building with { Settings = loose }).Floors);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<FrameProblemException>(() => Run(Building, loose));
        Assert.Contains("gives way", ex.Message);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"it took {clock.Elapsed.TotalSeconds:0} s");
        // First order knows nothing of giving way: there is an answer, which is not said to pass.
        var first = await Run(Building, loose with { SecondOrder = false });
        Assert.Contains(first.Problems, p => p.Contains("gives way"));
        Assert.NotEqual(ReportState.Passes, FrameReports.Of(first, 0).State);
    }

    [Fact]
    public void Ends_join_within_the_tolerance_that_is_set()
    {
        var f = Of(new[] { Column("a", 0, 0, 0, 3), Column("b", 6, 0, 0, 3), Beam("beam", new(0.04, 0, 3), new(6, 0, 3)) });
        Assert.Contains(FrameStructure.Build(f).Pieces, p => (FrameStructure.Build(f).Nodes[p.I] - new Point3(0.04, 0, 3)).Length < 1e-9);
        var joined = FrameStructure.Build(f with { Settings = new() { JoinWithin = 0.05 } });
        Assert.DoesNotContain(joined.Nodes, n => (n - new Point3(0.04, 0, 3)).Length < 1e-9);
    }

    [Fact]
    public void Settings_travel_with_the_frame_and_nonsense_does_not()
    {
        var set = new AnalysisSettings { JoinWithin = 0.05, RigidFloors = false, SecondOrder = false, Imperfection = 300, Iterations = 50, Tolerance = 1e-4, Modes = 6, LiveInMass = 0.8, LiveDeflection = 500, TotalDeflection = 250, DriftLimit = 500, SlabRestrains = false };
        FrameInput Back(FrameInput f) { var s = new MemoryStream(); ViewerWire.WriteFrame(s, f); s.Position = 0; return ViewerWire.ReadFrame(s); }
        Assert.Equal(set, Back(Building with { Settings = set }).Settings);
        Assert.Equal(new AnalysisSettings(), Back(Building).Settings);
        Assert.Throws<InvalidDataException>(() => Back(Building with { Settings = set with { Modes = 100_000 } }));
        // How results look is no part of what is analysed: changing it leaves them as good as they were.
        Assert.Equal(new AnalysisSettings(), Back(Building with { Settings = new() { Warning = 0.8, RunAfterChange = true } }).Settings);
    }

    // ---------- Checks ----------

    [EngineFact]
    public async Task Every_check_of_a_member_is_told_with_its_clause_demand_and_capacity()
    {
        var r = await Usual.Value;
        foreach (var m in r.Members)
        {
            Assert.NotEmpty(m.Checks);
            Near(m.Use!.Value, m.Checks.Max(c => c.Part), 1e-6);
            Assert.Equal(m.Checks.Count, m.Checks.Select(c => c.Name).Distinct().Count());
            Assert.All(m.Checks, c => Assert.True(c.Clause.Length > 0 && c.Combination.Length > 0));
            Assert.All(m.Checks.Where(c => c.Unit.Length > 0), c => Near(c.Demand / c.Capacity, c.Part, 1e-6));
        }
        var beam = r.Members[At("S3-2-4")].Checks.ToDictionary(c => c.Name);
        Near(224.823, beam["Bending"].Demand, 0.002);
        Near(317.9, beam["Bending"].Capacity, 0.002); // the printed tables'
        Assert.Equal("6.2.5", beam["Bending"].Clause);
        Assert.Equal(7500 / 360.0, beam["Live load deflection"].Capacity, 0.01);
        var column = r.Members[At("C-B4-1")].Checks.ToDictionary(c => c.Name);
        Near(2321, column["Compression"].Demand, 0.001);
        Assert.True(column["Flexural buckling"].Capacity < column["Compression"].Capacity);
        Assert.Contains("6.3.3", column["Axial and bending, buckling"].Clause);
    }

    // ---------- Under every load ----------

    [EngineFact]
    public async Task There_are_forces_under_every_combination_and_every_case()
    {
        var p = FrameReports.Of(await Usual.Value, 0);
        Assert.Equal(UnderKind.Governing, p.Forces[0].Kind);
        Assert.Equal(UnderKind.Envelope, p.Forces[1].Kind);
        var kinds = p.Forces.GroupBy(f => f.Kind).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal((await Usual.Value).Combinations.Count(c => c.State == LimitState.Ultimate), kinds[UnderKind.Ultimate]);
        Assert.Equal((await Usual.Value).Combinations.Count(c => c.State == LimitState.Serviceability), kinds[UnderKind.Serviceability]);
        Assert.Equal(5, kinds[UnderKind.Case]);
        // Nothing under any strength combination is outside the envelope, and something reaches it.
        var most = p.Forces[1];
        foreach (var m in new[] { At("C-B4-1"), At("S3-2-4"), At("BY1-1") })
            foreach (var c in new[] { 1, 3, 5 })
            {
                var edge = Col(most.Along[m], c).Max(Math.Abs);
                var each = p.Forces.Where(f => f.Kind == UnderKind.Ultimate).Select(f => (double)Col(f.Along[m], c).Max(Math.Abs)).ToArray();
                Assert.All(each, x => Assert.True(x <= edge * 1.0001 + 1e-3));
            }
        Near(2321, Col(most.Along[At("C-B4-1")], 1).Max(Math.Abs), 0.001);
        // A serviceability combination is the sum of its cases.
        var r = await Usual.Value;
        var sls = r.Combinations.First(c => c.State == LimitState.Serviceability);
        var mine = Col(p.Forces.First(f => f.Kind == UnderKind.Serviceability).Along[At("S3-2-4")], 5).Max();
        var sum = sls.Parts.Sum(x => x.Factor * Col(p.Forces.Single(f => f.Kind == UnderKind.Case && f.Name == r.Structure.Input.Cases[x.Case].Name).Along[At("S3-2-4")], 5).Max());
        Near(sum, mine, 0.001);
    }

    [EngineFact]
    public async Task Reactions_hold_what_acts_under_every_load()
    {
        var r = await Usual.Value;
        var p = FrameReports.Of(r, 0);
        Assert.Equal(20, p.Supports.Count);
        Assert.Contains(p.Supports, s => s.Name == "C-B4-1");
        Assert.All(p.Forces, f => Assert.Equal(6 * 20, f.Reactions.Length));
        Point3 Sum(ForcesUnder f) => Enumerable.Range(0, 20).Aggregate(default(Point3), (t, i) => t + new Point3(f.Reactions[6 * i], f.Reactions[6 * i + 1], f.Reactions[6 * i + 2]));
        foreach (var c in r.Loading.Cases.Where(c => !c.IsEmpty && c.Case.Name != "DL1")) Assert.True((Sum(p.Forces.Single(f => f.Kind == UnderKind.Case && f.Name == c.Case.Name)) + c.Total).Length < 0.5);
        var sls = r.Combinations.First(c => c.State == LimitState.Serviceability);
        var acting = sls.Parts.Aggregate(r.Loading.Own.Total, (t, x) => t + x.Factor * r.Loading.Cases[x.Case].Total);
        Assert.True((Sum(p.Forces.First(f => f.Kind == UnderKind.Serviceability)) + acting).Length < 1);
        // The most and the least any combination asks of a foot.
        Near(r.Feet.Down, p.Supports.Max(s => s.Most));
        Near(-r.Feet.Up, p.Supports.Min(s => s.Least));
    }

    [EngineFact]
    public async Task Storey_drift_is_how_far_a_column_leans_between_two_floors()
    {
        var r = await Usual.Value;
        var p = FrameReports.Of(r, 0);
        Assert.Equal(Levels, p.Storeys.Select(s => Math.Round(s, 3)));
        var wind = p.Forces.Single(f => f.Name == "WIND2");
        // The same from the diagram along a column: its movement at 4.2 m, over 4.2 m, in the first storey.
        var lower = Enumerable.Range(0, 20).Max(i => { var a = wind.Along[Building.Members.Select((m, k) => (m, k)).Where(x => x.m.Name.StartsWith("C-") && x.m.Name.EndsWith("-1")).ElementAt(i).k]; var at = Col(a, 0); var row = Array.FindIndex(at, x => Math.Abs(x - 4.2) < 1e-3); return Math.Sqrt(Math.Pow(Col(a, 8)[row], 2) + Math.Pow(Col(a, 9)[row], 2)); });
        Assert.Equal(10, wind.Drift.Length);
        Near(lower, wind.Drift[0], 0.001);
        Assert.Equal(4.2, wind.Drift[1], 1e-4);
        Near(0.0112290, Enumerable.Range(0, 5).Sum(i => wind.Drift[2 * i]), 0.05); // they add up to the top's, near enough
        Assert.Contains(p.Facts, f => f.Contains("Storey drift"));
        Assert.Equal(ReportState.Passes, p.State);
        var strict = await Run(Building, new() { DriftLimit = 5000 });
        Assert.True(strict.WorstDrift!.Value.Part > 1);
        Assert.Equal(ReportState.Fails, FrameReports.Of(strict, 0).State);
        Assert.Contains("drift", strict.Headline);
    }

    // ---------- Another section ----------

    /// <summary>Simple beams don't care what the others are, so the estimate has to be what a new analysis says. Columns come near.</summary>
    [EngineFact]
    public async Task The_estimate_for_another_section_is_what_a_new_analysis_finds()
    {
        var p = FrameReports.Of(await Usual.Value, 0);
        var lighter = new FrameSection("356x171x45UB", SectionShape.I, 0.3514, 0.1711, 0.007, 0.0097, 0.0102);
        var heavier = new FrameSection("254x254x132UC", SectionShape.I, 0.2763, 0.2613, 0.0153, 0.0253, 0.0127);
        var (beam, column) = (At("S3-2-4"), At("C-B4-1"));
        var next = Building with { Sections = Building.Sections.Append(lighter).Append(heavier).ToArray(), Members = Building.Members.Select((m, i) => i == beam ? m with { Section = 5 } : i == column ? m with { Section = 6 } : m).ToArray() };
        var now = await Run(next);
        var tried = SectionTrial.Of(p.Members[beam], Secondary, lighter, S355)!.Value;
        Near(now.Members[beam].Use!.Value, tried.Part, 0.01);
        Assert.True(tried.Part > p.Members[beam].Use);
        Near(now.Members[column].Use!.Value, SectionTrial.Of(p.Members[column], Lower, heavier, S355)!.Value.Part, 0.03);
        Near(p.Members[column].Use, SectionTrial.Of(p.Members[column], Lower, Lower, S355)!.Value.Part, 1e-6); // the section it has
        Assert.Null(SectionTrial.Of(p.Members[beam], Secondary, new("?", SectionShape.Other, 0, 0, 0, 0, 0), S355));
        Assert.Null(SectionTrial.Of(new(double.NaN, "", "", "", "not steel"), Secondary, lighter, S355));
    }

    [EngineFact]
    public async Task All_of_it_comes_back_from_the_wire()
    {
        var p = FrameReports.Of(await Usual.Value, 0);
        var s = new MemoryStream();
        ViewerWire.WriteReport(s, p);
        s.Position = 0;
        var back = ViewerWire.ReadReport(s);
        Assert.Equal(s.Length, s.Position);
        Assert.Equal(p.Members.SelectMany(m => m.Checks), back.Members.SelectMany(m => m.Checks));
        Assert.Equal(p.Supports, back.Supports);
        Assert.Equal(p.Storeys, back.Storeys);
        Assert.Equal(p.Engine, back.Engine);
        Assert.Equal(p.Forces.Select(f => f.Kind), back.Forces.Select(f => f.Kind));
        Assert.Equal(p.Forces.SelectMany(f => f.Reactions.Concat(f.Drift)), back.Forces.SelectMany(f => f.Reactions.Concat(f.Drift)));
        Assert.Throws<EndOfStreamException>(() => ViewerWire.ReadReport(new MemoryStream(s.ToArray()[..(int)(s.Length / 2)])));
    }
}

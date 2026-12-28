using Konstrui.Scene;
using static Konstrui.Analysis.Tests.Buildings;

namespace Konstrui.Analysis.Tests;

/// <summary>What Konstrui offers to draw in Revit when a model has no loads: enough to analyse it, and nothing the user has drawn already.</summary>
public class UsualLoadsTests
{
    /// <summary>The load cases Revit's own template starts with.</summary>
    internal static readonly FrameCase[] Template =
    {
        new(1, "DL1", LoadNature.Dead), new(2, "LL1", LoadNature.Live), new(3, "WIND1", LoadNature.Wind), new(4, "SNOW1", LoadNature.Snow), new(5, "LR1", LoadNature.RoofLive),
        new(6, "ACC1", LoadNature.Accidental), new(7, "TEMP1", LoadNature.Temperature), new(8, "SEIS1", LoadNature.Seismic),
    };

    internal static FrameInput With(FrameInput input, FrameLoadings l) => input with { Cases = l.Cases, Loads = input.Loads.Concat(l.Loads).ToArray(), Combinations = input.Combinations.Concat(l.Combinations).ToArray() };
    private static CaseLoads Case(FrameLoading l, string name) => l.Cases.Single(c => c.Case.Name == name);

    [Fact]
    public void The_five_storey_building_gets_the_loads_it_should()
    {
        var input = FiveStorey() with { Cases = Template };
        var made = UsualLoads.For(FrameStructure.Build(input), new());
        var loading = FrameLoading.Of(FrameStructure.Build(With(input, made)));
        // Totals from an independent script, not from this code.
        Assert.Equal(-14486.834, loading.Own.Total.Z + Case(loading, "DL1").Total.Z, 2);
        Assert.Equal(-7938.0, Case(loading, "LL1").Total.Z + Case(loading, "LR1").Total.Z, 6);
        Assert.Equal(-1.5 * 540, Case(loading, "LR1").Total.Z, 6); // the roof only
        Assert.Equal(356.4, Case(loading, "WIND1").Total.X, 6);
        Assert.Equal(594.0, Case(loading, "WIND2").Total.Y, 6);
        Assert.Equal((0, 0), (Math.Round(Case(loading, "WIND1").Total.Y, 9), Math.Round(Case(loading, "WIND2").Total.X, 9)));
        Assert.Empty(loading.Problems);
        Assert.Equal(new FrameCase(0, "WIND2", LoadNature.Wind), made.Cases[^1]); // the only case Revit's template lacks
        Assert.Equal(Template, made.Cases.Take(8));
        Assert.All(made.Loads, l => { Assert.Equal(0, l.Element); Assert.NotEqual(0, l.Host); }); // each hangs on a member or panel, so it follows it in Revit
    }

    [Fact]
    public void Walls_stand_on_outer_edges_only_even_when_the_floor_is_in_panels()
    {
        double Walls(FrameInput i) => UsualLoads.For(FrameStructure.Build(i), new(0, 0, 0, 1, 0)).Loads.Sum(l => (l.Where[0][1] - l.Where[0][0]).Length);
        Assert.Equal(4 * 96, Walls(FiveStorey()), 6); // four floors of 96 m round; none on the roof
        Assert.Equal(4 * 96, Walls(FiveStorey() with { Floors = Levels.SelectMany(z => new[] { Floor(0, 0, 15, 18, z), Floor(15, 0, 30, 18, z) }).ToArray() }), 6);
    }

    [Fact]
    public void Wind_pushes_on_the_side_it_comes_from()
    {
        var made = UsualLoads.For(FrameStructure.Build(FiveStorey() with { Cases = Template }), new(0, 0, 0, 0, 1.2));
        var alongX = made.Loads.Where(l => l.Force[0].X > 0).ToArray();
        Assert.Equal(5 * 3, alongX.Length); // three main beams on each floor's edge
        Assert.All(alongX, l => Assert.All(l.Where[0], p => Assert.Equal(0, p.X)));
        Assert.Equal(1.2 * 3.9, alongX.Where(l => l.Where[0][0].Z == 4.2).Select(l => l.Force[0].X).Distinct().Single(), 9);
    }

    [Fact]
    public void What_is_drawn_already_is_left_alone()
    {
        var input = FiveStorey() with { Cases = Template, Loads = new[] { new FrameLoad(50, 1, LoadKind.Area, new[] { FiveStorey().Floors[0].Loops[0] }, new Point3[] { new(0, 0, -5) }, Array.Empty<Point3>()) } };
        var made = UsualLoads.For(FrameStructure.Build(input), new());
        Assert.DoesNotContain(made.Loads, l => made.Cases[l.Case].Nature == LoadNature.Live);
        Assert.Contains(made.Loads, l => made.Cases[l.Case].Nature == LoadNature.Dead);
        Assert.Equal(new[] { "dead loads", "roof loads", "wind", "load combinations" }, UsualLoads.Describe(made));
        var combined = input with { Combinations = new[] { new FrameCombination(60, "Mine", LimitState.Ultimate, new CasePart[] { new(0, 1.35), new(1, 1.5) }) } };
        Assert.Empty(UsualLoads.For(FrameStructure.Build(combined), new()).Combinations);
        Assert.Empty(UsualLoads.Describe(UsualLoads.For(FrameStructure.Build(With(input, made)), new()))); // and once drawn, nothing is missing
    }

    [Fact]
    public void A_file_without_load_cases_gets_them()
    {
        var made = UsualLoads.For(FrameStructure.Build(FiveStorey()), new());
        Assert.Equal(new[] { "DL1", "LL1", "LR1", "WIND1", "WIND2" }, made.Cases.Select(c => c.Name));
    }

    [Fact]
    public void A_frame_without_floors_gets_wind_on_its_columns()
    {
        var input = Of(new[] { Column("A", 0, 0, 0, 6), Column("B", 20, 0, 0, 6), Beam("left", new(0, 0, 6), new(10, 0, 8), 1, 0), Beam("right", new(10, 0, 8), new(20, 0, 6), 1, 0) });
        var made = UsualLoads.For(FrameStructure.Build(input), new());
        var loading = FrameLoading.Of(FrameStructure.Build(With(input, made)));
        Assert.Equal(1.2 * 20 * (3 + 2), Case(loading, "WIND2").Total.Y, 6); // half the columns' height, and the roof above them
        Assert.All(made.Loads, l => Assert.Equal(LoadKind.Point, l.Kind));
        Assert.Empty(loading.Problems);
    }

    // ---------- Combinations ----------

    private static string Words(FrameCombination c, IReadOnlyList<FrameCase> cases) => string.Join(" ", c.Parts.Select(p => FormattableString.Invariant($"{p.Factor:+0.##;-0.##}{cases[p.Case].Name}")));

    [Fact]
    public void Dead_and_imposed_combine_by_6_10a_and_b()
    {
        var all = Combinations.Eurocode(Template, i => i is 0 or 1);
        Assert.Equal(new[] { "+1.35DL1 +1.05LL1", "+1.25DL1 +1.5LL1" }, all.Where(c => c.State == LimitState.Ultimate).Select(c => Words(c, Template)));
        Assert.Equal(new[] { "+1DL1 +1LL1" }, all.Where(c => c.State == LimitState.Serviceability).Select(c => Words(c, Template)));
    }

    [Fact]
    public void Wind_blows_from_both_sides_leads_follows_and_lifts()
    {
        var all = Combinations.Eurocode(Template, i => i is 0 or 1 or 2 or 4);
        var words = all.Where(c => c.State == LimitState.Ultimate).Select(c => Words(c, Template)).ToArray();
        Assert.Equal(new[]
        {
            "+1.35DL1 +1.05LL1 +1.05LR1", "+1.25DL1 +1.5LL1 +1.5LR1",
            "+1.25DL1 +1.5LL1 +1.5LR1 +0.75WIND1", "+1.25DL1 +1.5LL1 +1.5LR1 -0.75WIND1", "+1.25DL1 +1.05LL1 +1.05LR1 +1.5WIND1", "+1.25DL1 +1.05LL1 +1.05LR1 -1.5WIND1", "+1DL1 +1.5WIND1", "+1DL1 -1.5WIND1",
        }, words);
        Assert.Equal(all.Count, all.Select(c => c.Name).Distinct().Count()); // Revit wants each name once
        Assert.All(all, c => Assert.DoesNotContain(c.Name, ch => "\\:{}[]|;<>?`~".Contains(ch))); // and without these
    }

    [Fact]
    public void Snow_leads_once_and_follows_otherwise()
    {
        var words = Combinations.Eurocode(Template, i => i is 0 or 1 or 3).Where(c => c.State == LimitState.Ultimate).Select(c => Words(c, Template)).ToArray();
        Assert.Equal(new[] { "+1.35DL1 +1.05LL1 +0.75SNOW1", "+1.25DL1 +1.5LL1 +0.75SNOW1", "+1.25DL1 +1.05LL1 +1.5SNOW1" }, words);
    }

    [Fact]
    public void Two_dead_cases_go_together_and_others_are_not_combined()
    {
        var cases = Template.Append(new(9, "DL2", LoadNature.Dead)).ToArray();
        var all = Combinations.Eurocode(cases, _ => true);
        Assert.All(all, c => Assert.Equal(c.Parts.Single(p => p.Case == 0).Factor, c.Parts.Single(p => p.Case == 8).Factor));
        Assert.All(all, c => Assert.DoesNotContain(c.Parts, p => p.Case is 5 or 6 or 7)); // accidents, heat and earthquakes need the engineer
    }
}

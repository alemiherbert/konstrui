using Konstrui.Scene;
using static Konstrui.Analysis.Tests.Buildings;

namespace Konstrui.Analysis.Tests;

/// <summary>What goes back to Revit.</summary>
public class ReportTests
{
    private static FrameInput Loaded() { var bare = FiveStorey() with { Cases = UsualLoadsTests.Template }; return UsualLoadsTests.With(bare, UsualLoads.For(FrameStructure.Build(bare), new())); }
    private static float[] Column(float[] rows, int c) => Enumerable.Range(0, rows.Length / ForcesUnder.Numbers).Select(i => rows[i * ForcesUnder.Numbers + c]).ToArray();

    [EngineFact]
    public async Task A_report_has_every_member_and_every_load_case_with_loads()
    {
        var r = await FrameAnalysis.RunAsync(Loaded(), TestEngine.Path!);
        var p = FrameReports.Of(r, 2.5);
        Assert.Equal(r.Headline, p.Headline);
        Assert.Equal(ReportState.Passes, p.State);
        Assert.Equal(2.5, p.Seconds);
        Assert.Equal(275, p.Members.Count);
        Assert.All(p.Forces, f => Assert.Equal(275, f.Along.Count));
        Assert.Contains("self-weight", p.Acts);
        Assert.Contains(p.Facts, f => f.Contains("Critical load factor"));
        Assert.Empty(p.Lacks);
        var hardest = p.Members.MaxBy(m => m.Use)!;
        Assert.Equal(r.Hardest!.Use!.Value, hardest.Use);
        Assert.True(hardest.Checked);

        // Revit adds load cases up by itself, and knows nothing of the frame's own weight: the first dead case brings it.
        Assert.Equal(new[] { "DL1", "LL1", "LR1", "WIND1", "WIND2" }, p.Forces.Where(f => f.Kind == UnderKind.Case).Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "DL1" }, p.Forces.Where(f => f.WithOwnWeight).Select(f => f.Name));
        var column = Array.FindIndex(r.Structure.Input.Members.ToArray(), m => m.Name == "C-B4-1");
        var dead = r.Structure.Input.Cases.Single(c => c.Name == "DL1");
        var foot = Column(p.Forces.Single(f => f.Name == "DL1").Along[column], 1)[0];
        Assert.Equal(r.Along(column, dead)!.N[0] + r.Along(column, r.Loading.Own.Case)!.N[0], foot, 0.01);

        // And the forces each member was checked with, second-order effects and all.
        var worst = p.Forces[0];
        Assert.Equal(-2321, Column(worst.Along[column], 1).Min(), 1.0);
        Assert.Equal(FrameReports.Governing, worst.Name);
    }

    /// <summary>The check on sag is for live loads, as the UK rules have it. How far a beam sags in all is for the engineer to judge, who has to be told.</summary>
    [EngineFact]
    public async Task It_tells_how_far_the_floor_sags_in_all()
    {
        var r = await FrameAnalysis.RunAsync(Loaded(), TestEngine.Path!);
        var most = r.Members.Where(m => m.Sags != null).MaxBy(m => m.Sags!.Value.Down / m.Sags!.Value.Length)!;
        var (down, length) = most.Sags!.Value;
        Assert.Equal(7.5, length, 0.001);

        // The same from the diagram along the beam, measured from the line between its ends.
        var cases = r.Structure.Input.Cases.Where(c => c.Nature is LoadNature.Dead or LoadNature.Live or LoadNature.RoofLive).Append(r.Loading.Own.Case).ToArray();
        var d = r.Along(most.Member, cases)!;
        Assert.Equal(d.At.Select((x, i) => d.Uz[0] + (d.Uz[^1] - d.Uz[0]) * x / d.At[^1] - d.Uz[i]).Max(), down, 0.0002);

        var live = r.Along(most.Member, cases.Where(c => c.Nature is LoadNature.Live or LoadNature.RoofLive).ToArray())!;
        Assert.True(down > 1.5 * live.At.Select((x, i) => live.Uz[0] + (live.Uz[^1] - live.Uz[0]) * x / live.At[^1] - live.Uz[i]).Max());
        Assert.Contains(FormattableString.Invariant($"Largest total deflection: {r.NameOf(most)}, {down * 1000:0} mm in 7.5 m (L / {length / down:0}), under dead and live load without factors. Only the live part is checked."), FrameReports.Facts(r));
        Assert.All(r.Members.Where(m => r.Structure.Roles[m.Member] != MemberRole.Beam), m => Assert.Null(m.Sags));
    }

    [EngineFact]
    public async Task A_frame_that_fails_or_is_not_whole_says_so()
    {
        var weak = Loaded();
        weak = weak with { Sections = weak.Sections.Select(s => s == Primary ? Secondary : s).ToArray() };
        Assert.Equal(ReportState.Fails, FrameReports.Of(await FrameAnalysis.RunAsync(weak, TestEngine.Path!), 0).State);
        var bare = await FrameAnalysis.RunAsync(FiveStorey(), TestEngine.Path!);
        var p = FrameReports.Of(bare, 0);
        Assert.Equal(ReportState.Incomplete, p.State);
        Assert.Contains("live loads", string.Join(" ", p.Lacks));
        // No dead case to go with: the own weight stands by itself, under no load case of Revit's.
        Assert.Contains(p.Forces, f => f.Element == 0 && f.WithOwnWeight && f.Name == "Own weight");
        Assert.All(p.Members, m => Assert.False(double.IsInfinity(m.Use)));
    }

    [EngineFact]
    public async Task Members_that_were_not_checked_or_left_out_keep_their_place()
    {
        var f = Loaded();
        var alone = f.Members.Append(Beam("Loose", new(100, 0, 3), new(106, 0, 3))).ToArray();
        var p = FrameReports.Of(await FrameAnalysis.RunAsync(f with { Members = alone }, TestEngine.Path!), 0);
        Assert.Equal(276, p.Members.Count);
        Assert.False(p.Members[^1].Checked);
        Assert.Contains("not joined", p.Members[^1].NotChecked);
        Assert.All(p.Forces, x => Assert.Empty(x.Along[^1]));
        var s = new MemoryStream();
        ViewerWire.WriteReport(s, p);
        s.Position = 0;
        var back = ViewerWire.ReadReport(s);
        Assert.Equal(s.Length, s.Position);
        Assert.Equal(p.Headline, back.Headline);
        Assert.Equal(p.Members.Select(m => (m.Check, m.Use)), back.Members.Select(m => (m.Check, m.Use)));
        Assert.Equal(p.Facts.Concat(p.Problems).Concat(p.Notes).Concat(p.Lacks), back.Facts.Concat(back.Problems).Concat(back.Notes).Concat(back.Lacks));
        for (var i = 0; i < p.Forces.Count; i++) Assert.Equal(p.Forces[i].Along.SelectMany(a => a), back.Forces[i].Along.SelectMany(a => a));
    }
}

using Konstrui.Analysis.Tests;
using Konstrui.Revit.Window;
using Konstrui.Scene;

namespace Konstrui.Viewer.Tests;

/// <summary>Member Detail and Analysis Settings, without Revit.</summary>
public class MemberPaneTests
{
    private static readonly FrameInput Building = Buildings.FiveStorey();
    private static readonly SectionChoice[] Choices = { new(11, "254x254x73 UC", 73.1, 1.2, "Flexural buckling"), new(12, "254x254x107 UC", 107.1, 0.95, "Axial and bending, buckling"), new(13, "254x254x132 UC", 132, 0.74, "Axial and bending, buckling"), new(14, "PFC", 30, null, "") };

    private static void With(Action<MemberPane, AnalysisState, List<string>> test) => AnalysisPaneTests.OnScreenThread((_, state, done) =>
    {
        var pane = new MemberPane();
        var asked = new List<string>();
        pane.SectionsAsked += m => asked.Add($"sections of {m}");
        pane.ApplyAsked += (m, type, all) => asked.Add($"apply {type} to {m}{(all ? " and all like it" : "")}");
        pane.Follow(state);
        state.Analyse(Building);
        done(AnalysisPaneTests.Report(i => i == 3 ? double.NaN : 0.95), "");
        test(pane, state, asked);
    });

    [Fact]
    public void It_shows_the_member_its_forces_and_every_check() => With((pane, _, asked) =>
    {
        Assert.Contains(Building.Members[0].Name, pane.Title); // the critical one, to begin with
        Assert.Contains("Column", pane.Title);
        Assert.Contains("7.8 m", pane.Title);
        Assert.Equal(new[] { ("Bending", "95 / 100 kNm", "0.95", "6.2.5"), ("Shear", "20 / 100 kN", "0.20", "6.2.6") }, pane.Checks);
        Assert.Equal(new[] { "sections of 0" }, asked);
        pane.Show(100, 2);
        Assert.Equal(new[] { "150 kNm", "1.5 kN", "-150 kN" }, pane.Peaks);
        pane.Point(0.5); // along it: all three at one place
        Assert.Equal(new[] { "150 kNm at 1.0 m", "0 kN at 1.0 m", "-150 kN at 1.0 m" }, pane.Values);
        pane.Point(0.25);
        Assert.StartsWith("75 kNm", pane.Values[0]);
        pane.Under(5);
        Assert.Equal("100 kNm", pane.Peaks[0]);
        pane.Show(3, 0);
        Assert.Contains("not steel", pane.Title);
        Assert.Empty(pane.Checks);
    });

    /// <summary>A beam bends, and hardly anything else: a sum that is all bending, and bending sideways of nothing, would only fill the table.</summary>
    [Fact]
    public void Checks_that_tell_nothing_new_are_left_out() => AnalysisPaneTests.OnScreenThread((_, state, done) =>
    {
        CheckReport Row(string name, string unit, double part) => new(name, "6.2", 100 * part, unit.Length > 0 ? 100 : 0, unit, part, "ULS 1", default);
        var report = AnalysisPaneTests.Report(_ => 0.4);
        var members = report.Members.ToArray();
        members[0] = members[0] with { Use = 0.96, Checks = new[] { Row("Axial and bending", "", 0.96), Row("Bending", "kNm", 0.955), Row("Shear", "kN", 0.26), Row("Minor-axis bending", "kNm", 0.001) } };
        members[1] = members[1] with { Use = 0.9, Checks = new[] { Row("Axial and bending, buckling", "", 0.9), Row("Flexural buckling", "kN", 0.7) } };
        var pane = new MemberPane();
        pane.Follow(state);
        state.Analyse(Building);
        done(report with { Members = members }, "");
        Assert.Equal(new[] { "Bending", "Shear" }, pane.Checks.Select(c => c.Name));
        pane.Show(1, 0);
        Assert.Equal(new[] { "Axial and bending, buckling", "Flexural buckling" }, pane.Checks.Select(c => c.Name));
    });

    [Fact]
    public void Another_section_is_tried_and_applied_to_one_or_to_all_like_it() => With((pane, state, asked) =>
    {
        pane.Offer(0, 12, Choices);
        Assert.False(pane.CanApply); // it is the section it has
        Assert.Equal(new[] { "254x254x73 UC", "254x254x107 UC", "254x254x132 UC", "PFC" }, pane.Sections.Select(s => s.Name));
        pane.Try(13);
        Assert.True(pane.CanApply);
        Assert.Contains("74%", pane.Trial);
        Assert.Contains("+24.9 kg/m", pane.Trial);
        Assert.Contains("estimate", pane.Trial, StringComparison.OrdinalIgnoreCase);
        pane.Click("Apply to Model");
        pane.Click("Apply to All 20");
        Assert.Equal(new[] { "apply 13 to 0", "apply 13 to 0 and all like it" }, asked.Skip(1));
        pane.Try(14);
        Assert.Contains("can't be checked", pane.Trial);
        pane.Try(12);
        Assert.False(pane.CanApply);
        // Out of date: the forces are not this frame's any more, so nothing is estimated from them.
        pane.Try(13);
        state.FileMayHaveChanged();
        Assert.False(pane.CanApply);
        // An answer that comes late, about another member, is not shown.
        state.FileIs(Building);
        pane.Show(1, 0);
        pane.Offer(0, 12, Choices);
        Assert.Empty(pane.Sections);
    });

    [Fact]
    public void A_new_analysis_keeps_the_member_and_no_file_shows_none() => With((pane, state, _) =>
    {
        pane.Show(5, 0);
        state.Fail("no");
        Assert.Contains("Pick a member", pane.Title);
        pane.Follow(null);
        Assert.Contains("Pick a member", pane.Title);
    });

    // ---------- Settings ----------

    [Fact]
    public void Settings_are_shown_changed_and_put_back() => AnalysisPaneTests.OnScreenThread((_, _, _) =>
    {
        var w = new SettingsWindow(new() { Modes = 6 }, false);
        Assert.Equal(new[] { "General", "Second-order effects", "Dynamic analysis", "Design checks" }, w.Pages);
        Assert.Equal("6", w.Value("Number of modes"));
        Assert.Equal("20", w.Value("Joint merge tolerance"));
        Assert.Equal(new AnalysisSettings { Modes = 6 }, w.Result);
        w.Set("Joint merge tolerance", "50");
        w.Set("Analysis theory", "First order (linear)");
        w.Set("Rigid floor diaphragms", "False");
        w.Set("Total deflection limit, L /", "250");
        w.Set("Warning level", "85");
        w.Set("Results after model change", "Run again automatically");
        w.Set("Convergence tolerance", 0.0001.ToString());
        Assert.Equal(new AnalysisSettings { Modes = 6, JoinWithin = 0.05, SecondOrder = false, RigidFloors = false, TotalDeflection = 250, Warning = 0.85, RunAfterChange = true, Tolerance = 1e-4 }, w.Result);
        foreach (var bad in new[] { "", "many", "0", "100000", "-3", "2.5" })
        {
            w.Set("Number of modes", bad);
            Assert.Null(w.Result); // OK can't be pressed
        }
        w.Reset();
        Assert.Equal(new AnalysisSettings(), w.Result);
    });

    [Fact]
    public void Settings_are_kept_as_text_that_an_older_or_newer_Konstrui_can_read()
    {
        var set = new AnalysisSettings { Modes = 6, SecondOrder = false, Warning = 0.85, RunAfterChange = true, Tolerance = 1e-4 };
        Assert.Equal(set, AnalysisSettings.Read(set.Write()));
        Assert.Equal(new AnalysisSettings { Modes = 4 }, AnalysisSettings.Read("{\"Modes\":4,\"FromTheFuture\":[1,2]}"));
        foreach (var broken in new[] { "", "nonsense", "[]", "{\"Modes\":-4}", "{\"Modes\":\"x\"}", "null" }) Assert.Equal(new AnalysisSettings(), AnalysisSettings.Read(broken));
    }
}

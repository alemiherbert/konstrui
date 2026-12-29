using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Konstrui.Analysis.Tests;
using Konstrui.Display;
using Konstrui.Revit.Window;
using Konstrui.Scene;

namespace Konstrui.Viewer.Tests;

/// <summary>The pane beside Revit's Properties, without Revit.</summary>
public class AnalysisPaneTests
{
    private static readonly FrameInput Building = Buildings.FiveStorey();

    internal static FrameReport Report(Func<int, double> use, ReportState state = ReportState.Passes, params string[] lacks) => new("The headline.", state, 2.04, "Applied loads: self-weight 14,674 kN.", new[] { "First natural period 1.15 s." }, Array.Empty<string>(), new[] { "A note." }, lacks,
        Building.Members.Select((_, i) => use(i) is var u && double.IsNaN(u) ? new MemberReport(double.NaN, "", "", "", "not steel") : new MemberReport(use(i), "Bending", "moment 226 kNm, shear 121 kN", "ULS 1 live", "")
            { Checks = new[] { new CheckReport("Bending", "6.2.5", 100 * use(i), 100, "kNm", use(i), "ULS 1 live", new(0, 0, 50, 100, 0, 0, 0, 7.5, 0)), new CheckReport("Shear", "6.2.6", 20, 100, "kN", 0.2, "ULS 1 live", default) } }).ToArray(),
        new[] { Under("Governing combination", UnderKind.Governing, 1.5), Under("ULS envelope", UnderKind.Envelope, 1.6), Under("ULS 1 live", UnderKind.Ultimate, 1.5), Under("SLS 1 live", UnderKind.Serviceability, 1.1), Under("SLS 2 wind", UnderKind.Serviceability, 0.9, 0.009), Under("DL1", UnderKind.Case, 1), Under("WIND1", UnderKind.Case, 0.1, 0.006) })
    {
        Engine = "Stabileo", Storeys = new[] { 4.2, 7.8 }, Supports = new[] { new SupportReport(new(0, 0, 0), "C-A1-1", 900, -40), new SupportReport(new(7.5, 0, 0), "C-A2-1", 1500, 300) },
    };

    /// <summary>Member i has a moment of i times the factor in its middle, and -i times it along it.</summary>
    private static ForcesUnder Under(string name, UnderKind kind, double by, double drift = 0.001) => new(kind == UnderKind.Case ? 7 : 0, name, name == "DL1",
        Building.Members.Select((_, i) => new[] { 0.0, 1, 2 }.SelectMany(x => new[] { (float)x, (float)(-i * by), 0, (float)(by * (1 - x)), 0, x == 1 ? (float)(i * by) : 0, 0, 0, 0, x == 1 ? -0.01f : 0 }).ToArray()).ToArray())
    { Kind = kind, Reactions = new[] { 5f, 0, (float)(600 * by), 0, 0, 0, -5, 0, (float)(1000 * by), 0, 0, 0 }, Drift = kind is UnderKind.Governing or UnderKind.Envelope ? Array.Empty<float>() : new[] { (float)drift, 4.2f, (float)drift / 2, 3.6f } };

    /// <summary>Runs on a thread that can have windows, and lets what it throws through.</summary>
    internal static void OnScreenThread(Action<AnalysisPane, AnalysisState, Action<FrameReport?, string>> test)
    {
        Exception? wrong = null;
        var t = new Thread(() =>
        {
            try
            {
                Action<FrameReport?, string>? done = null;
                var state = new AnalysisState((_, _, d) => { done = d; return () => { }; });
                var pane = new AnalysisPane();
                pane.Follow(state);
                test(pane, state, (r, why) => done!(r, why));
            }
            catch (Exception ex) { wrong = ex; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (wrong != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(wrong).Throw();
    }

    /// <summary>Hundreds of small numbers hide the drawing and make Revit slow. They are there for who asks.</summary>
    [Fact]
    public void Drawings_come_without_numbers_until_they_are_asked_for() => OnScreenThread((pane, state, done) =>
    {
        var asked = new List<(Shown, bool)>();
        pane.ShowAsked += (what, _) => asked.Add((what, pane.Numbers));
        state.Analyse(Building);
        done(Report(_ => 0.4), "");
        Assert.False(pane.Numbers);
        pane.Click("Value labels"); // nothing is on show: there is nothing to draw again
        pane.Click("Value labels");
        Assert.Empty(asked);
        pane.Click("Bending moment");
        pane.Click("Value labels");
        pane.Click("Value labels");
        Assert.Equal(new[] { (Shown.Bending, false), (Shown.Bending, true), (Shown.Bending, false) }, asked);
    });

    /// <summary>Keeping results is itself a change to the file, which is looked at at once: "Results stored" has to outlive that.</summary>
    [Fact]
    public void What_it_tells_stays_until_something_happens() => OnScreenThread((pane, state, done) =>
    {
        state.Analyse(Building);
        done(Report(_ => 0.4), "");
        pane.Say("Results stored.", false);
        state.FileIs(Building);
        Assert.Equal("Results stored.", pane.Message);
        state.FileMayHaveChanged();
        Assert.Equal("", pane.Message);
    });

    [Fact]
    public void The_hardest_worked_members_come_first_and_the_unchecked_last() => OnScreenThread((pane, state, done) =>
    {
        Assert.StartsWith("Press Run Analysis", pane.Said.Verdict);
        state.Analyse(Building);
        Assert.Equal("Stop", pane.Said.Button);
        done(Report(i => i == 7 ? 1.004 : i == 9 ? 0.95 : i == 3 ? double.NaN : 0.4), "");
        Assert.Equal("The headline.", pane.Said.Verdict);
        Assert.StartsWith("Up to date", pane.Said.Under);
        Assert.Equal(275, pane.Rows.Count);
        Assert.Equal((7, "101%"), (pane.Rows[0].Member, pane.Rows[0].Use)); // just over reads as over
        Assert.Equal((9, "95%"), (pane.Rows[1].Member, pane.Rows[1].Use));
        Assert.Equal((3, "\u2013"), (pane.Rows[^1].Member, pane.Rows[^1].Use));
        Assert.True(pane.CanKeep);
        Assert.False(pane.OffersLoads);
    });

    [Fact]
    public void Picking_a_member_tells_its_check_and_tells_Revit_but_not_the_other_way_round() => OnScreenThread((pane, state, done) =>
    {
        state.Analyse(Building);
        done(Report(i => i == 7 ? 0.9 : 0.4), "");
        var picked = new List<int>();
        pane.Picked += picked.Add;
        pane.Choose(0);
        Assert.Equal(new[] { 7 }, picked);
        Assert.Contains(Building.Members[7].Name, pane.Said.Check);
        Assert.Contains("90%, bending", pane.Said.Check);
        Assert.Contains("ULS 1 live", pane.Said.Check);
        pane.Pick(12); // selected in Revit
        Assert.Contains(Building.Members[12].Name, pane.Said.Check);
        pane.Pick(-1);
        Assert.Single(picked);
    });

    [Fact]
    public void The_buttons_ask_for_what_they_say() => OnScreenThread((pane, state, done) =>
    {
        var asked = new List<string>();
        var shown = new List<(Shown, int)>();
        double[]? loads = null;
        pane.Asked += asked.Add;
        pane.ShowAsked += (w, l) => shown.Add((w, l));
        pane.LoadsAsked += a => loads = a;
        pane.Click("Run Analysis");
        state.Analyse(Building);
        pane.Click("Stop");
        done(Report(_ => 0.4, ReportState.Incomplete, "live loads", "wind"), "");
        Assert.True(pane.OffersLoads);
        pane.Click("Add to Revit");
        Assert.Equal(new[] { 0.9, 3.3, 1.5, 3.6, 1.2 }, loads);
        pane.Click("Store Results");
        pane.Click("Bending moment");
        pane.Under(2);          // what is on show follows the load
        pane.Click("Axial force");
        pane.Click("Axial force");    // pressed again: off
        Assert.Equal(new[] { "analyse", "stop", "keep", "clear" }, asked);
        Assert.Equal(new[] { (Shown.Bending, 0), (Shown.Bending, 2), (Shown.Axial, 2) }, shown);
    });

    [Fact]
    public void Old_results_are_marked_and_cannot_be_kept() => OnScreenThread((pane, state, done) =>
    {
        state.Analyse(Building);
        done(Report(_ => 0.4), "");
        state.FileMayHaveChanged();
        Assert.StartsWith("Out of date", pane.Said.Under);
        Assert.False(pane.CanKeep);
        Assert.Equal("Run Analysis", pane.Said.Button);
        state.FileIs(Building);
        Assert.StartsWith("Up to date", pane.Said.Under);
        Assert.True(pane.CanKeep);
        state.Fail("The frame can move freely.");
        Assert.Equal("The frame can move freely.", pane.Said.Verdict);
        Assert.Empty(pane.Rows);
        pane.Follow(null);
        Assert.StartsWith("Open a Revit model", pane.Said.Verdict);
    });

    [Fact]
    public void The_lights_say_what_still_holds() => OnScreenThread((pane, state, done) =>
    {
        Assert.Equal("----", pane.Lights);
        state.Analyse(Building);
        Assert.Equal("--w-", pane.Lights);
        done(Report(_ => 0.4), "");
        Assert.Equal("gggg", pane.Lights);
        state.FileMayHaveChanged();
        Assert.Equal("ggb-", pane.Lights); // whether the design holds is not known any more
        state.FileIs(Building);
        Assert.Equal("gggg", pane.Lights);
        state.Analyse(Building);
        done(Report(_ => 1.2, ReportState.Fails) with { Problems = new[] { "A support has springs." }, Lacks = new[] { "wind" } }, "");
        Assert.Equal("wwgb", pane.Lights);
        state.Fail("There are no analytical members.");
        Assert.Equal("--b-", pane.Lights);
    });

    [Fact]
    public void The_arrows_step_through_every_load_and_the_rest_follows() => OnScreenThread((pane, state, done) =>
    {
        var chosen = new List<int>();
        pane.LoadChosen += chosen.Add;
        state.Analyse(Building);
        done(Report(_ => 0.4), "");
        chosen.Clear();
        pane.Click("\u25B6");
        pane.Click("\u25B6");
        pane.Click("\u25C0");
        Assert.Equal(new[] { 1, 2, 1 }, chosen);
        pane.Click("\u25C0");
        pane.Click("\u25C0"); // round to the last one
        Assert.Equal(6, chosen[^1]);
        Assert.Equal(new[] { "Combined", "Combined", "ULS", "SLS", "SLS", "Load cases", "Load cases" }, pane.LoadGroups);
        // Another analysis of the same file: the same load stays chosen.
        state.Analyse(Building);
        done(Report(_ => 0.5), "");
        Assert.Equal(6, pane.Load);
    });

    /// <summary>Deflection and drift are for serviceability: from a strength combination they go to one that suits.</summary>
    [Fact]
    public void Deflection_and_drift_come_under_loads_that_suit_them() => OnScreenThread((pane, state, done) =>
    {
        var shown = new List<(Shown, int)>();
        pane.ShowAsked += (w, l) => shown.Add((w, l));
        state.Analyse(Building);
        done(Report(_ => 0.4), "");
        pane.Click("Deflection");
        pane.Click("Storey drift"); // the combination that drifts most
        pane.Click("Bending moment"); // forces are for strength again
        Assert.Equal(new[] { (Shown.Deflection, 3), (Shown.Drift, 4), (Shown.Bending, 0) }, shown);
        pane.Under(6);
        pane.Click("Deflection"); // a case the user chose is kept
        Assert.Equal((Shown.Deflection, 6), shown[^1]);
    });

    [Fact]
    public void The_list_follows_what_is_on_show() => OnScreenThread((pane, state, done) =>
    {
        state.Analyse(Building);
        done(Report(i => i == 7 ? 0.95 : 0.4), "");
        Assert.Equal("Design", pane.Tab);
        Assert.Equal((7, "95%"), (pane.Rows[0].Member, pane.Rows[0].Use));
        pane.Click("Bending moment");
        Assert.Equal("Results", pane.Tab);
        Assert.Equal((274, "411 kNm"), (pane.Rows[0].Member, pane.Rows[0].Use));
        pane.Click("Axial force");
        Assert.Equal((274, "-411 kN"), (pane.Rows[0].Member, pane.Rows[0].Use));
        pane.Click("Reactions");
        Assert.Equal(new[] { ("C-A2-1", "1,500 kN"), ("C-A1-1", "900 kN") }, pane.Rows.Select(r => (r.Name, r.Use)));
        Assert.Equal("uplift 40 kN", pane.Rows[1].Section); // it can be lifted: whoever designs the base has to know
        pane.Under(5);
        Assert.Equal("1,000 kN", pane.Rows[0].Use);
        pane.Under(0);
        pane.Click("Storey drift");
        Assert.Equal(new[] { "h / 467", "h / 800" }, pane.Rows.Select(r => r.Use));
        pane.Click("Design");
        Assert.Equal("95%", pane.Rows[0].Use);
    });

    [Fact]
    public void Design_can_be_looked_at_one_kind_of_member_at_a_time() => OnScreenThread((pane, state, done) =>
    {
        var shown = 0;
        pane.ShowAsked += (_, _) => shown++;
        state.Analyse(Building);
        done(Report(i => i == 7 ? 0.95 : i == 8 ? 1.1 : 0.4), "");
        Assert.Null(pane.Only);
        var columns = Building.Members.Count(m => m.Role == MemberRole.Column);
        Assert.Equal(new[] { ("All members", 275), ("Utilisation over 90%", 2), ("Beams", 215), ("Columns", columns), ("Braces", 20) }, pane.Filters.Select(f => (f.Name, f.Count)));
        pane.Filter("Columns");
        Assert.Equal(columns, pane.Rows.Count);
        Assert.Equal(columns, pane.Only!.Count);
        Assert.Equal(0, shown); // nothing is on show
        pane.Click("Utilisation");
        pane.Filter("Utilisation over 90%");
        Assert.Equal(2, shown);
        Assert.Equal(new[] { 8, 7 }, pane.Rows.Select(r => r.Member));
        pane.Filter("Utilisation over 90%"); // again: all of them
        Assert.Null(pane.Only);
    });

    [Fact]
    public void Status_and_sections_are_ways_to_look_at_the_design() => OnScreenThread((pane, state, done) =>
    {
        var shown = new List<Shown>();
        pane.ShowAsked += (w, _) => shown.Add(w);
        state.Analyse(Building);
        done(Report(i => i == 7 ? 0.95 : 0.4), "");
        pane.Click("Bending moment");
        pane.Click("Design");
        pane.Click("Design status");
        pane.Filter("Columns");
        pane.Click("Section sizes");
        Assert.Equal(new[] { Shown.Bending, Shown.Status, Shown.Status, Shown.Sections }, shown);
        Assert.Equal("Design", pane.Tab);
        Assert.EndsWith("%", pane.Rows[0].Use);
    });

    [Fact]
    public void Animate_moves_what_can_move() => OnScreenThread((pane, state, done) =>
    {
        var shown = new List<(Shown, int, bool)>();
        pane.ShowAsked += (w, l) => shown.Add((w, l, pane.Animate));
        state.Analyse(Building);
        done(Report(_ => 0.4), "");
        pane.Click("Animate"); // nothing is on show: the deflected shape is what one wants to see
        pane.Click("Storey drift");
        pane.Click("Animate");
        Assert.Equal(new[] { (Shown.Deflection, 3, true), (Shown.Drift, 4, true), (Shown.Drift, 4, false) }, shown);
        pane.Click("Printable"); // paper stands still
        pane.Click("Animate");
        Assert.False(pane.Printable);
        Assert.True(pane.Animate);
        pane.Click("Printable");
        Assert.False(pane.Animate);
        Assert.True(pane.Printable);
    });

    [Fact]
    public void The_legend_says_what_the_colours_are_while_something_is_on_show() => OnScreenThread((pane, state, done) =>
    {
        state.Analyse(Building);
        done(Report(_ => 0.4), "");
        Assert.Empty(pane.LegendWords);
        pane.Click("Deflection");
        pane.Explain(new LegendItem[] { new(new(1, 2, 3), "0"), new(new(4, 5, 6), "20 mm") }, "Magnified 17 times");
        Assert.Equal(new[] { "0", "20 mm", "Magnified 17 times" }, pane.LegendWords);
        pane.Click("Deflection");
        Assert.Empty(pane.LegendWords);
    });

    [Fact]
    public void The_scale_is_drawn_when_the_slider_comes_to_rest() => OnScreenThread((pane, state, done) =>
    {
        var shown = new List<double>();
        pane.ShowAsked += (_, _) => shown.Add(pane.Scale);
        state.Analyse(Building);
        done(Report(_ => 0.4), "");
        Assert.Equal(1, pane.Scale);
        pane.Click("Bending moment");
        pane.Slide(1.2); pane.Slide(1.6); pane.Slide(2);
        Assert.Single(shown); // drawing takes Revit a moment: not at every step
        var end = DateTime.UtcNow.AddSeconds(3);
        while (shown.Count < 2 && DateTime.UtcNow < end) Dispatcher.CurrentDispatcher.Invoke(() => Thread.Sleep(10), DispatcherPriority.Background);
        Assert.Equal(new[] { 1.0, 2 }, shown);
    });

    /// <summary>For looking at: with KONSTRUI_PICTURES set to a folder, the panes and the settings with a real building in them.</summary>
    [EngineFact]
    public void They_can_be_pictured()
    {
        if (Environment.GetEnvironmentVariable("KONSTRUI_PICTURES") is not { Length: > 0 } folder) return;
        var exe = typeof(AnalysisPaneTests).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false).Cast<System.Reflection.AssemblyMetadataAttribute>().First(a => a.Key == "Viewer").Value!;
        Environment.SetEnvironmentVariable("KONSTRUI_ENGINE_EXE", TestEngine.Path);
        T Wait<T>(Action<TaskCompletionSource<T>> start) { var t = new TaskCompletionSource<T>(); start(t); return t.Task.WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult(); }
        var loads = Wait<FrameLoadings?>(t => AnalysisRun.Propose(exe, Building, new[] { 0.9, 3.3, 1.5, 3.6, 1.2 }, (l, _) => t.TrySetResult(l)))!;
        var frame = Building with { Cases = loads.Cases, Loads = loads.Loads, Combinations = loads.Combinations };
        var report = Wait<FrameReport?>(t => _ = new AnalysisRun(exe, frame, _ => { }, (r, _) => t.TrySetResult(r)))!;
        OnScreenThread((pane, state, done) =>
        {
            void Take(FrameworkElement e, string name, int w, int h)
            {
                if (e is System.Windows.Window win) { var inside = (FrameworkElement)win.Content; win.Content = null; e = new System.Windows.Controls.Border { Background = win.Background, Child = inside }; System.Windows.Documents.TextElement.SetForeground(e, win.Foreground); }
                e.Measure(new Size(w, h));
                e.Arrange(new Rect(0, 0, w, h));
                e.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var b = new RenderTargetBitmap(w * 2, h * 2, 192, 192, PixelFormats.Pbgra32);
                b.Render(e);
                using var o = File.Create(Path.Combine(folder, name + ".png"));
                new PngBitmapEncoder { Frames = { BitmapFrame.Create(b) } }.Save(o);
            }
            void Explain(Shown what)
            {
                var d = Konstrui.Revit.Window.Drawing.Of(frame, report, report.Forces[pane.Load], what, new(false, 1, null));
                pane.Explain(d.Legend, d.Magnified > 0 ? $"Magnified {d.Magnified:#,0.##} times" : "");
            }
            state.Analyse(frame);
            done(report, "");
            pane.Choose(0);
            pane.Press(Shown.Sections);
            Explain(Shown.Sections);
            Take(pane, "pane-design", 330, 760);
            pane.Dress(true);
            pane.Press(Shown.Deflection);
            Explain(Shown.Deflection);
            Take(pane, "pane-deflection-dark", 330, 760);
            pane.Dress(false);
            pane.Press(Shown.Reactions);
            Take(pane, "pane-reactions", 330, 760);
            pane.Press(Shown.Drift);
            Explain(Shown.Drift);
            Take(pane, "pane-drift", 330, 760);
            var member = new MemberPane();
            member.Follow(state);
            member.Offer(Enumerable.Range(0, report.Members.Count).MaxBy(i => report.Members[i].Use), 12, new SectionChoice[] { new(12, "254x254x107UC", 107.1, 0.95, ""), new(13, "254x254x132UC", 132, 0.74, "") });
            member.Try(13);
            Take(member, "member-wide", 1180, 210);
            member.Dress(true);
            Take(member, "member-narrow-dark", 330, 700);
            for (var i = 0; i < 4; i++) { var w = new SettingsWindow(new(), i == 3); w.Turn(i); Take(w, $"settings-{i}", 760, 400); }
        });
    }
}

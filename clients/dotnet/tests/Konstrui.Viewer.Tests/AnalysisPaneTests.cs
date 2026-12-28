using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Konstrui.Analysis.Tests;
using Konstrui.Revit.Window;
using Konstrui.Scene;

namespace Konstrui.Viewer.Tests;

/// <summary>The pane beside Revit's Properties, without Revit.</summary>
public class AnalysisPaneTests
{
    private static readonly FrameInput Building = Buildings.FiveStorey();

    private static FrameReport Report(Func<int, double> use, ReportState state = ReportState.Passes, params string[] lacks) => new("The headline.", state, 2.04, "Acts on it: own weight 14,674 kN.", new[] { "Stiff against leaning." }, Array.Empty<string>(), new[] { "A note." }, lacks,
        Building.Members.Select((_, i) => use(i) is var u && double.IsNaN(u) ? new MemberReport(double.NaN, "", "", "", "not steel") : new MemberReport(use(i), "bending", "moment 226 kNm, shear 121 kN", "ULS 1 live", "")).ToArray(),
        new[] { new ForcesUnder(0, "Each member's hardest combination", false, Building.Members.Select(_ => Array.Empty<float>()).ToArray()), new ForcesUnder(1, "DL1", true, Building.Members.Select(_ => Array.Empty<float>()).ToArray()) });

    /// <summary>Runs on a thread that can have windows, and lets what it throws through.</summary>
    private static void OnScreenThread(Action<AnalysisPane, AnalysisState, Action<FrameReport?, string>> test)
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
        pane.Click("Numbers"); // nothing is on show: there is nothing to draw again
        pane.Click("Numbers");
        Assert.Empty(asked);
        pane.Click("Bending");
        pane.Click("Numbers");
        pane.Click("Numbers");
        Assert.Equal(new[] { (Shown.Bending, false), (Shown.Bending, true), (Shown.Bending, false) }, asked);
    });

    /// <summary>Keeping results is itself a change to the file, which is looked at at once: "Results kept" has to outlive that.</summary>
    [Fact]
    public void What_it_tells_stays_until_something_happens() => OnScreenThread((pane, state, done) =>
    {
        state.Analyse(Building);
        done(Report(_ => 0.4), "");
        pane.Say("Results kept.", false);
        state.FileIs(Building);
        Assert.Equal("Results kept.", pane.Message);
        state.FileMayHaveChanged();
        Assert.Equal("", pane.Message);
    });

    [Fact]
    public void The_hardest_worked_members_come_first_and_the_unchecked_last() => OnScreenThread((pane, state, done) =>
    {
        Assert.StartsWith("Press Analyse", pane.Said.Verdict);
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
        Assert.Contains("90% in bending", pane.Said.Check);
        Assert.Contains("Under ULS 1 live", pane.Said.Check);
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
        pane.Click("Analyse");
        state.Analyse(Building);
        pane.Click("Stop");
        done(Report(_ => 0.4, ReportState.Incomplete, "live loads", "wind"), "");
        Assert.True(pane.OffersLoads);
        pane.Click("Add to Revit");
        Assert.Equal(new[] { 0.9, 3.3, 1.5, 3.6, 1.2 }, loads);
        pane.Click("Keep results");
        pane.Click("Bending");
        pane.Under(1);          // what is on show follows the load
        pane.Click("Axial");
        pane.Click("Axial");    // pressed again: off
        Assert.Equal(new[] { "analyse", "stop", "keep", "clear" }, asked);
        Assert.Equal(new[] { (Shown.Bending, 0), (Shown.Bending, 1), (Shown.Axial, 1) }, shown);
    });

    [Fact]
    public void Old_results_are_marked_and_cannot_be_kept() => OnScreenThread((pane, state, done) =>
    {
        state.Analyse(Building);
        done(Report(_ => 0.4), "");
        state.FileMayHaveChanged();
        Assert.StartsWith("Out of date", pane.Said.Under);
        Assert.False(pane.CanKeep);
        Assert.Equal("Analyse again", pane.Said.Button);
        state.FileIs(Building);
        Assert.StartsWith("Up to date", pane.Said.Under);
        Assert.True(pane.CanKeep);
        state.Fail("The frame can move freely.");
        Assert.Equal("The frame can move freely.", pane.Said.Verdict);
        Assert.Empty(pane.Rows);
        pane.Follow(null);
        Assert.StartsWith("Open a Revit model", pane.Said.Verdict);
    });

    /// <summary>For looking at: with KONSTRUI_PICTURES set to a folder, the pane with a real building in it.</summary>
    [EngineFact]
    public void It_can_be_pictured() => OnScreenThread((pane, state, done) =>
    {
        if (Environment.GetEnvironmentVariable("KONSTRUI_PICTURES") is not { Length: > 0 } folder) return;
        var frame = ViewerWire.ReadFrame(new MemoryStream(File.ReadAllBytes(Path.Combine(folder, "frame.bin"))));
        var report = ViewerWire.ReadReport(new MemoryStream(File.ReadAllBytes(Path.Combine(folder, "report.bin"))));
        foreach (var dark in new[] { false, true })
        {
            pane.Dress(dark);
            state.Analyse(frame);
            done(dark ? report with { Lacks = new[] { "wind", "load combinations" } } : report, "");
            pane.Showing(Shown.Bending);
            pane.Choose(0);
            pane.Measure(new Size(330, 720));
            pane.Arrange(new Rect(0, 0, 330, 720));
            pane.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var b = new RenderTargetBitmap(660, 1440, 192, 192, PixelFormats.Pbgra32);
            b.Render(pane);
            var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(b) } };
            using var o = File.Create(Path.Combine(folder, $"pane-{(dark ? "dark" : "light")}.png"));
            png.Save(o);
        }
    });
}

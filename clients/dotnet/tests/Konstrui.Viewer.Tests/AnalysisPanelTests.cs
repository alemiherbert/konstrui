using System.Diagnostics;
using System.Windows.Interop;
using System.Windows.Threading;
using Konstrui.Analysis.Tests;
using Konstrui.Revit.Window;
using Konstrui.Scene;

namespace Konstrui.Viewer.Tests;

/// <summary>
/// Analysing a frame in the window, with this process standing in for Revit: loads come from Revit, what is
/// missing is drawn by Revit, and a member picked in the window is picked in Revit.
/// </summary>
[Collection("The window's program")]
public sealed class AnalysisPanelTests : ViewerSession
{
    private static readonly FrameCase[] Cases =
    {
        new(1, "DL1", LoadNature.Dead), new(2, "LL1", LoadNature.Live), new(3, "WIND1", LoadNature.Wind), new(4, "SNOW1", LoadNature.Snow), new(5, "LR1", LoadNature.RoofLive),
    };

    public AnalysisPanelTests() => Environment.SetEnvironmentVariable("KONSTRUI_ENGINE_EXE", TestEngine.Path); // the window inherits it

    /// <summary>Does something in the window that sends Revit a message, and returns that message.</summary>
    private string Sends(FromViewer kind, string command)
    {
        _program!.SendText(ToViewer.Test, command);
        var sent = Wait(kind, 10);
        Assert.Equal("ok", Wait(FromViewer.TestReply));
        return sent;
    }

    /// <summary>Presses Analyse and answers for Revit with this frame. Returns what the panel shows when it has finished.</summary>
    private Dictionary<string, string> Analyse(FrameInput frame)
    {
        Sends(FromViewer.Analyse, "analyse");
        Assert.Contains("Waiting for Revit", Tell("analysis"));
        _program!.Send(frame);
        return Panel();
    }

    private static FrameInput Bare => Buildings.FiveStorey() with { Cases = Cases };

    /// <summary>What the panel shows, once it has finished: "state|headline|rows|missing|details".</summary>
    private Dictionary<string, string> Panel(int seconds = 60)
    {
        var since = Stopwatch.StartNew();
        while (true)
        {
            var now = Tell("analysis").Split('|').Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => x[^1]);
            if (now["state"] != "working") return now;
            Assert.True(since.Elapsed.TotalSeconds < seconds, "still working: " + now["headline"]);
            Thread.Sleep(50);
        }
    }

    [Fact]
    public void Without_analytical_members_it_says_what_to_do()
    {
        var p = Showing();
        Assert.Equal("closed", Panel()["state"]);
        var panel = Analyse(FrameInput.Empty);
        Assert.Equal("problem", panel["state"]);
        Assert.Contains("Analytical Automation", panel["headline"]);
        Assert.Contains("could not be read", Analyse(FrameInput.Empty with { Problems = new[] { "The frame could not be read." } })["headline"]);
        Assert.True(IsRunning(p.Id));
    }

    [EngineFact]
    public void Loads_that_are_missing_are_drawn_by_Revit_and_then_the_frame_is_analysed_by_itself()
    {
        var p = Showing();
        FrameLoadings? asked = null;
        p.DrawLoads = l => asked = l;
        var panel = Analyse(Bare);
        Assert.Equal("done", panel["state"]);
        Assert.Contains("no loads in Revit", panel["headline"]);
        Assert.Equal("dead loads, live loads, roof loads, wind, load combinations", panel["missing"]);

        Sends(FromViewer.DrawLoads, "press Add to Revit");
        Assert.Equal(5, asked!.Loads.Count(l => l.Kind == LoadKind.Area && asked.Cases[l.Case].Nature == LoadNature.Dead));
        Assert.NotEmpty(asked.Combinations);

        // Revit draws them and sends the frame again.
        Assert.Equal("working", Tell("analysis").Split('|')[0]["state=".Length..]);
        p.Send(Bare with { Cases = asked.Cases.ToArray(), Loads = asked.Loads.ToArray(), Combinations = asked.Combinations.ToArray() });
        panel = Panel();
        Assert.Equal("done", panel["state"]);
        Assert.StartsWith("All 275 steel members pass", panel["headline"]);
        Assert.Equal("275", panel["rows"]);
        Assert.Equal("", panel["missing"]);
        Assert.Contains("WIND2", panel["details"]);
    }

    [EngineFact]
    public void Its_results_are_shown_one_by_one_and_the_building_steps_aside()
    {
        Showing();
        Assert.Equal("done", Analyse(Bare)["state"]);
        Assert.Contains("shown=Member use", Tell("analysis"));
        Assert.Contains("building=False", Tell("analysis"));
        Assert.Equal("ok", Tell("shape 1"));
        Assert.Contains("shown=Own weight", Tell("analysis"));
        Assert.Equal("ok", Tell("results 0"));
        Assert.Contains("building=True", Tell("analysis"));
        Assert.Equal("ok", Tell("results 3")); // back to them, without working them out again
        Assert.Contains("shown=Member use", Tell("analysis"));
        var panel = Panel();
        Assert.Equal(panel["window"], panel["strip"]); // the buttons run over the whole width, above the panel
    }

    /// <summary>In a tab, where all of the controls share one strip with a scroll bar.</summary>
    [EngineFact]
    public void In_a_tab_everything_on_the_strip_shows_when_there_is_room()
    {
        // A window that stands in for the tab: on a thread of its own, as Revit's.
        nint box = 0;
        Dispatcher? tab = null;
        using var open = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            using var host = new HwndSource(new HwndSourceParameters("tab") { Width = 2400, Height = 900, WindowStyle = unchecked((int)0x90000000) });
            box = host.Handle;
            tab = Dispatcher.CurrentDispatcher;
            open.Set();
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            Assert.True(open.Wait(10_000));
            var p = Start();
            p.SendNumbers(ToViewer.Inside, box);
            p.SendNumbers(ToViewer.Fill, 2400, 900);
            p.Send(Building(2, 2, 3, 3));
            Wait(FromViewer.Card);
            Assert.Equal("done", Analyse(Bare)["state"]);
            foreach (var shape in new[] { "shape 0", "shape 1", "shape 2", "results 0", "results 3" })
            {
                Tell(shape);
                Assert.Equal("", Panel()["hidden"]);
            }
            p.Stop("test over");
            Assert.True(_ended.Task.Wait(10_000));
        }
        finally { tab?.InvokeShutdown(); thread.Join(5000); }
    }

    [EngineFact]
    public void A_member_picked_in_the_list_is_picked_in_Revit()
    {
        Showing();
        Analyse(Bare with { Members = Bare.Members.Select((m, i) => m with { Physical = 5000 + i }).ToArray() });
        var id = int.Parse(Sends(FromViewer.Select, "pick 0")); // the hardest worked is on top
        var name = Bare.Members[id - 5000].Name;
        Assert.Contains(name, Panel()["details"]);
        Assert.Contains("moving=True", Tell("status")); // and the view turns to it
        var marked = int.Parse(Panel()["marked"]);
        Assert.InRange(marked, 40, 400); // the triangles of one column stand out
        Tell("results 0");
        Assert.Equal("0", Panel()["marked"]);
    }

    [Fact]
    public void Revits_own_dialogs_open_from_the_panel()
    {
        Showing();
        Analyse(FrameInput.Empty);
        foreach (var (button, command) in new[] { ("Loads", "Loads"), ("Combinations", "LoadCombinations"), ("Supports", "BoundaryConditions") })
        {
            Assert.Equal(command, Sends(FromViewer.Open, "press " + button));
        }
    }

    [EngineFact]
    public void Analyse_pressed_in_Revit_opens_the_window_with_the_answer()
    {
        var p = Start();
        p.Send(ToViewer.Separate);
        p.Send(Building(2, 2, 3, 3));
        p.Send(Bare);
        Assert.Contains("Basic Render", Wait(FromViewer.Card));
        Assert.Equal("done", Panel()["state"]);
        p.Send(ToViewer.Stale);
        Assert.Equal("stale", Panel()["state"]);
        Assert.Contains("building=True", Tell("analysis"));
        p.Send(Bare);
        Assert.Equal("done", Panel()["state"]);
        p.Send(Building(2, 2, 3, 3)); // the model is read again: what was worked out may no longer be so
        Assert.Equal("stale", Panel()["state"]);
    }

    [EngineFact]
    public void A_frame_that_cannot_stand_is_said_and_the_window_goes_on()
    {
        Showing();
        var panel = Analyse(Bare with { Members = Bare.Members.Where(m => m.Role != MemberRole.Brace).ToArray() });
        Assert.Equal("problem", panel["state"]);
        Assert.Contains("bracing", panel["headline"]);
        Assert.Equal("done", Analyse(Bare)["state"]); // put right in Revit
    }

    [EngineFact]
    public void Numbers_typed_in_the_panel_are_not_Revits_shortcuts()
    {
        var p = Showing();
        Analyse(Bare);
        Assert.Equal("ok", Tell("amount 1 4.5")); // live load on the floors, as if typed
        FrameLoadings? asked = null;
        p.DrawLoads = l => asked = l;
        p.SendText(ToViewer.Test, "key D4");
        p.SendText(ToViewer.Test, "press Add to Revit");
        Wait(FromViewer.DrawLoads, 10); // and no Key came before it
        Assert.Contains(asked!.Loads, l => l.Force[0].Z == -4.5);
    }
}

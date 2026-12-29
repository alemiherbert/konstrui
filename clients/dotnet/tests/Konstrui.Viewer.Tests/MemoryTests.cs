using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Konstrui.Analysis.Tests;
using Konstrui.Revit.Window;
using Konstrui.Scene;
using Xunit.Abstractions;

namespace Konstrui.Viewer.Tests;

/// <summary>
/// Does what people do with the 3D window again and again, and checks that nothing is left behind.
/// Something that fills once (a cache, a graphics driver's threads) is fine. Something that is higher
/// after the second set of rounds and higher again after the third is a leak. So close to the limit that it could be chance (a
/// thread more, a file still open), it has to be higher after a fourth as well: a real leak always is.
/// To watch a real Revit instead, use watch-memory.ps1 in the add-in's folder.
/// </summary>
[Collection("The window's program")]
public sealed class MemoryTests : ViewerSession
{
    /// <summary>What may be left behind per round, both times. Allows for noise: a real leak is far more.</summary>
    private static readonly (string Name, double Most)[] Limits =
        { ("private KB", 300), ("managed KB", 40), ("handles", 0.4), ("threads", 0.4), ("GDI", 0.2), ("USER", 0.2), ("card references", 0.2) };

    /// <summary>
    /// The same for handles over whole analyses. They keep every processor busy, and .NET then changes its worker threads: 195 analyses in a row left 18
    /// handles more, all of threads, and none after the first 135. An analysis that left anything of its own behind (a process, a pipe, a file) would leave one each time at least.
    /// </summary>
    private const double OnePerAnalysis = 0.9;

    private const int Rounds = 12;
    private readonly ITestOutputHelper _say;

    public MemoryTests(ITestOutputHelper say) => _say = say;

    [EngineFact]
    public void Repeated_frame_analysis_releases_the_previous_results()
    {
        Environment.SetEnvironmentVariable("KONSTRUI_ENGINE_EXE", TestEngine.Path);
        var viewer = Showing();
        var frame = Buildings.FiveStorey();
        Assert.Equal("", Measure(new[] { "results 0" }, () =>
        {
            var before = long.Parse(Tell("status").Split('|')[0]["drawn=".Length..]);
            viewer.Send(frame);
            var since = Stopwatch.StartNew();
            var panel = Tell("analysis");
            while (panel.StartsWith("state=working") && since.Elapsed.TotalSeconds < 30)
            {
                Thread.Sleep(50);
                panel = Tell("analysis");
            }
            Assert.StartsWith("state=done", panel);
            Assert.Contains("rows=275", panel);
            NextFrame(before);
        }, OnePerAnalysis));
    }

    [Theory]
    [InlineData("a new model")]
    [InlineData("results 1", "shape 1", "colour", "orbit 40", "play", "shape 0", "colour", "play", "results 0")]
    [InlineData("ghost", "size 700", "orbit 40", "ghost", "size 900")]
    [InlineData("results 1", "check", "results 0")]
    [InlineData("mouse shift 300 300 420 340", "mouse middle 300 300 340 320", "mouse wheel 300 300", "point 700 60", "mouse double 300 300")]
    public void The_window_leaves_nothing_behind(params string[] steps)
    {
        Showing();
        Assert.Equal("", Measure(steps));
    }

    /// <summary>The checks above are only worth something if they would notice.</summary>
    [Theory]
    [InlineData("private", "private KB")]
    [InlineData("managed", "managed KB")]
    [InlineData("handles", "handles")]
    [InlineData("threads", "threads")]
    [InlineData("GDI", "GDI")]
    [InlineData("USER", "USER")]
    [InlineData("graphics", "never released: ID3D11Buffer")]
    [InlineData("graphics", "card references")]
    public void A_leak_made_on_purpose_is_noticed(string kind, string named)
    {
        Showing();
        Assert.Contains(named, Measure(new[] { "leak " + kind }));
    }

    [Fact]
    public void A_lost_graphics_card_leaves_no_graphics_objects()
    {
        Showing();
        Tell("results 1");
        var before = Objects();
        Assert.DoesNotContain("never released", before);
        for (var i = 0; i < 3; i++) Assert.Equal("ok", Tell("lose"));
        NextFrame(); // the cube's own surface is made again with it
        Assert.Equal(before, Objects());
    }

    /// <summary>This process stands in for Revit, which stays open all day while windows come and go.</summary>
    [Fact]
    public void Opening_closing_and_crashing_leave_nothing_in_Revit()
    {
        const int Together = 4, Sets = 4;
        var programs = new List<WeakReference>();
        void OpenAndEnd(int open = 0)
        {
            var ends = new List<ManualResetEventSlim>();
            for (var i = 0; i < Together; i++)
            {
                var shown = new ManualResetEventSlim();
                var ended = new ManualResetEventSlim();
                var p = new ViewerProgram(Exe, ViewerLook.Default, "system", Array.Empty<string>(), (k, _) => { if (k == FromViewer.Card) shown.Set(); }, _ => { shown.Set(); ended.Set(); });
                p.Send(ToViewer.Separate);
                p.Send(Building(2, 2, 3, 3));
                Assert.True(shown.Wait(30000));
                Thread.Sleep(open);
                if (i % 2 == 0) p.Close(); else p.SendText(ToViewer.Test, "crash");
                programs.Add(new WeakReference(p));
                ends.Add(ended);
            }
            foreach (var e in ends) Assert.True(e.Wait(30000));
        }
        Dictionary<string, double> Now()
        {
            Collect();
            using var me = Process.GetCurrentProcess();
            return Read(me, GC.GetTotalMemory(true) / 1024.0);
        }

        // Open for more than a second, so each is asked whether it still answers, and so is this thread.
        OpenAndEnd(open: 1200);
        var at = new List<Dictionary<string, double>>();
        for (var third = 0; third < 3; third++)
        {
            if (third > 0) for (var i = 0; i < Sets; i++) OpenAndEnd();
            at.Add(Now());
        }
        Assert.Equal("", Growth(at, Together * Sets));
        Collect();
        Assert.Equal(0, programs.Take(programs.Count - Together).Count(p => p.IsAlive));

        static void Collect()
        {
            // Revit's thread handles its messages all the time. One still waiting here would hold on to the window that sent it.
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            for (var i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); Thread.Sleep(50); }
        }
    }

    /// <summary>Runs the steps for a while, then measures three times with rounds in between. Empty if nothing keeps growing.</summary>
    private string Measure(string[] steps, Action? before = null, double? handles = null)
    {
        var model = Building(6, 6, 12, 3);
        void Go(int rounds)
        {
            for (var i = 0; i < rounds; i++)
            {
                before?.Invoke();
                foreach (var s in steps)
                    if (s == "a new model") { _program!.Send(model); Tell("status"); }
                    else Assert.Equal("ok", Tell(s));
            }
        }
        using var p = Process.GetProcessById(_program!.Id);
        Go(Rounds);
        var at = new List<Dictionary<string, double>>();
        var objects = new List<string>();
        void Look()
        {
            objects.Add(Objects());
            var status = Tell("status").Split('|').Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => x[^1]);
            _say.WriteLine($"GC committed KB after {objects.Count * Rounds} rounds: {status["committed"]}");
            p.Refresh();
            at.Add(Read(p, double.Parse(status["managed"], CultureInfo.InvariantCulture), double.Parse(status["references"], CultureInfo.InvariantCulture)));
        }
        Look();
        for (var more = 0; more < 2; more++) { Go(Rounds); Look(); }
        var found = Growth(at, Rounds, handles);
        if (found.Length > 0)
        {
            Go(Rounds);
            Look();
            if (Growth(at.Skip(1).ToList(), Rounds, handles).Length == 0) found = "";
        }
        // Only what differs, so the message says which kind it is.
        var kinds = objects.Select(o => o.Split(", ")).ToArray();
        return objects[0] == objects[2] ? found : $"{found} graphics objects: {string.Join(", ", kinds[0].Except(kinds[2]))} -> {string.Join(", ", kinds[2].Except(kinds[0]))}";
    }

    private string Objects() { Tell("collect"); return Tell("objects"); }

    private string Growth(List<Dictionary<string, double>> at, int rounds, double? handles = null)
    {
        var found = "";
        foreach (var (name, usual) in Limits)
        {
            var most = name == "handles" ? handles ?? usual : usual;
            var each = Math.Min(at[1][name] - at[0][name], at[2][name] - at[1][name]) / rounds;
            var line = $"{name}: {at[0][name]:0}, {at[1][name]:0}, {at[2][name]:0}";
            _say.WriteLine(line);
            if (each > most) found += $"{line} (keeps {each:0.##} a round, at most {most} allowed). ";
        }
        return found;
    }

    private static Dictionary<string, double> Read(Process p, double managed, double references = 0) => new()
    {
        ["private KB"] = p.PrivateMemorySize64 / 1024.0, ["managed KB"] = managed, ["handles"] = p.HandleCount,
        ["threads"] = p.Threads.Count, ["GDI"] = GetGuiResources(p.Handle, 0), ["USER"] = GetGuiResources(p.Handle, 1), ["card references"] = references,
    };

    [DllImport("user32.dll")] private static extern int GetGuiResources(IntPtr process, int kind);
}

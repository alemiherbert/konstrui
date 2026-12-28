using Konstrui.Analysis.Tests;
using Konstrui.Revit.Window;
using Konstrui.Scene;

namespace Konstrui.Viewer.Tests;

/// <summary>Analysing for Revit without the 3D window: started as the add-in does it, and broken on purpose.</summary>
[Collection("The window's program")]
public sealed class AnalysisRunTests : ViewerSession
{
    private readonly List<string> _words = new();
    private readonly TaskCompletionSource<(FrameReport? Report, string Why)> _done = new();
    private AnalysisRun? _run;

    public AnalysisRunTests() => Environment.SetEnvironmentVariable("KONSTRUI_ENGINE_EXE", TestEngine.Path);

    private AnalysisRun Start(FrameInput frame) => _run = new AnalysisRun(Exe, frame, w => { lock (_words) _words.Add(w); }, (r, why) => _done.TrySetResult((r, why)));
    private Task<(FrameReport? Report, string Why)> Done() => _done.Task.WaitAsync(TimeSpan.FromSeconds(60));

    public override void Dispose()
    {
        _run?.Stop();
        Environment.SetEnvironmentVariable("KONSTRUI_ENGINE_EXE", null);
        base.Dispose();
    }

    [EngineFact]
    public async Task A_building_is_analysed_and_the_program_ends()
    {
        var run = Start(Buildings.FiveStorey());
        var (report, why) = await Done();
        Assert.True(report != null, why);
        Assert.Equal(275, report.Members.Count);
        Assert.Contains(report.Forces, f => f.Along.Count(a => a.Length > 0) == 275);
        Assert.Contains(_words, w => w.Contains("load case"));
        for (var i = 0; i < 100 && IsRunning(run.Id); i++) await Task.Delay(50);
        Assert.False(IsRunning(run.Id));
    }

    [Fact]
    public async Task The_loads_a_file_lacks_are_worked_out_to_size()
    {
        var done = new TaskCompletionSource<(FrameLoadings? Loads, string Why)>();
        _run = AnalysisRun.Propose(Exe, Buildings.FiveStorey(), new[] { 1.0, 5.0, 0.6, 0, 0 }, (l, why) => done.TrySetResult((l, why)));
        var (loads, why) = await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(loads != null, why);
        var live = loads.Loads.Where(l => loads.Cases[l.Case].Nature == LoadNature.Live).ToArray();
        Assert.Equal(4, live.Length); // the floors, not the roof
        Assert.All(live, l => Assert.Equal(-5.0, l.Force[0].Z));
        Assert.DoesNotContain(loads.Loads, l => loads.Cases[l.Case].Nature == LoadNature.Wind);
        Assert.NotEmpty(loads.Combinations);
    }

    [Fact]
    public async Task A_frame_that_cannot_be_analysed_says_why()
    {
        Start(FrameInput.Empty);
        var (report, why) = await Done();
        Assert.Null(report);
        Assert.Contains("no analytical members", why);
    }

    [Fact]
    public async Task A_crash_is_told_and_goes_no_further()
    {
        Start(Buildings.FiveStorey() with { Notes = new[] { "test: crash" } });
        var (report, why) = await Done();
        Assert.Null(report);
        Assert.Contains("memory fault", why);
        Assert.Contains("Revit is not affected", why);
    }

    [Fact]
    public async Task Stopping_it_ends_the_program_and_says_nothing_more()
    {
        var run = Start(Buildings.FiveStorey() with { Notes = new[] { "test: hang" } });
        await Task.Delay(1500);
        Assert.True(IsRunning(run.Id));
        run.Stop();
        for (var i = 0; i < 100 && IsRunning(run.Id); i++) await Task.Delay(50);
        Assert.False(IsRunning(run.Id));
        await Task.Delay(300);
        Assert.False(_done.Task.IsCompleted);
    }

    [Fact]
    public async Task A_missing_engine_is_named()
    {
        Environment.SetEnvironmentVariable("KONSTRUI_ENGINE_EXE", null);
        Start(Buildings.FiveStorey());
        var (report, why) = await Done();
        // On a computer where the engine sits beside the program there is a report instead.
        if (report == null) Assert.Contains("engine was not found", why);
    }

    [Fact]
    public void A_missing_program_is_an_error_at_once() =>
        Assert.Throws<System.ComponentModel.Win32Exception>(() => new AnalysisRun(Exe + ".nowhere", FrameInput.Empty, _ => { }, (_, _) => { }));
}

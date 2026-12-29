using Konstrui.Analysis.Tests;
using Konstrui.Revit.Window;
using Konstrui.Scene;

namespace Konstrui.Viewer.Tests;

/// <summary>What Konstrui holds about one Revit file's analysis: never old results as if they were new, and back at once after an undo.</summary>
public class AnalysisStateTests
{
    /// <summary>The first reading in a fresh Revit takes far longer than the ones after. It must not make good results look old.</summary>
    [Fact]
    public void One_slow_reading_does_not_make_a_file_too_slow_to_look_at()
    {
        var t = new ReadingTime();
        Assert.False(t.TooLong);
        t.Took(TimeSpan.FromSeconds(0.5));
        Assert.False(t.TooLong);
        t.Took(TimeSpan.FromSeconds(0.06));
        t.Took(TimeSpan.FromSeconds(0.9)); // Revit was busy
        Assert.False(t.TooLong);
        t.Took(TimeSpan.FromSeconds(0.8));
        Assert.True(t.TooLong);
        t.Took(TimeSpan.FromSeconds(0.1));
        Assert.False(t.TooLong);
    }

    /// <summary>A few steps back are kept, but not when a building is so big that they would fill the memory.</summary>
    [Fact]
    public void Earlier_results_of_a_big_building_are_let_go()
    {
        var room = AnalysisState.Room;
        try
        {
            foreach (var (limit, there) in new[] { (room, true), (1000L, false) })
            {
                AnalysisState.Room = limit;
                Action<FrameReport?, string>? done = null;
                var state = new AnalysisState((_, _, d) => { done = d; return () => { }; });
                FrameInput one = FrameInput.Empty with { Notes = new[] { "one" } }, two = FrameInput.Empty with { Notes = new[] { "two" } };
                foreach (var f in new[] { one, two })
                {
                    state.Analyse(f);
                    done!(new("", ReportState.Passes, 0, "", Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<MemberReport>(), new[] { new ForcesUnder(0, "", false, new[] { new float[500] }) }), "");
                }
                state.FileIs(one);
                Assert.Equal(there ? Stage.Done : Stage.OutOfDate, state.Stage);
            }
        }
        finally { AnalysisState.Room = room; }
    }

    private readonly List<(FrameInput Frame, Action<string> Say, Action<FrameReport?, string> Done)> _started = new();
    private int _stopped, _changes;
    private readonly AnalysisState _state;

    public AnalysisStateTests()
    {
        _state = new AnalysisState((f, say, done) => { _started.Add((f, say, done)); return () => _stopped++; });
        _state.Changed += () => _changes++;
    }

    private static FrameInput Frame(double load) => Buildings.FiveStorey() with { Cases = new[] { new FrameCase(1, $"Live {load}", LoadNature.Live) } };
    private static FrameReport Report(string headline) => new(headline, ReportState.Passes, 2, "", Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<MemberReport>(), Array.Empty<ForcesUnder>());
    private void Finish(string headline) => _started[^1].Done(Report(headline), "");

    [Fact]
    public void It_goes_from_working_to_done()
    {
        Assert.Equal(Stage.Nothing, _state.Stage);
        _state.Analyse(Frame(1));
        Assert.Equal(Stage.Working, _state.Stage);
        _started[0].Say("Working out each load case…");
        Assert.Equal("Working out each load case…", _state.Words);
        Finish("A");
        Assert.Equal(Stage.Done, _state.Stage);
        Assert.Equal("A", _state.Report!.Headline);
        Assert.Same(_started[0].Frame, _state.Frame);
        Assert.True(_changes >= 3);
    }

    [Fact]
    public void A_change_to_the_frame_puts_results_out_of_date_and_undoing_it_brings_them_back()
    {
        _state.Analyse(Frame(1)); Finish("A");
        _state.FileIs(Frame(1));
        Assert.Equal(Stage.Done, _state.Stage); // an edit that does not touch the frame changes nothing
        _state.FileIs(Frame(2));
        Assert.Equal(Stage.OutOfDate, _state.Stage);
        Assert.Equal("A", _state.Report!.Headline); // still there to read, but marked
        _state.Analyse(Frame(2)); Finish("B");
        _state.FileIs(Frame(1)); // undo
        Assert.Equal((Stage.Done, "A"), (_state.Stage, _state.Report!.Headline));
        _state.FileIs(Frame(2)); // redo
        Assert.Equal((Stage.Done, "B"), (_state.Stage, _state.Report!.Headline));
        Assert.Equal(2, _started.Count); // neither was worked out again
        _state.Analyse(Frame(1)); // asked for in so many words: worked out again
        Assert.Equal(3, _started.Count);
    }

    [Fact]
    public void A_change_while_it_works_is_not_lost()
    {
        _state.Analyse(Frame(1));
        _state.FileIs(Frame(2));
        Assert.Equal(Stage.Working, _state.Stage);
        Finish("A");
        Assert.Equal(Stage.OutOfDate, _state.Stage);
        _state.FileIs(Frame(1));
        Assert.Equal(Stage.Done, _state.Stage);
    }

    [Fact]
    public void A_late_answer_never_replaces_a_newer_one()
    {
        _state.Analyse(Frame(1));
        var late = _started[0];
        _state.Analyse(Frame(2));
        Assert.Equal(1, _stopped);
        Finish("B");
        late.Say("late words");
        late.Done(Report("A"), "");
        Assert.Equal((Stage.Done, "B"), (_state.Stage, _state.Report!.Headline));
    }

    [Fact]
    public void What_goes_wrong_is_said_and_stopping_goes_back_to_what_there_was()
    {
        _state.Analyse(Frame(1)); Finish("A");
        _state.Analyse(Frame(2));
        _state.Stop();
        Assert.Equal((Stage.OutOfDate, "A"), (_state.Stage, _state.Report!.Headline));
        _state.Analyse(Frame(2));
        _started[^1].Done(null, "The frame can move freely.");
        Assert.Equal((Stage.Problem, "The frame can move freely."), (_state.Stage, _state.Words));
        Assert.Null(_state.Report);
        _state.FileIs(Frame(1));
        Assert.Equal((Stage.Done, "A"), (_state.Stage, _state.Report!.Headline));
        _state.Fail("Revit is busy.");
        Assert.Equal((Stage.Problem, "Revit is busy."), (_state.Stage, _state.Words));
    }

    [Fact]
    public void A_file_too_big_to_look_at_after_every_edit_is_taken_as_changed()
    {
        _state.Analyse(Frame(1)); Finish("A");
        _state.FileMayHaveChanged();
        Assert.Equal(Stage.OutOfDate, _state.Stage);
        var fresh = new AnalysisState((_, _, _) => () => { });
        fresh.FileMayHaveChanged();
        fresh.FileIs(Frame(1));
        Assert.Equal(Stage.Nothing, fresh.Stage);
    }

    [Fact]
    public void Only_the_last_few_are_kept()
    {
        for (var i = 0; i < 10; i++) { _state.Analyse(Frame(i)); Finish($"{i}"); }
        _state.FileIs(Frame(0));
        Assert.Equal(Stage.OutOfDate, _state.Stage);
        _state.FileIs(Frame(8));
        Assert.Equal((Stage.Done, "8"), (_state.Stage, _state.Report!.Headline));
    }
}

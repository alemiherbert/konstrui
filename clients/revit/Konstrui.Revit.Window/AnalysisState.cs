using System.Security.Cryptography;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

internal enum Stage
{
    Nothing, Working,
    /// <summary>The results are of the frame as it is in the file now.</summary>
    Done,
    /// <summary>The frame has changed since: the results are still there, but of how it was.</summary>
    OutOfDate,
    Problem,
}

/// <summary>
/// What Konstrui holds about the analysis of one Revit file. Results are filed by the very frame they came from, so
/// after an undo or a redo in Revit the right ones are back at once, and old ones are never taken for new.
/// Knows nothing of Revit's own types. Used on Revit's thread only.
/// </summary>
internal sealed class AnalysisState
{
    /// <summary>As many as a few steps back and forth need. Each can be tens of megabytes for a big building.</summary>
    private const int Kept = 5;

    private readonly Func<FrameInput, Action<string>, Action<FrameReport?, string>, Action> _start;
    private readonly List<(string Print, FrameInput Frame, FrameReport Report)> _earlier = new();
    private string _fileIs = "", _reportOf = "";
    private (Stage, string, FrameReport?) _told = (Stage.Nothing, "", null);
    private Action? _stop;
    private object? _run;

    /// <param name="start">Starts an analysis: given the frame, whom to tell in words, and whom to give the report (or null and why not). Returns how to stop it.</param>
    public AnalysisState(Func<FrameInput, Action<string>, Action<FrameReport?, string>, Action> start) => _start = start;

    public Stage Stage { get; private set; }
    /// <summary>What it is working on, or what went wrong.</summary>
    public string Words { get; private set; } = "";
    /// <summary>The frame the report is of.</summary>
    public FrameInput? Frame { get; private set; }
    public FrameReport? Report { get; private set; }

    public event Action? Changed;

    public void Analyse(FrameInput frame)
    {
        End();
        var print = PrintOf(frame);
        _fileIs = print;
        var run = _run = new object();
        (Stage, Words) = (Stage.Working, "Starting\u2026");
        _stop = _start(frame,
            words => { if (_run == run) { Words = words; Told(); } },
            (report, why) =>
            {
                if (_run != run) return; // of an earlier question
                (_run, _stop) = (null, null);
                if (report == null) { Fail(why); return; }
                _earlier.RemoveAll(e => e.Print == print);
                _earlier.Add((print, frame, report));
                if (_earlier.Count > Kept) _earlier.RemoveAt(0);
                (Frame, Report, _reportOf) = (frame, report, print);
                Settle();
            });
        Told();
    }

    /// <summary>The frame as it is in the file now, after some change there.</summary>
    public void FileIs(FrameInput frame)
    {
        if (Stage == Stage.Nothing) return;
        _fileIs = PrintOf(frame);
        if (Stage == Stage.Working) return; // it settles when it is done
        if (_reportOf != _fileIs && _earlier.FindIndex(e => e.Print == _fileIs) is var i and >= 0) (Frame, Report, _reportOf) = (_earlier[i].Frame, _earlier[i].Report, _fileIs);
        if (Report != null) Settle();
    }

    /// <summary>Something in the file changed, and it is too much to look what.</summary>
    public void FileMayHaveChanged()
    {
        _fileIs = "";
        if (Stage == Stage.Done) Settle();
    }

    /// <summary>Ends the analysis under way, and goes back to what there was.</summary>
    public void Stop()
    {
        if (Stage != Stage.Working) return;
        End();
        if (Report != null) Settle();
        else { (Stage, Words) = (Stage.Nothing, ""); Told(); }
    }

    public void Fail(string why)
    {
        End();
        (Stage, Words, Frame, Report, _reportOf) = (Stage.Problem, why, null, null, "");
        Told();
    }

    private void End()
    {
        _run = null;
        _stop?.Invoke();
        _stop = null;
    }

    /// <summary>Only when there is something new: most edits in Revit leave the frame as it was.</summary>
    private void Told()
    {
        var now = (Stage, Words, Report);
        if (now == _told) return;
        _told = now;
        Changed?.Invoke();
    }

    private void Settle()
    {
        var now = _reportOf == _fileIs ? Stage.Done : Stage.OutOfDate;
        (Stage, Words) = (now, "");
        Told();
    }

    /// <summary>The same for the same frame, and different for any other.</summary>
    public static string PrintOf(FrameInput frame)
    {
        using var all = new MemoryStream();
        ViewerWire.WriteFrame(all, frame);
        return Convert.ToHexString(SHA256.HashData(all.GetBuffer().AsSpan(0, (int)all.Length)));
    }
}

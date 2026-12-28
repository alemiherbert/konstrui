using System.ComponentModel;
using System.IO.Pipes;
using Konstrui.Scene;
using Microsoft.Win32.SafeHandles;

namespace Konstrui.Revit.Window;

/// <summary>
/// One analysis of a frame, done by a program of its own that ends when it is done. Revit goes on meanwhile, and
/// a crash or a hang there cannot reach it. Knows nothing of Revit's own types; what it says comes on background threads.
/// </summary>
internal sealed class AnalysisRun
{
    private readonly NamedPipeServerStream _pipe;
    private readonly SafeProcessHandle _process;
    private readonly Action<string> _progress;
    private readonly Action<FrameReport?, FrameLoadings?, string> _done;
    private int _said;
    private volatile bool _stopped;

    /// <summary>The program's process, for tests.</summary>
    public readonly int Id;

    /// <param name="exe">The 3D window's program, which also does this.</param>
    /// <param name="progress">Told in words what is being worked out.</param>
    /// <param name="done">Told once how it ended: the report, or null and why there is none. Not told after <see cref="Stop"/>.</param>
    /// <exception cref="Win32Exception">The program could not be started.</exception>
    public AnalysisRun(string exe, FrameInput frame, Action<string> progress, Action<FrameReport?, string> done) : this(exe, frame, "", progress, (report, _, why) => done(report, why)) { }

    /// <summary>Has the loads worked out that a frame lacks: finishes, live load on floors and roof (kN/m²), walls along floor edges (kN/m) and wind (kN/m²).</summary>
    public static AnalysisRun Propose(string exe, FrameInput frame, double[] amounts, Action<FrameLoadings?, string> done) =>
        new(exe, frame, string.Join(' ', amounts.Select(a => a.ToString("R", System.Globalization.CultureInfo.InvariantCulture))), _ => { }, (_, loads, why) => done(loads, why));

    private AnalysisRun(string exe, FrameInput frame, string amounts, Action<string> progress, Action<FrameReport?, FrameLoadings?, string> done)
    {
        (_progress, _done) = (progress, done);
        var name = "Konstrui.Analysis." + Guid.NewGuid().ToString("N");
        _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 1 << 16, 1 << 20);
        try { _process = ViewerProgram.Launch(exe, "--analyse " + name, out Id); }
        catch { _pipe.Dispose(); throw; }
        new Thread(() => Talk(frame, amounts)) { IsBackground = true, Name = "Konstrui's analysis" }.Start();
    }

    /// <summary>Ends it now. Nothing more is said.</summary>
    public void Stop()
    {
        _stopped = true;
        Interlocked.Exchange(ref _said, 1);
        try { ViewerProgram.TerminateProcess(_process, 0xC0DE); }
        catch (ObjectDisposedException) { /* it has ended by itself */ }
    }

    private void Talk(FrameInput frame, string amounts)
    {
        using var end = new ViewerProgram.ProcessEnd(_process);
        // Should it die, whatever is being waited for below never comes: closing the pipe ends the wait.
        var watch = ThreadPool.RegisterWaitForSingleObject(end, (_, _) => { if (!_pipe.IsConnected) _pipe.Dispose(); }, null, Timeout.Infinite, executeOnlyOnce: true);
        try
        {
            _pipe.WaitForConnection();
            // Put together first: a member at a time would be thousands of small writes.
            using (var m = new MemoryStream()) { ViewerWire.WriteFrame(m, frame); ViewerWire.WriteText(m, amounts); m.WriteTo(_pipe); }
            while (true)
            {
                var kind = _pipe.ReadByte();
                if (kind < 0) break;
                switch ((FromAnalysis)kind)
                {
                    case FromAnalysis.Progress: var words = ViewerWire.ReadText(_pipe); if (!_stopped) Guard.Run("analysis", () => _progress(words)); break;
                    case FromAnalysis.Report: Say(ViewerWire.ReadReport(_pipe), null, ""); return;
                    case FromAnalysis.Loads: Say(null, ViewerWire.ReadLoading(_pipe), ""); return;
                    case FromAnalysis.Problem: Say(null, null, ViewerWire.ReadText(_pipe)); return;
                    case FromAnalysis.Failed: Say(null, null, "The analysis stopped: " + ViewerWire.ReadText(_pipe)); return;
                    default: throw new InvalidDataException($"message {kind} is not known");
                }
            }
            Say(null, null, Why());
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { Say(null, null, Why()); }
        catch (Exception ex)
        {
            ViewerLog.Write("listening to the analysis: " + ex);
            Say(null, null, "The analysis sent something Konstrui does not understand. Install the add-in again.");
        }
        finally
        {
            watch.Unregister(null);
            ViewerProgram.TerminateProcess(_process, 0xC0DE); // if it is somehow still there
            _pipe.Dispose();
            _process.Dispose();
        }

        string Why()
        {
            end.WaitOne(2000);
            ViewerProgram.GetExitCodeProcess(_process, out var code);
            return $"The analysis stopped before it was done: {new Ending(code, null).Describe()}. Revit is not affected.";
        }
    }

    private void Say(FrameReport? report, FrameLoadings? loads, string why)
    {
        if (Interlocked.Exchange(ref _said, 1) != 0) return;
        if (report == null && loads == null) ViewerLog.Write("analysis: " + why);
        Guard.Run("analysis done", () => _done(report, loads, why));
    }
}

using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Konstrui.Analysis;
using Konstrui.Scene;

namespace Konstrui.Viewer;

/// <summary>
/// This program without its window: it analyses one frame for Revit's side and ends. Revit goes on working
/// meanwhile, and whatever goes wrong here stays here.
/// </summary>
internal static class AnalysisHost
{
    /// <summary>With the test hooks on, a frame with one of these among its notes makes this program go wrong.</summary>
    internal const string Crash = "test: crash", Hang = "test: hang";

    public static int Run(string pipeName)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            pipe.Connect(10_000);
            var frame = ViewerWire.ReadFrame(pipe);
            var amounts = ViewerWire.ReadText(pipe).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(a => double.Parse(a, CultureInfo.InvariantCulture)).ToArray();
            if (TestHooks.On && frame.Notes.Contains(Crash)) Marshal.WriteInt32(unchecked((nint)0x7FFF00000000), 1);
            if (TestHooks.On && frame.Notes.Contains(Hang)) Thread.Sleep(Timeout.Infinite);
            var clock = Stopwatch.StartNew();
            try
            {
                if (amounts.Length == 5)
                {
                    var loads = UsualLoads.For(FrameStructure.Build(frame), new(amounts[0], amounts[1], amounts[2], amounts[3], amounts[4]));
                    Send(FromAnalysis.Loads, s => ViewerWire.WriteLoading(s, loads));
                    pipe.WaitForPipeDrain();
                    return 0;
                }
                var results = FrameAnalysis.RunAsync(frame, EngineTest.FindEngine() ?? "konstrui-engine.exe, beside the add-in", new Words(w => Send(FromAnalysis.Progress, s => ViewerWire.WriteText(s, w)))).GetAwaiter().GetResult();
                var report = FrameReports.Of(results, clock.Elapsed.TotalSeconds);
                Send(FromAnalysis.Report, s => ViewerWire.WriteReport(s, report));
            }
            catch (FrameProblemException ex) { Send(FromAnalysis.Problem, s => ViewerWire.WriteText(s, ex.Message)); }
            catch (Exception ex) when (ex is not IOException and not ObjectDisposedException)
            {
                ViewerLog.Write("analysing for Revit: " + ex);
                Send(FromAnalysis.Failed, s => ViewerWire.WriteText(s, ex.Message));
            }
            pipe.WaitForPipeDrain(); // until it has all been read
            return 0;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            // Revit has gone, or wants this one no more.
            ViewerLog.Write("analysing for Revit ended early: " + ex.Message);
            return 5;
        }

        void Send(FromAnalysis kind, Action<Stream> body)
        {
            using var m = new MemoryStream();
            m.WriteByte((byte)kind);
            body(m);
            lock (pipe) m.WriteTo(pipe); // progress comes from several threads
        }
    }

    /// <summary>Passes words on at once, in the order they come.</summary>
    private sealed class Words(Action<string> say) : IProgress<string>
    {
        public void Report(string value) => say(value);
    }
}

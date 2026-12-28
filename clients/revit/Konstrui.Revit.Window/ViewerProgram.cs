using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using Konstrui.Engine;
using Konstrui.Scene;
using Microsoft.Win32.SafeHandles;

namespace Konstrui.Revit.Window;

/// <summary>How the 3D window's program ended: its exit code, and the reason if Konstrui ended it.</summary>
internal readonly record struct Ending(uint Code, string? Stopped)
{
    public bool Normal => Code == 0 && Stopped == null;

    public string Describe() => Stopped ?? Code switch
    {
        0xC0000005 => "a memory fault, often in the graphics driver",
        0xC00000FD => "it ran out of stack",
        0xC0000409 or 0x80131623 => "an internal failure",
        0xE0434352 => "an unexpected error",
        0xC0000017 or 0x8007000E => "the computer ran out of memory",
        _ => $"code 0x{Code:X}",
    };
}

/// <summary>
/// The 3D window's program as seen from Revit: started, written to, listened to, and ended if it
/// stops answering. Nothing here ever makes Revit's thread wait for it. Messages are queued for a
/// writing thread; what it says, and its end, are passed on from background threads.
/// </summary>
internal sealed class ViewerProgram
{
    // One question a second; this many unanswered in a row mean it is stuck. Counting questions, not
    // time, so a computer waking from sleep does not make a healthy window look stuck.
    private const int PatienceAtStart = 60, PatienceWhenBusy = 180, Patience = 10;

    // While the window sits inside Revit's, some of Windows' own calls (showing a dialog, minimising) do
    // not return to Revit until it answers. So when both are silent, Revit is not kept waiting that long.
    private const int PatienceWhenHoldingRevit = 4, PatienceWhenHoldingRevitBusy = 30;

    private const long WorthCollecting = 32L << 20; // bytes

    private readonly NamedPipeServerStream _pipe;
    private readonly BlockingCollection<Action<Stream>> _outgoing = new();
    private readonly SafeProcessHandle _process;
    private readonly Action<FromViewer, string> _heard;
    private readonly Action<Ending> _ended;
    private readonly Timer _watch;
    private readonly RegisteredWaitHandle _exitWait;
    private volatile int _patience = PatienceAtStart;
    private readonly ManualResetEventSlim _built = new(); // the end can come before the constructor is done
    private volatile bool _over, _closing;
    private volatile string? _stopped;
    private volatile bool _deaf;
    private readonly Dispatcher _revit = Dispatcher.CurrentDispatcher;
    private volatile bool _revitAnswered = true;
    private int _unanswered, _revitSilent;

    /// <summary>
    /// Starts the program. <paramref name="heard"/> gets each message and its text; <paramref name="ended"/>
    /// is called once, when it is gone. Both come on background threads.
    /// </summary>
    public ViewerProgram(string exe, ViewerLook look, string scaling, IEnumerable<string> avoid, Action<FromViewer, string> heard, Action<Ending> ended)
    {
        _heard = heard;
        _ended = ended;
        var name = "Konstrui.Viewer." + Guid.NewGuid().ToString("N");
        _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 1 << 16, 1 << 20);
        try { _process = Launch(exe, $"--link {name} --look {look.ToArgument()} --scaling {scaling} --avoid \"{string.Join('|', avoid).Replace("\"", "")}\"", out Id); }
        catch { _pipe.Dispose(); throw; }

        _watch = new Timer(_ => Guard.Run("3D window watch", Watch), null, 1000, 1000);
        new Thread(WriteAll) { IsBackground = true, Name = "To Konstrui's 3D window" }.Start();
        _exitWait = ThreadPool.RegisterWaitForSingleObject(new ProcessEnd(_process), (_, _) => Guard.Run("3D window ended", OnExit), null, Timeout.Infinite, executeOnlyOnce: true);
        _built.Set();
    }

    public readonly int Id;

    /// <summary>True while its window sits inside Revit's.</summary>
    public bool InsideRevit { get => _insideRevit; set => _insideRevit = value; }

    private volatile bool _insideRevit;

    /// <summary>Told of loads and combinations the user wants drawn in the Revit file, on a background thread; <see cref="FromViewer.DrawLoads"/> is then heard too.</summary>
    public Action<FrameLoadings>? DrawLoads { get; set; }

    public void Send(ToViewer kind, Action<Stream>? body = null)
    {
        // Put together first, so a message goes out whole.
        var m = new MemoryStream();
        m.WriteByte((byte)kind);
        body?.Invoke(m);
        Queue(s => m.WriteTo(s));
    }

    public void SendText(ToViewer kind, string text) => Send(kind, s => ViewerWire.WriteText(s, text));
    public void SendNumbers(ToViewer kind, params long[] numbers) => Send(kind, s => { foreach (var n in numbers) ViewerWire.WriteLong(s, n); });

    /// <summary>Hands over a model. It goes straight from its arrays to the program, and is let go of once sent.</summary>
    public void Send(ViewerModel model)
    {
        var big = model.Scene.GpuBytes > WorthCollecting;
        ViewerModel? going = model;
        Queue(s =>
        {
            s.WriteByte((byte)ToViewer.Model);
            ViewerWire.WriteModel(s, going!);
            going = null;
            // Reading a big model leaves up to a gigabyte of used memory in Revit. .NET would clear it
            // sooner or later, but gives it back only when pressed: ask it to, now.
            if (big) GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        });
    }

    /// <summary>Hands over a frame to work out.</summary>
    public void Send(FrameInput frame) => Send(ToViewer.Frame, s => ViewerWire.WriteFrame(s, frame));

    /// <summary>Asks it to close, and ends it if it has not within 2 seconds. Does not wait.</summary>
    public void Close()
    {
        _closing = true;
        Interlocked.Exchange(ref _unanswered, 0);
        _patience = 2;
        Send(ToViewer.Close);
    }

    /// <summary>Ends it now. It keeps nothing that needs saving.</summary>
    public void Stop(string why)
    {
        if (_over) return;
        _stopped ??= why;
        TerminateProcess(_process, 0xC0DE);
    }

    /// <summary>Waits for it to be gone, for when Revit itself is closing.</summary>
    public bool WaitForEnd(int milliseconds)
    {
        using var end = new ProcessEnd(_process);
        return end.WaitOne(milliseconds);
    }

    private void Queue(Action<Stream> write)
    {
        if (_over || _deaf) return;
        try { _outgoing.Add(write); }
        catch (InvalidOperationException) { /* it has just ended */ }
    }

    private void Watch()
    {
        if (_over) return;
        if (_revitAnswered)
        {
            _revitAnswered = false;
            _revitSilent = 0;
            _revit.BeginInvoke(DispatcherPriority.Send, () => _revitAnswered = true);
        }
        else _revitSilent++;

        var silent = Interlocked.Increment(ref _unanswered);
        var holdsRevit = InsideRevit && _revitSilent > 1 &&
            (_patience == Patience && silent > PatienceWhenHoldingRevit || _patience == PatienceWhenBusy && silent > PatienceWhenHoldingRevitBusy);
        if (silent > _patience || holdsRevit) { Stop(_closing ? "it did not close" : "it stopped answering"); return; }
        if (!_closing) SendNumbers(ToViewer.Ping, Environment.TickCount64);
    }

    private void WriteAll()
    {
        try
        {
            _pipe.WaitForConnection();
            new Thread(ReadAll) { IsBackground = true, Name = "From Konstrui's 3D window" }.Start();
            foreach (var write in _outgoing.GetConsumingEnumerable()) write(_pipe);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { /* it has ended */ }
        catch (Exception ex)
        {
            ViewerLog.Write("sending to the 3D window: " + ex);
            Stop("a model could not be sent to it");
        }
        // Nothing more can be sent. Whatever is still queued can be large: let go of it.
        _deaf = true;
        while (_outgoing.TryTake(out _)) { }
    }

    private void ReadAll()
    {
        try
        {
            while (true)
            {
                var kind = _pipe.ReadByte();
                if (kind < 0) return;
                switch ((FromViewer)kind)
                {
                    case FromViewer.Ready:
                        var version = ViewerWire.ReadLong(_pipe);
                        if (version != ViewerWire.Version) { Stop($"it is a different version ({version}) from the add-in ({ViewerWire.Version}); install both together"); return; }
                        _patience = Patience;
                        Interlocked.Exchange(ref _unanswered, 0);
                        break;
                    case FromViewer.Pong: ViewerWire.ReadLong(_pipe); Interlocked.Exchange(ref _unanswered, 0); break;
                    case FromViewer.Busy:
                        var busy = ViewerWire.ReadLong(_pipe) != 0;
                        if (!_closing) _patience = busy ? PatienceWhenBusy : Patience;
                        Interlocked.Exchange(ref _unanswered, 0);
                        break;
                    case FromViewer.Card or FromViewer.NotInside or FromViewer.Key or FromViewer.Select or FromViewer.Open or FromViewer.TestReply: _heard((FromViewer)kind, ViewerWire.ReadText(_pipe)); break;
                    case FromViewer.DrawLoads:
                        var loads = ViewerWire.ReadLoading(_pipe);
                        DrawLoads?.Invoke(loads);
                        _heard(FromViewer.DrawLoads, "");
                        break;
                    case FromViewer.Left or FromViewer.SwitchPlace or FromViewer.Reload or FromViewer.Help or FromViewer.Analyse: _heard((FromViewer)kind, ""); break;
                    default: throw new InvalidDataException($"message {kind} is not known");
                }
            }
        }
        catch (InvalidDataException ex) { Stop("it sent something Konstrui does not understand: " + ex.Message); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { /* it has ended */ }
        catch (Exception ex)
        {
            ViewerLog.Write("listening to the 3D window: " + ex);
            Stop("the link to it broke");
        }
    }

    private void OnExit()
    {
        _built.Wait();
        _over = true;
        _watch.Dispose();
        _outgoing.CompleteAdding();
        _pipe.Dispose();
        GetExitCodeProcess(_process, out var code);
        _exitWait.Unregister(null);
        _process.Dispose();
        var ending = new Ending(code, _stopped);
        if (!ending.Normal && !_closing) ViewerLog.Write($"3D window (program {Id}) stopped: {ending.Describe()}");
        _ended(ending);
    }

    // ---------- Starting it ----------

    /// <summary>
    /// Starts the program without handing it Revit's open files: .NET's own Process.Start lets a new
    /// program inherit every inheritable handle, and this one can stay open for hours, keeping them locked.
    /// </summary>
    internal static SafeProcessHandle Launch(string exe, string arguments, out int id)
    {
        const uint suspended = 0x4, defaultErrorMode = 0x04000000;
        var start = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        if (!CreateProcessW(exe, new StringBuilder($"\"{exe}\" {arguments}"), IntPtr.Zero, IntPtr.Zero, false, suspended | defaultErrorMode, IntPtr.Zero, Path.GetDirectoryName(exe), ref start, out var p))
            throw new Win32Exception();
        // In the job before it runs, so it cannot outlive Revit even if Revit ends this instant.
        JobObject.Adopt(p.Process);
        ResumeThread(p.Thread);
        CloseHandle(p.Thread);
        id = p.ProcessId;
        return new SafeProcessHandle(p.Process, ownsHandle: true);
    }

    internal sealed class ProcessEnd : WaitHandle
    {
        public ProcessEnd(SafeProcessHandle process) => SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved, Desktop, Title;
        public int X, Y, Width, Height, CharsX, CharsY, Fill, Flags;
        public short Show, Reserved2;
        public IntPtr Reserved3, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation { public IntPtr Process, Thread; public int ProcessId, ThreadId; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string application, StringBuilder commandLine, IntPtr processSecurity, IntPtr threadSecurity, bool inheritHandles, uint flags, IntPtr environment, string? directory, ref StartupInfo start, out ProcessInformation process);

    [DllImport("kernel32.dll")] private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] internal static extern bool TerminateProcess(SafeProcessHandle process, uint code);
    [DllImport("kernel32.dll")] internal static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);
}

/// <summary>
/// Runs Konstrui's code in places where an escaping exception would end Revit: window messages,
/// timers, background threads, and events of Revit's own windows. The exception goes to the log.
/// </summary>
internal static class Guard
{
    public static void Run(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) { ViewerLog.Write($"{what}: {ex}"); }
    }
}

using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Konstrui.Scene;
using SharpGen.Runtime;
using SharpGen.Runtime.Diagnostics;

namespace Konstrui.Viewer;

/// <summary>
/// With KONSTRUI_VIEWER_TEST_HOOKS=1, lets tests make the window crash, freeze or misbehave on
/// purpose, press its buttons, and ask what it holds. Without it none of this can be reached.
/// </summary>
internal static class TestHooks
{
    public static bool On { get; } = Environment.GetEnvironmentVariable(ViewerWire.TestHooksVariable) == "1";

    /// <summary>Stop answering pings, as a stuck window would.</summary>
    public static bool Silent { get; private set; }

    private static readonly ConcurrentDictionary<string, int> Forgotten = new();
    private static int _finalizer;

    /// <summary>
    /// Counts every graphics object from the start, so leaks show by name. One that nobody disposed stays
    /// on the card for good, yet drops off the list of live objects when .NET clears up its wrapper: those
    /// are untracked on .NET's finalizer thread, and are counted here as forgotten.
    /// </summary>
    public static void Prepare()
    {
        if (!On) return;
        Configuration.EnableObjectTracking = true;
        ObjectTracker.UnTracked += o =>
        {
            if (Environment.CurrentManagedThreadId == Volatile.Read(ref _finalizer)) Forgotten.AddOrUpdate(o.GetType().Name, 1, (_, n) => n + 1);
        };
        FindFinalizer();
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FindFinalizer() => _ = new Finalized();

    private sealed class Finalized
    {
        ~Finalized() => Volatile.Write(ref _finalizer, Environment.CurrentManagedThreadId);
    }

    public static string Run(ViewerForm form, string command)
    {
        var p = command.Split(' ');
        switch (p[0])
        {
            case "error": throw new InvalidOperationException("made to fail");
            case "crash": Marshal.WriteInt32(unchecked((nint)0x7FFF00000000), 1); break;       // a bad memory access, as in a driver fault
            case "overflow": Deeper(0); break;                                            // a stack overflow
            case "failfast": Environment.FailFast("made to fail"); break;
            case "thread": new Thread(() => throw new InvalidOperationException("made to fail on another thread")).Start(); break;
            case "exit": Environment.Exit(int.Parse(p[1], CultureInfo.InvariantCulture)); break;
            case "freeze": Thread.Sleep(int.Parse(p[1], CultureInfo.InvariantCulture)); break;
            case "silent": Silent = true; break;
            case "garbage": form.Link!.Send((FromViewer)77, s => s.Write(new byte[64])); break;
            case "send": // any message, with what belongs in it
                var kind = Enum.Parse<FromViewer>(p[1]);
                form.Link!.Send(kind, kind == FromViewer.Busy ? s => ViewerWire.WriteLong(s, 0)
                    : kind == FromViewer.DrawLoads ? s => ViewerWire.WriteLoading(s, new(Array.Empty<FrameCase>(), Array.Empty<FrameLoad>(), Array.Empty<FrameCombination>()))
                    : kind is FromViewer.Card or FromViewer.NotInside or FromViewer.Key or FromViewer.Select or FromViewer.Open ? s => ViewerWire.WriteText(s, "test") : null);
                break;
            case "leak": return Leak(form, p[1]);
            case "collect":
                GC.Collect();
                GC.WaitForPendingFinalizers();
                // Analysis builds large temporary result arrays. Return unused segments before
                // comparing private bytes so the GC's spare capacity doesn't look like a leak.
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                break;
            case "objects": return string.Join(", ", ObjectTracker.FindActiveObjects().Select(o => o.TryGetTarget(out var t) ? t.GetType().Name : "(gone)").GroupBy(n => n).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}")
                .Concat(Forgotten.OrderBy(f => f.Key).Select(f => $"never released: {f.Key} {f.Value}")));
            default: return form.TestCommand(p);
        }
        return "ok";
    }

    private static readonly List<object> Leaked = new();

    /// <summary>Loses one thing for good, to prove that the memory tests notice.</summary>
    private static string Leak(ViewerForm form, string kind)
    {
        switch (kind)
        {
            case "private": Marshal.AllocHGlobal(1 << 20); break;
            case "managed": Leaked.Add(new byte[200_000]); break;
            case "handles": Leaked.Add(new EventWaitHandle(false, EventResetMode.ManualReset)); break;
            case "threads": new Thread(() => Thread.Sleep(Timeout.Infinite)) { IsBackground = true }.Start(); break;
            case "GDI": { using var b = new System.Drawing.Bitmap(4, 4); b.GetHbitmap(); break; }
            case "USER": { using var b = new System.Drawing.Bitmap(4, 4); b.GetHicon(); break; }
            default: return form.TestCommand(new[] { "leak", kind });
        }
        return "ok";
    }

    private static int Deeper(int n) => n < 0 ? n : Deeper(n + 1) + Deeper(n + 2);
}

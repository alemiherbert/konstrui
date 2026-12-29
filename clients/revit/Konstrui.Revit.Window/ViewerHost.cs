using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// Konstrui's 3D window of one Revit file, from Revit's side. The window is a program of its own
/// (<see cref="ViewerProgram"/>) that sits in a tab beside Revit's views (<see cref="ViewTab"/>) or
/// shows as a separate window. If it crashes or freezes, Revit goes on: the tab says what happened
/// and offers to open it again. Everything here runs on Revit's thread and never waits for the window.
/// </summary>
internal sealed class ViewerHost
{
    /// <summary>How often the window crashed on each graphics card in this Revit session; after twice, the next card is used.</summary>
    private static readonly Dictionary<string, int> CrashesByCard = new();

    private readonly Dispatcher _revit = Dispatcher.CurrentDispatcher;
    private readonly IntPtr _revitWindow;
    private readonly ViewerLook _look;
    private readonly Func<object, bool> _askForModel;
    private ViewerProgram? _program;
    private ViewTab? _tab;
    private string? _card;
    private string _title = "Konstrui 3D";
    private bool _moving; // the window is on its way out of the tab: the tab's end does not close it
    private bool _closed;
    private volatile CancellationTokenSource? _reading;

    private const string Guide = "https://github.com/alemiherbert/konstrui/blob/main/clients/revit/Konstrui.Revit.Window/README.md#the-view-cube";
    private static readonly List<ViewerHost> Windows = new();

    /// <summary>The windows that are open: at most one for each Revit file.</summary>
    public static IReadOnlyList<ViewerHost> All => Windows.ToArray();

    /// <summary>Told of keys pressed in any of the windows, named as Revit names them, to run Revit's shortcuts.</summary>
    public static Action<string>? KeyPressed { get; set; }
    public static Action<ViewerHost, FromViewer, string, FrameLoadings?>? Requested { get; set; }

    /// <summary>The window's results are of the frame as it is in Revit: loads it proposes can be drawn. Not after a change to the frame.</summary>
    public bool CanAddLoads { get; set; }
    /// <summary>Which frame the window was given last (<see cref="AnalysisState.PrintOf"/>).</summary>
    public string FrameGiven { get; private set; } = "";
    /// <summary>How long Revit was busy reading the frame, the last time.</summary>
    public ReadingTime Reading { get; } = new();

    /// <summary>Tests only: the window opened last.</summary>
    internal static ViewerHost? Current => Windows.LastOrDefault();

    /// <summary>The Revit file it shows (a Document; this class knows nothing of Revit's own types).</summary>
    public object RevitFile { get; }

    /// <summary>The file's name, as Revit shows it.</summary>
    public string FileName { get; }

    /// <summary>For the reader: the view shown last, to show again when none is open.</summary>
    public object? View { get; set; }

    private ViewerHost(IntPtr revitWindow, ViewerLook look, object file, string fileName, Func<object, bool> askForModel)
    {
        RevitFile = file;
        FileName = fileName;
        _revitWindow = revitWindow;
        _look = look;
        _askForModel = askForModel;
    }

    /// <summary>Brings the window forward, or starts it again if it stopped. Returns what went wrong, or null.</summary>
    public string? Show()
    {
        _tab?.Select();
        if (_program == null) return OpenAgain();
        if (_tab == null)
        {
            AllowSetForegroundWindow(_program.Id);
            _program.Send(ToViewer.Front);
        }
        return null;
    }

    /// <summary>Opens a window for a file and asks for its model.</summary>
    /// <param name="revitWindow">Revit's main window, whose view tabs to join.</param>
    /// <param name="askForModel">Asks Revit to read this file's model when it is next free; false if it cannot.</param>
    /// <returns>What went wrong, or null.</returns>
    public static string? Open(IntPtr revitWindow, ViewerLook look, object file, string fileName, Func<object, bool> askForModel)
    {
        var host = new ViewerHost(revitWindow, look, file, fileName, askForModel);
        if (host.StartProgram() is { } problem) return problem;
        Windows.Add(host);
        string why;
        if (TabGuard.LastRunCrashed()) why = "Revit did not close normally while Konstrui was a tab, so it opened as a separate window this time.";
        else if (host.OpenTab(out why)) why = "";
        if (host._tab == null) host.ShowSeparately();
        if (why.Length > 0) host.Status(why);
        host.AskForModel();
        return null;
    }

    // ---------- The program ----------

    /// <summary>Starts the window's program. Returns what went wrong, or null.</summary>
    private string? StartProgram()
    {
        var exe = Environment.GetEnvironmentVariable("KONSTRUI_VIEWER_EXE") is { Length: > 0 } given
            ? given : Path.Combine(Path.GetDirectoryName(typeof(ViewerHost).Assembly.Location)!, "viewer", "Konstrui.Viewer.exe");
        if (!File.Exists(exe)) return $"Konstrui's 3D window was not found at {exe}. Install the add-in again.";
        try
        {
            ViewerProgram? p = null;
            p = new ViewerProgram(exe, _look, Scaling(_revitWindow), CrashesByCard.Where(c => c.Value >= 2).Select(c => c.Key),
                (kind, text) => OnRevit(() => Heard(p!, kind, text)),
                ending =>
                {
                    _reading?.Cancel(); // at once: Revit's thread may be busy with that very read
                    OnRevit(() => Ended(p!, ending));
                });
            p.DrawLoads = loads => OnRevit(() => Heard(p, FromViewer.DrawLoads, "", loads));
            _program = p;
            CanAddLoads = false;
            _card = null;
            return null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            ViewerLog.Write("3D window did not start: " + ex);
            return "Konstrui's 3D window could not be started: " + ex.Message;
        }
    }

    private void OnRevit(Action action) => _revit.BeginInvoke(() => Guard.Run("3D window, Revit's side", action));

    private void Heard(ViewerProgram from, FromViewer kind, string text, FrameLoadings? loads = null)
    {
        if (from != _program || _closed) return;
        switch (kind)
        {
            case FromViewer.Card: _card = text; break;
            case FromViewer.SwitchPlace: SwitchPlace(); break;
            case FromViewer.Reload: AskForModel(); break;
            case FromViewer.Analyse or FromViewer.Select or FromViewer.Open:
            case FromViewer.DrawLoads when loads != null:
                Requested?.Invoke(this, kind, text, loads);
                break;
            // Going from tab to tab, and closing one, are the tabs' own affair and not among Revit's shortcuts.
            case FromViewer.Key when _tab != null && text is ("Ctrl+Tab" or "Ctrl+Shift+Tab"): _tab.GoToNext(back: text != "Ctrl+Tab"); break;
            case FromViewer.Key when _tab != null && text == "Ctrl+Fn4": Close(); break;
            case FromViewer.Key: KeyPressed?.Invoke(text); break;
            case FromViewer.Help: Process.Start(new ProcessStartInfo(Guide) { UseShellExecute = true }); break;
            case FromViewer.Left:
                // It is out of the tab: now the empty tab, and the space it sat in, can go.
                _program.InsideRevit = false;
                if (_moving) _tab?.Remove();
                _moving = false;
                _leaving?.LetGo();
                _leaving = null;
                break;
            case FromViewer.NotInside:
                _program.InsideRevit = false;
                _moving = true;
                _tab?.Remove();
                _moving = false;
                _leaving?.LetGo(); // it never got in
                _leaving = null;
                ShowSeparately();
                Status("Could not become a tab: " + text);
                break;
            case FromViewer.TestReply: TestReplied?.Invoke(text); break;
        }
    }

    private void Ended(ViewerProgram which, Ending ending)
    {
        if (which != _program) return;
        _program = null;
        // Nothing sits in them any more: the tab's space, or that of a tab already closed.
        _tab?.LetGo();
        _leaving?.LetGo();
        _leaving = null;
        if (_closed) return;
        if (ending.Normal)
        {
            // The user closed the separate window.
            Close();
            return;
        }
        if (_card != null) CrashesByCard[_card] = CrashesByCard.GetValueOrDefault(_card) + 1;
        var text = $"The reason: {ending.Describe()}.\nRevit can keep running. Any loads already added remain in the file.";
        _moving = false;
        if (_tab != null) _tab.ShowStopped(text, () => OpenAgain(), Close);
        else StoppedPage.ShowWindow(_revitWindow, _look, text, () => OpenAgain(), Close);
    }

    /// <summary>After a crash: a new program in the same place, and the model read again.</summary>
    private string? OpenAgain()
    {
        if (_closed || _program != null) return null;
        if (StartProgram() is { } problem)
        {
            _tab?.ShowStopped(problem, () => OpenAgain(), Close);
            return problem;
        }
        if (_tab != null) _tab.Fill(this, _revitWindow);
        else ShowSeparately();
        AskForModel();
        return null;
    }

    private void AskForModel()
    {
        if (!_askForModel(RevitFile)) Status("Revit is busy. Finish what it is doing, then press Reload.");
    }

    // ---------- A tab, or a separate window ----------

    /// <summary>Revit is about to tile its views (true) or bring them back to tabs (false).</summary>
    public void RevitArranges(bool tile) => _tab?.RevitArranges(tile);

    private bool OpenTab(out string why)
    {
        TabGuard.Opened();
        _tab = ViewTab.TryOpen(_revitWindow, this, _look, _title, FileName, out why);
        if (_tab == null) { TabGuard.Closed(); return false; }
        var tab = _tab;
        tab.Closed += () =>
        {
            if (_tab == tab) _tab = null;
            TabGuard.Closed();
            // The space inside is taken down only when the window has said it left, or its program has
            // ended: before that it would take the window down too, or make Revit wait for a stuck one.
            if (_program == null) tab.LetGo();
            else _leaving = tab;
            if (!_moving) Close();
        };
        return true;
    }

    private ViewTab? _leaving; // closed, but the window's program has not ended yet

    private void ShowSeparately()
    {
        if (_program == null) return;
        AllowSetForegroundWindow(_program.Id);
        _program.Send(ToViewer.Separate);
    }

    private void SwitchPlace()
    {
        if (_moving) return;
        if (_tab != null)
        {
            _moving = true; // until it says it has left
            ShowSeparately();
        }
        else if (!OpenTab(out var why)) Status("Could not become a tab: " + why);
    }

    // From the tab's frame.
    public void MoveInto(IntPtr box)
    {
        if (_program == null) return;
        _program.InsideRevit = true;
        _program.SendNumbers(ToViewer.Inside, box);
    }

    public void FillBox(int width, int height) => _program?.SendNumbers(ToViewer.Fill, width, height);
    public void SetHidden(bool hidden) => _program?.SendNumbers(ToViewer.Hidden, hidden ? 1 : 0);

    // ---------- The model ----------

    /// <summary>A fresh token for the next read. The last read, if still running, is cancelled, and so is this one when the window goes.</summary>
    public CancellationToken NewRead()
    {
        _reading?.Cancel();
        var now = new CancellationTokenSource();
        _reading = now;
        if (_program == null) now.Cancel();
        return now.Token;
    }

    public void Deliver(ViewerModel model)
    {
        _title = "Konstrui 3D: " + model.Title;
        _tab?.SetTitle(_title);
        _program?.Send(model);
    }

    public void Deliver(FrameInput frame)
    {
        FrameGiven = AnalysisState.PrintOf(frame);
        _program?.Send(frame);
    }
    public void FrameChanged()
    {
        if (CanAddLoads) _program?.Send(ToViewer.Stale);
        CanAddLoads = false;
    }
    public void AnalysisFailed(string message) => Deliver(FrameInput.Empty with { Problems = new[] { message } });

    public void Status(string message) => _program?.SendText(ToViewer.Message, message);
    public void Failed(string message) => _program?.SendText(ToViewer.Failed, message);

    // ---------- Closing ----------

    /// <summary>Closes the window and its tab. Does not wait: the program ends on its own time, or is ended.</summary>
    public void Close()
    {
        if (_closed) return;
        _closed = true;
        Windows.Remove(this);
        _reading?.Cancel();
        _program?.Close();
        _tab?.Remove();
    }

    /// <summary>For when Revit is closing: the tabs must be gone, and nothing left in them, before Revit takes its windows down.</summary>
    public static void CloseAllAtOnce()
    {
        foreach (var h in All) h._program?.Stop("Revit is closing"); // together, so the waits below overlap
        foreach (var h in All) h.CloseAtOnce();
    }

    private void CloseAtOnce()
    {
        var program = _program;
        _closed = true;
        Windows.Remove(this);
        _reading?.Cancel();
        program?.Stop("Revit is closing");
        var gone = program?.WaitForEnd(1500) ?? true;
        var tab = _tab ?? _leaving;
        _tab?.Remove();
        if (gone) tab?.LetGo();
    }

    /// <summary>Tests only: what the program answered to a test command.</summary>
    internal event Action<string>? TestReplied;

    /// <summary>Tests only (needs KONSTRUI_VIEWER_TEST_HOOKS=1).</summary>
    internal void Test(string command) => _program?.SendText(ToViewer.Test, command);

    // ---------- Windows ----------

    /// <summary>Revit's display scaling, which the window's program must share to sit inside it.</summary>
    private static string Scaling(IntPtr window)
    {
        var c = GetWindowDpiAwarenessContext(window);
        return AreDpiAwarenessContextsEqual(c, -4) ? "monitor2" : AreDpiAwarenessContextsEqual(c, -3) ? "monitor" : AreDpiAwarenessContextsEqual(c, -1) ? "unaware" : "system";
    }

    [DllImport("user32.dll")] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
    [DllImport("user32.dll")] private static extern bool AreDpiAwarenessContextsEqual(IntPtr a, IntPtr b);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);
}

/// <summary>
/// Remembers, in a small file, when Konstrui last did something to Revit's view tabs, and that Revit
/// is still alive since. If Revit ended within seconds of it, the tab may be to blame, and Konstrui
/// opens as a separate window once. If Revit went on for longer, or was simply ended, it does not.
/// </summary>
internal static class TabGuard
{
    private static readonly TimeSpan TooSoon = TimeSpan.FromSeconds(20);
    private static string Marker => Path.Combine(ViewerLog.Folder, $"view-tab-open-{Environment.ProcessId}.txt"); // each Revit has its own
    private static DispatcherTimer? _alive;
    private static int _tabs;
    private static bool _asked;

    /// <summary>Asked once in each Revit, before its first tab.</summary>
    public static bool LastRunCrashed()
    {
        if (_asked) return false;
        _asked = true;
        var crashed = false;
        try
        {
            if (!Directory.Exists(ViewerLog.Folder)) return false;
            foreach (var marker in Directory.GetFiles(ViewerLog.Folder, "view-tab-open*.txt"))
            {
                var lines = File.ReadAllLines(marker);
                // Another Revit that is still running is not a crash.
                if (lines.Length > 0 && int.TryParse(lines[0], out var id) && id != Environment.ProcessId && IsRevit(id)) continue;
                var alive = File.GetLastWriteTimeUtc(marker);
                File.Delete(marker);
                crashed |= lines.Length > 1 && long.TryParse(lines[1], out var acted) && alive - new DateTime(acted, DateTimeKind.Utc) < TooSoon;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { /* as if there were none */ }
        return crashed;
    }

    /// <summary>The tab is being opened. From now on, on Revit's thread, a sign of life every few seconds.</summary>
    public static void Opened()
    {
        _tabs++;
        Acting();
        if (_alive != null) return;
        _alive = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _alive.Tick += (_, _) => Quietly(() => { if (File.Exists(Marker)) File.SetLastWriteTimeUtc(Marker, DateTime.UtcNow); });
        _alive.Start();
    }

    /// <summary>Konstrui is about to change something about Revit's view tabs.</summary>
    public static void Acting() => Quietly(() =>
    {
        Directory.CreateDirectory(ViewerLog.Folder);
        File.WriteAllLines(Marker, new[] { Environment.ProcessId.ToString(), DateTime.UtcNow.Ticks.ToString() });
    });

    /// <summary>A tab has gone. After the last one there is nothing to remember.</summary>
    public static void Closed()
    {
        if (--_tabs > 0) return;
        _alive?.Stop();
        _alive = null;
        Quietly(() => File.Delete(Marker));
    }

    private static void Quietly(Action a)
    {
        try { a(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* go without */ }
    }

    private static bool IsRevit(int id)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(id); return p.ProcessName == "Revit"; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
    }
}

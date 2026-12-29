using System.Diagnostics;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// The analysis of each open file, and what of it shows where: in the pane beside Properties, in Revit's own views, and
/// in the file when it is kept. Follows the file: after an edit, an undo or a redo it looks whether the frame is still
/// the one that was analysed. Everything here runs on Revit's thread, and what changes the file goes through
/// <see cref="Ask"/>, so that it happens when Revit is free.
/// </summary>
internal static class Analyses
{
    public static readonly DockablePaneId PaneId = new(new Guid("3B1E7B62-0B2F-4A0E-8E0D-5C1C8B6D2A41"));
    public static readonly DockablePaneId MemberId = new(new Guid("3B1E7B62-0B2F-4A0E-8E0D-5C1C8B6D2A42"));

    /// <summary>One file's.</summary>
    private sealed class Held(Document file, AnalysisState state)
    {
        public readonly Document File = file;
        public readonly AnalysisState State = state;
        /// <summary>What is on show in which view, and under which forces.</summary>
        public (ElementId View, Shown What, (UnderKind Kind, string Name) Under)? Showing;
        public readonly Sections Sections = new();
        public readonly ReadingTime Reading = new();
        public AnalysisRun? Loads;
        /// <summary>How many steps Revit can redo: it forgets them at the next change to the file, also at one of ours.</summary>
        public int ToRedo;
        public bool ToldOfRedo;
    }

    private static readonly List<Held> Files = new();
    private static readonly Queue<(string What, Action<UIApplication> Do)> Waiting = new();
    private static ExternalEvent? _free;
    private static AnalysisPane? _pane;
    private static MemberPane? _member;
    private static bool _look, _selecting, _broughtOut;

    // ---------- Setting up ----------

    /// <summary>Puts the pane in Revit. While Revit starts, before any file is open: later it does not take one.</summary>
    public static void Start(UIControlledApplication application)
    {
        (_pane, _member) = (new AnalysisPane(), new MemberPane());
        application.RegisterDockablePane(PaneId, "Konstrui", new Provider(_pane, data =>
        {
            // A tab with Revit's Properties, there from the start but not in front.
            data.InitialState = new DockablePaneState { DockPosition = DockPosition.Tabbed, TabBehind = DockablePanes.BuiltInDockablePanes.PropertiesPalette };
            data.VisibleByDefault = true;
        }));
        application.RegisterDockablePane(MemberId, "Konstrui Member Detail", new Provider(_member, data =>
        {
            // Below the views, once there is something in it.
            data.InitialState = new DockablePaneState { DockPosition = DockPosition.Bottom, MinimumHeight = 210 };
            data.VisibleByDefault = false;
        }));
        Begin(_pane, _member);
        application.ViewActivated += (_, e) => Guard.Run("view changed", () => Follow(e.Document));
        application.SelectionChanged += (_, e) => Guard.Run("selection", () => Selected(e));
        application.ThemeChanged += (_, _) => Guard.Run("theme", Dress);
        application.ControlledApplication.DocumentChanged += (_, e) => Guard.Run("model changed", () => Edited(e.GetDocument(), e.Operation, e.GetTransactionNames().Count));
    }

    /// <summary>Everything but what only a starting Revit allows.</summary>
    internal static void Begin(AnalysisPane pane, MemberPane member)
    {
        (_pane, _member) = (pane, member);
        _free ??= ExternalEvent.Create(new Handler());
        pane.Asked += what => Ask(what, ui => Do(what, ui));
        pane.ShowAsked += (what, under) => Ask("show results", ui => { if (Front(ui) is { State.Report: { } r } h && r.Forces.Count > 0) Show(ui, h, what, r.Forces[Math.Clamp(under, 0, r.Forces.Count - 1)]); });
        pane.Picked += m => { member.Show(m, pane.Load); Ask("select", ui => Select(ui, m)); };
        pane.LoadChosen += member.Under;
        void Offer(int m) => Ask("sections", ui =>
        {
            if (Front(ui) is not { State: { Report: { } r, Frame: { } f } } h || m >= r.Members.Count) return;
            var revit = Dispatcher.CurrentDispatcher;
            var (now, choices) = h.Sections.For(h.File, f, r, m, () => revit.BeginInvoke(() => Offer(m))); // and again when Revit's library has been looked through
            member.Offer(m, now, choices);
        });
        member.SectionsAsked += Offer;
        member.ApplyAsked += (m, type, all) => Ask("changing a section", ui =>
        {
            if (Front(ui) is not { State: { Stage: Stage.Done, Frame: { } f } } h) throw new InvalidOperationException("The model has changed since the analysis. Run it again first.");
            var said = h.Sections.Apply(h.File, f, m, type, all);
            if (_look) Look(ui); // it is out of date now, which clears what was said before
            Tell(ui, said, false);
        });
        pane.LoadsAsked += amounts => Ask("loads", ui => AddLoads(ui, amounts));
        Dress();
    }

    private sealed class Provider(System.Windows.FrameworkElement pane, Action<DockablePaneProviderData> place) : IDockablePaneProvider
    {
        public void SetupDockablePane(DockablePaneProviderData data)
        {
            data.FrameworkElement = pane;
            place(data);
        }
    }

    private static bool Dark => UIThemeManager.CurrentTheme == UITheme.Dark;

    private static void Dress()
    {
        _pane?.Dress(Dark);
        _member?.Dress(Dark);
        Ribbon.Dress();
    }

    /// <summary>Does something when Revit is next free. If it goes wrong the user is told in the pane.</summary>
    public static void Ask(string what, Action<UIApplication> act)
    {
        Waiting.Enqueue((what, act));
        if (_free?.Raise() is not (ExternalEventRequest.Accepted or ExternalEventRequest.Pending)) ViewerLog.Write($"Revit did not take \"{what}\"");
    }

    private sealed class Handler : IExternalEventHandler
    {
        public string GetName() => "Konstrui: analysis";
        public void Execute(UIApplication ui)
        {
            while (Waiting.TryDequeue(out var w))
                try { w.Do(ui); }
                catch (Exception ex)
                {
                    ViewerLog.Write($"{w.What}: {ex}");
                    Guard.Run("telling", () => Tell(ui, ex.Message, true));
                }
            if (_look) Guard.Run("looking at the frame", () => Look(ui));
        }
    }

    /// <summary>In the pane, which is brought out for it: a box that must be answered would hold Revit up.</summary>
    private static void Tell(UIApplication ui, string message, bool wrong)
    {
        ShowPane(ui);
        _pane?.Say(message, wrong);
    }

    // ---------- The file in front ----------

    private static Held Of(Document file)
    {
        Files.RemoveAll(h => !h.File.IsValidObject);
        if (Files.FirstOrDefault(h => h.File.Equals(file)) is { } known) return known;
        var revit = Dispatcher.CurrentDispatcher;
        Held? held = null;
        // The words and the report come on other threads: they are taken on Revit's.
        var state = new AnalysisState((frame, say, done) =>
        {
            void OnRevit(Action a) => revit.BeginInvoke(() => Guard.Run("analysis", a));
            var run = new AnalysisRun(Program(), frame, words => OnRevit(() => say(words)), (report, why) => OnRevit(() => { done(report, why); Again(held!); }));
            return run.Stop;
        });
        held = new Held(file, state);
        Files.Add(held);
        return held;
    }

    /// <summary>The program that analyses: the 3D window's, which can do that without showing a window.</summary>
    private static string Program() => Environment.GetEnvironmentVariable("KONSTRUI_VIEWER_EXE") is { Length: > 0 } given ? given : Path.Combine(Path.GetDirectoryName(typeof(Analyses).Assembly.Location)!, "viewer", "Konstrui.Viewer.exe");

    private static Held? Front(UIApplication ui) => ui.ActiveUIDocument?.Document is { IsFamilyDocument: false } d ? Of(d) : null;

    private static void Follow(Document? file)
    {
        var state = file is { IsValidObject: true, IsFamilyDocument: false } ? Of(file).State : null;
        _pane?.Follow(state);
        _member?.Follow(state);
    }

    /// <summary>A file is closing: its analysis stops.</summary>
    public static void Forget(Document file)
    {
        foreach (var h in Files.Where(h => !h.File.IsValidObject || h.File.Equals(file)).ToArray())
        {
            h.State.Stop();
            h.Loads?.Stop();
            Files.Remove(h);
        }
        Follow(null);
    }

    public static void End()
    {
        foreach (var h in Files) { h.State.Stop(); h.Loads?.Stop(); }
        Files.Clear();
        Waiting.Clear();
        _look = false;
    }

    // ---------- What the buttons do ----------

    private static void Do(string what, UIApplication ui)
    {
        if (Front(ui) is not { } h) throw new InvalidOperationException("Open a Revit project first.");
        switch (what)
        {
            case "analyse": Analyse(ui, h); break;
            case "stop": h.State.Stop(); break;
            case "keep": Keep(ui, h); break;
            case "clear": Clear(h); break;
            case "explorer": Explorer(ui, h); break;
            case "member": ShowMember(ui); break;
            default: ui.PostCommand(RevitCommandId.LookupPostableCommandId(what switch { "Loads" => PostableCommand.Loads, "LoadCombinations" => PostableCommand.LoadCasesAndCombinations, "BoundaryConditions" => PostableCommand.BoundaryConditions, _ => throw new ArgumentException(what) })); break;
        }
    }

    public static void Analyse(UIApplication ui)
    {
        if (Front(ui) is not { } h) throw new InvalidOperationException("Open a Revit project first.");
        ShowPane(ui);
        Analyse(ui, h);
    }

    private static void Analyse(UIApplication ui, Held h)
    {
        Follow(h.File);
        h.State.Analyse(Read(h));
    }

    private static FrameInput Read(Held h)
    {
        var clock = Stopwatch.StartNew();
        var frame = FrameExport.Run(h.File);
        h.Reading.Took(clock.Elapsed);
        return frame;
    }

    public static void ShowPane(UIApplication ui) => Bring(ui, PaneId);

    public static void ShowMember(UIApplication ui)
    {
        Bring(ui, MemberId);
        // Once Revit has laid it out.
        if (_member is { } m && ui.MainWindowHandle is var revit) Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => Guard.Run("room for Member Detail", () => PaneRoom.Give(m, revit, 235)));
    }

    private static void Bring(UIApplication ui, DockablePaneId id)
    {
        if (DockablePane.PaneIsRegistered(id) && ui.GetDockablePane(id) is { } pane) pane.Show();
    }

    private const string NoResults = "Run the analysis first: there are no results of the model as it is now.";

    /// <summary>A button of the ribbon: as if the same one in the pane was pressed. Null takes everything off the view.</summary>
    public static void Press(UIApplication ui, Shown? what)
    {
        if (Front(ui) is not { } h) throw new InvalidOperationException("Open a Revit project first.");
        if (what is not { } w) { Clear(h); return; }
        if (h.State.Stage != Stage.Done) throw new InvalidOperationException(NoResults);
        Follow(h.File);
        _pane?.Press(w);
    }

    /// <summary>Analysis Settings, for the project in front. What is changed is saved in it, in one step to undo.</summary>
    public static void Set(UIApplication ui)
    {
        if (Front(ui) is not { } h) throw new InvalidOperationException("Open a Revit project first.");
        var now = SettingsStore.Read(h.File);
        var window = new SettingsWindow(now, Dark);
        _ = new System.Windows.Interop.WindowInteropHelper(window) { Owner = ui.MainWindowHandle };
        if (window.ShowDialog() == true && window.Result is { } set) Save(h.File, now, set);
    }

    internal static void Save(Document file, AnalysisSettings now, AnalysisSettings set)
    {
        if (set == now) return;
        using var t = new Transaction(file, "Konstrui: analysis settings");
        t.Start();
        SettingsStore.Write(file, set);
        if (set.Warning != now.Warning) ForceView.Warn(file, set.Warning);
        if (t.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit did not take the settings.");
    }

    private static ForceView.How How => new(_pane?.Numbers == true, _pane?.Scale ?? 1, _pane?.Only);

    private static void Show(UIApplication ui, Held h, Shown what, ForcesUnder under)
    {
        if (h.State is not { Stage: Stage.Done, Report: { } report, Frame: { } frame }) return;
        var view = ui.ActiveUIDocument.ActiveView;
        try
        {
            if (!ForceView.Suits(view)) throw new InvalidOperationException("Revit draws results in 3D views (not in perspective), plans, sections and elevations. Open one of those, then show them.");
            if (h.ToRedo > 0 && !h.ToldOfRedo && !ForceView.HasLook(h.File, what))
            {
                h.ToldOfRedo = true;
                Tell(ui, "Not drawn yet: the first drawing in a file adds Konstrui's look for results to it, and Revit then forgets what it could redo. Redo first if you want that back, or press again to draw.", false);
                return;
            }
            if (h.Showing is { } was && was.View != view.Id) Clear(h);
            var said = ForceView.Show(view, frame, report, under, what, How);
            h.Showing = (view.Id, what, (under.Kind, under.Name));
            ui.ActiveUIDocument.RefreshActiveView();
            if (said.Length > 0) Tell(ui, said, false);
            else _pane?.Say("", false);
        }
        finally { _pane?.Showing(h.Showing?.What); }
    }

    private static void Clear(Held h)
    {
        if (h.Showing is { } s && h.File.GetElement(s.View) is View v) { ForceView.Clear(v); new UIDocument(h.File).RefreshActiveView(); }
        h.Showing = null;
        _pane?.Showing(null);
    }

    /// <summary>What was on show, of the results as they are now: gone when they are out of date, back when they are not.</summary>
    private static void Again(Held h)
    {
        // The first results of the session bring Member Detail out, with the critical member. Closed, it stays closed.
        if (h.State.Stage == Stage.Done && !_broughtOut) { _broughtOut = true; Ask("member detail", ShowMember); }
        if (h.Showing is not { } s) return;
        Ask("showing results again", ui =>
        {
            if (h.File.GetElement(s.View) is not View v) { h.Showing = null; return; }
            if (h.State is not { Stage: Stage.Done, Report: { } r, Frame: { } f }) ForceView.Clear(v);
            else if (!ForceView.ShowAgain(v, f, r, r.Forces.FirstOrDefault(x => (x.Kind, x.Name) == s.Under) ?? r.Forces[0], s.What, How)) { h.Showing = null; _pane?.Showing(null); }
            ui.ActiveUIDocument?.RefreshActiveView();
        });
    }

    public static void Keep(UIApplication ui) => Keep(ui, Front(ui) ?? throw new InvalidOperationException("Open a Revit project first."));

    /// <summary>Writes the results into the file, in one step that Undo takes back.</summary>
    private static void Keep(UIApplication ui, Held h)
    {
        if (h.State is not { Stage: Stage.Done, Report: { } report, Frame: { } frame }) throw new InvalidOperationException(NoResults);
        using var t = new Transaction(h.File, "Konstrui: store results");
        t.Start();
        var store = ResultsStore.Find();
        store?.Keep(h.File, frame, report);
        if (store != null) ExplorerLooks.Set(h.File, _pane?.Numbers == true);
        var left = MemberUse.Keep(h.File, frame, report);
        if (t.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit did not take the results.");
        var words = $"Results stored. See \"{MemberUse.View}\" and \"{MemberUse.Schedule}\" in the Project Browser{(store == null ? ". This Revit runs without its Results Explorer, so the diagrams were not stored" : ", and Analyze > Results Explorer. Tick one kind of result there at a time: it is slow to draw several together")}.";
        if (left.Count > 0) words += $" {left.Count} members could not be written, as when a colleague has them: {string.Join(", ", left.Take(5))}{(left.Count > 5 ? "\u2026" : "")}.";
        Tell(ui, words, false);
    }

    /// <summary>Revit's Results Explorer reads what is kept in the file: keep it first if that is not done.</summary>
    private static void Explorer(UIApplication ui, Held h)
    {
        if (h.State.Stage == Stage.Done) Keep(ui, h);
        // Revit's own button, pressed as from the ribbon. Autodesk ships it as an add-in, which cannot be asked for by a command of Revit's.
        const string button = "CustomCtrl_%CustomCtrl_%Analyze%Structural Analysis%ResultsExplorer";
        var press = Type.GetType("UIFrameworkServices.ExternalCommandHelper, UIFrameworkServices")?.GetMethod("executeExternalCommand", new[] { typeof(string) });
        if (press == null) throw new InvalidOperationException("The results are in the file. Open them with Results Explorer on Revit's Analyze tab.");
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => Guard.Run("Results Explorer", () => press.Invoke(null, new object[] { button })));
    }

    /// <summary>Has the loads worked out that the file lacks, draws them as Revit's own, and analyses the frame with them.</summary>
    private static void AddLoads(UIApplication ui, double[] amounts)
    {
        if (Front(ui) is not { State.Stage: Stage.Done } h) return;
        var revit = Dispatcher.CurrentDispatcher;
        h.Loads?.Stop();
        h.Loads = AnalysisRun.Propose(Program(), Read(h), amounts, (loads, why) => revit.BeginInvoke(() => Ask("drawing the loads", u =>
        {
            h.Loads = null;
            if (loads == null) throw new InvalidOperationException(why);
            if (!h.File.IsValidObject) return;
            RevitLoads.Draw(h.File, loads);
            Analyse(u, h);
        })));
    }

    // ---------- Keeping in step with Revit ----------

    private static void Select(UIApplication ui, int member)
    {
        if (Front(ui) is not { State.Frame: { } frame } h || member >= frame.Members.Count) return;
        var m = frame.Members[member];
        // The real one, which is what Properties is for; the analytical one where that is all that shows in this view.
        var ids = new[] { m.Physical, m.Element }.Where(id => id != 0).Select(id => new ElementId(id)).Where(id => h.File.GetElement(id) != null).ToList();
        var there = ids.FirstOrDefault(id => !new FilteredElementCollector(h.File, ui.ActiveUIDocument.ActiveView.Id).WherePasses(new ElementIdSetFilter(new[] { id })).Any() == false) ?? ids.FirstOrDefault();
        if (there == null) return;
        _selecting = true;
        try { ui.ActiveUIDocument.Selection.SetElementIds(new[] { there }); }
        finally { _selecting = false; }
    }

    private static void Selected(SelectionChangedEventArgs e)
    {
        if (_selecting || _pane == null || Files.FirstOrDefault(h => h.File.IsValidObject && h.File.Equals(e.GetDocument())) is not { State.Frame: { } frame }) return;
        if (e.GetSelectedElements() is not { Count: 1 } one) return;
        var id = one.First().Value;
        var at = Enumerable.Range(0, frame.Members.Count).FirstOrDefault(i => frame.Members[i].Physical == id || frame.Members[i].Element == id, -1);
        if (at < 0) return;
        _pane.Pick(at);
        _member?.Show(at, _pane.Load);
    }

    /// <summary>The file changed, by the user, an undo or anything else. Nothing may be done here but note it.</summary>
    private static void Edited(Document file, UndoOperation how, int steps)
    {
        if (Files.FirstOrDefault(h => h.File.IsValidObject && h.File.Equals(file)) is not { } h) return;
        h.ToRedo = how switch { UndoOperation.TransactionUndone => h.ToRedo + steps, UndoOperation.TransactionRedone => Math.Max(0, h.ToRedo - steps), UndoOperation.TransactionCommitted => 0, _ => h.ToRedo };
        h.ToldOfRedo = false;
        h.Sections.Forget();
        if (how != UndoOperation.TransactionCommitted) _pane?.Say("", false); // such as "Results stored", when that is what was undone
        if (h.State.Stage == Stage.Nothing) return;
        _look = true;
        _free?.Raise();
    }

    private static void Look(UIApplication ui)
    {
        _look = false;
        foreach (var h in Files.Where(h => h.File.IsValidObject && h.State.Stage is Stage.Done or Stage.OutOfDate or Stage.Working or Stage.Problem))
        {
            var was = (h.State.Stage, h.State.Report);
            if (h.Reading.TooLong) h.State.FileMayHaveChanged();
            else
                try { h.State.FileIs(Read(h)); }
                catch (Exception ex) { ViewerLog.Write($"looking at the frame: {ex}"); h.State.FileMayHaveChanged(); } // what can't be read is not what was analysed
            if (h.State is { Stage: Stage.OutOfDate, Settings.RunAfterChange: true } && !h.Reading.TooLong) { Analyse(ui, h); continue; }
            if (was != (h.State.Stage, h.State.Report) || h is { State.Stage: Stage.Done, Showing: { } s } && !ForceView.HasLook(h.File, s.What)) Again(h); // an undo can take the look out as well
        }
    }
}

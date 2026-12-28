using System.Diagnostics;
using System.Reflection;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// The add-in: its buttons on Revit's Analyze tab, and the 3D windows. Each open Revit file has a 3D window of its
/// own, as it has views of its own. The analysis is in <see cref="Analyses"/>. Everything here runs on Revit's thread.
/// </summary>
public sealed class App : IExternalApplication
{
    private static ExternalEvent? _readEvent, _commandEvent;
    private static RevitCommandId? _toRun;
    private sealed record Request(ViewerHost Host, FromViewer Kind, string Text = "", FrameLoadings? Loads = null);
    private static readonly List<Request> Waiting = new();
    private static readonly Dictionary<int, ViewerHost> Closing = new();

    public Result OnStartup(UIControlledApplication application)
    {
        Buttons(application);
        Analyses.Start(application);
        StartRequests();
        application.ControlledApplication.DocumentChanged += (_, e) => Guard.Run("model changed", () => { if (WindowOf(e.GetDocument()) is { CanAddLoads: true } h) LookFor(h); });
        // Tile Views and Tab Views arrange only Revit's own views: hear them, so the tab can follow. The commands themselves are left alone.
        Hear(application, PostableCommand.TileViews, () => { foreach (var h in ViewerHost.All) h.RevitArranges(tile: true); });
        Hear(application, PostableCommand.TabViews, () => { foreach (var h in ViewerHost.All) h.RevitArranges(tile: false); });
        Guard.Run("Revit's shortcuts", () => HearKeys(application));
        // Take Konstrui's tabs away before Revit saves its layout and closes, and each with its file.
        application.ApplicationClosing += (_, _) => Guard.Run("Revit closing", ViewerHost.CloseAllAtOnce);
        application.ControlledApplication.DocumentClosing += (_, e) => Guard.Run("file closing", () => { if (WindowOf(e.Document) is { } h) Closing[e.DocumentId] = h; });
        application.ControlledApplication.DocumentClosed += (_, e) => Guard.Run("file closed", () =>
        {
            if (Closing.Remove(e.DocumentId, out var h) && e.Status == RevitAPIEventStatus.Succeeded) h.Close();
        });
        application.ControlledApplication.DocumentClosing += (_, e) => Guard.Run("file closing", () => Analyses.Forget(e.Document));
        return Result.Succeeded;
    }

    /// <summary>One group on Revit's own Analyze tab, beside Revit's loads, supports and Results Explorer.</summary>
    private static void Buttons(UIControlledApplication application)
    {
        var panel = application.CreateRibbonPanel(Tab.Analyze, "Konstrui");
        var dll = Assembly.GetExecutingAssembly().Location;
        PushButtonData Button<T>(string text, string tip) where T : IExternalCommand => new("Konstrui" + typeof(T).Name, text, dll, typeof(T).FullName) { ToolTip = tip };
        void Picture(RibbonButton? b, string name) { if (b != null) (b.LargeImage, b.Image) = (Pictures.Of(name, 32), Pictures.Of(name, 16)); }
        Picture(panel.AddItem(Button<AnalyseCommand>("Analyse", "Reads the steel frame, its loads and combinations from Revit, works out the forces and checks every member. The answer is in the Konstrui pane, beside Properties.")) as RibbonButton, "analyse");
        var show = (PulldownButton)panel.AddItem(new PulldownButtonData("KonstruiShow", "Show") { ToolTip = "Draws the results in the Revit view in front. The first time in a file this adds the look of its drawings, as one step to undo. After that it changes nothing." });
        Picture(show, "show");
        foreach (var one in new[]
        {
            Button<ShowUse>("How hard each member works", "How much of its strength each member uses, in per cent."), Button<ShowBending>("Bending moment", "On the side it pulls."), Button<ShowShear>("Shear force", ""),
            Button<ShowAxial>("Axial force", "Tension red, compression blue."), Button<ShowSideBending>("Sideways bending moment", ""), Button<ShowMovement>("Movement down", "How far everything moves down."),
        }) show.AddPushButton(one);
        show.AddSeparator();
        show.AddPushButton(Button<ShowNothing>("Clear", "Takes the results off the view."));
        foreach (var item in panel.AddStackedItems(Button<KeepCommand>("Keep results", "Writes the results into the file: Revit's Results Explorer draws them, and a schedule and a coloured 3D view list them. One step to undo."),
            Button<PaneCommand>("Konstrui pane", "Shows the pane with the results, beside Properties.")))
            Picture(item as RibbonButton, item.Name.Contains("Keep") ? "keep" : "pane");
        Picture(panel.AddItem(Button<OpenWindowCommand>("3D window", "Opens Konstrui's own 3D window, for what Revit cannot show: how the building moves and sways.")) as RibbonButton, "window");
    }

    /// <summary>Makes Revit's shortcuts for its window commands work while the 3D window has the keyboard.</summary>
    private static void HearKeys(UIControlledApplication application)
    {
        var commands = new[] { (PostableCommand.TileViews, "WT"), (PostableCommand.TabViews, "TW"), (PostableCommand.CloseInactiveViews, "") }
            .Select(c => (Id: RevitCommandId.LookupPostableCommandId(c.Item1), Usual: c.Item2)).Where(c => c.Id != null).ToArray();
        var shortcuts = new WindowShortcuts(Path.Combine(application.ControlledApplication.CurrentUsersDataFolderPath, "KeyboardShortcuts.xml"), commands.Select(c => (c.Id.Name, c.Usual)));
        _commandEvent = ExternalEvent.Create(new CommandHandler());
        ViewerHost.KeyPressed = key =>
        {
            if (shortcuts.Press(key) is not { } name) return;
            _toRun = commands.First(c => c.Id.Name == name).Id;
            _commandEvent?.Raise();
        };
    }

    /// <summary>Starts the command whose shortcut was typed, as if it had been typed in Revit.</summary>
    internal static void RunCommand(UIApplication ui)
    {
        var command = _toRun;
        _toRun = null;
        if (command != null && ui.CanPostCommand(command)) ui.PostCommand(command);
    }

    private static void Hear(UIControlledApplication application, PostableCommand command, Action before) => Guard.Run("hearing " + command, () =>
    {
        var id = RevitCommandId.LookupPostableCommandId(command);
        if (id is { CanHaveBinding: true }) application.CreateAddInCommandBinding(id).BeforeExecuted += (_, _) => Guard.Run(command.ToString(), before);
    });

    public Result OnShutdown(UIControlledApplication application)
    {
        Guard.Run("Revit closing", ViewerHost.CloseAllAtOnce);
        Guard.Run("Revit closing", Analyses.End);
        ViewerHost.KeyPressed = null;
        ViewerHost.Requested = null;
        Waiting.Clear();
        _readEvent?.Dispose();
        _commandEvent?.Dispose();
        _readEvent = _commandEvent = null;
        return Result.Succeeded;
    }

    /// <summary>The 3D window of a file, if it has one.</summary>
    internal static ViewerHost? WindowOf(Document file) =>
        ViewerHost.All.FirstOrDefault(h => h.RevitFile is Document { IsValidObject: true } d && d.Equals(file));

    internal static void StartRequests()
    {
        _readEvent = ExternalEvent.Create(new ReadHandler());
        ViewerHost.Requested = (host, kind, text, loads) =>
        {
            if (!Enqueue(new(host, kind, text, loads))) Report(host, kind, "Revit is busy. Finish the current command and try again.");
        };
    }

    internal static bool AskForModel(object file) => file is Document doc && WindowOf(doc) is { } host && Enqueue(new(host, FromViewer.Reload));

    private static bool Enqueue(Request request)
    {
        if (_readEvent?.Raise() is not (ExternalEventRequest.Accepted or ExternalEventRequest.Pending)) return false;
        if (request.Kind is FromViewer.Reload or FromViewer.Analyse) Waiting.RemoveAll(r => r.Host == request.Host && r.Kind == request.Kind);
        Waiting.Add(request);
        return true;
    }

    /// <summary>After an edit, once Revit is free: the window's results stand unless the edit changed the frame they are of.</summary>
    private static void LookFor(ViewerHost host)
    {
        if (!Looking.Add(host)) return; // asked for already
        Analyses.Ask("looking at the frame for the 3D window", _ =>
        {
            Looking.Remove(host);
            if (host.CanAddLoads && host.RevitFile is Document { IsValidObject: true } file && !IsStill(host, file)) host.FrameChanged();
        });
    }

    private static bool IsStill(ViewerHost host, Document file)
    {
        if (host.FrameReadIn > Analyses.Quick) return false; // too big to look after every edit
        try { return AnalysisState.PrintOf(ReadFrame(host, file)) == host.FrameGiven; }
        catch (Exception ex) { ViewerLog.Write($"looking at the frame for the 3D window: {ex}"); return false; } // what can't be read is not what was analysed
    }

    private static FrameInput ReadFrame(ViewerHost host, Document file)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try { return FrameExport.Run(file); }
        finally { host.FrameReadIn = clock.Elapsed; }
    }

    private static readonly HashSet<ViewerHost> Looking = new();

    private static void Report(ViewerHost host, FromViewer kind, string message)
    {
        if (kind is FromViewer.Analyse or FromViewer.DrawLoads) host.AnalysisFailed(message);
        else host.Status(message);
    }

    internal static void ReadWaiting(UIApplication ui)
    {
        var requests = Waiting.ToArray();
        Waiting.Clear();
        foreach (var (host, kind, text, loads) in requests)
        {
            if (host.RevitFile is not Document { IsValidObject: true } doc || WindowOf(doc) != host) continue;
            try
            {
                if (kind == FromViewer.Reload) { ReadInto(host, doc, ui); continue; }
                if (ui.ActiveUIDocument is not { } active || !active.Document.Equals(doc))
                {
                    Report(host, kind, $"Make {host.FileName} active in Revit and try again.");
                    continue;
                }
                switch (kind)
                {
                    case FromViewer.DrawLoads:
                        if (!host.CanAddLoads || loads == null)
                        {
                            host.AnalysisFailed("The model changed. Press Analyse again before adding loads.");
                            break;
                        }
                        host.CanAddLoads = false;
                        RevitLoads.Draw(doc, loads);
                        goto case FromViewer.Analyse;
                    case FromViewer.Analyse:
                        host.Deliver(ReadFrame(host, doc));
                        host.CanAddLoads = true;
                        break;
                    case FromViewer.Select:
                        var ids = text.Split(',').Select(id => new ElementId(long.Parse(id))).Where(id => doc.GetElement(id) != null).ToList();
                        active.Selection.SetElementIds(ids);
                        break;
                    case FromViewer.Open:
                        var command = RevitCommandId.LookupPostableCommandId(text switch
                        {
                            "Loads" => PostableCommand.Loads,
                            "LoadCombinations" => PostableCommand.LoadCasesAndCombinations,
                            "BoundaryConditions" => PostableCommand.BoundaryConditions,
                            _ => throw new ArgumentException("Unknown Revit command.")
                        });
                        if (ui.CanPostCommand(command)) ui.PostCommand(command);
                        else host.Status($"Revit cannot open {text} in the active view.");
                        break;
                }
            }
            catch (Exception ex)
            {
                ViewerLog.Write($"Revit {kind}: {ex}");
                Report(host, kind, $"Revit could not complete {kind}. {ex.Message}");
            }
        }
    }

    /// <summary>Reads a file's model and hands it to its window. The file need not be the one in front.</summary>
    private static void ReadInto(ViewerHost host, Document doc, UIApplication ui)
    {
        var front = ui.ActiveUIDocument;
        var view = SceneExport.PickView(doc, front != null && front.Document.Equals(doc) ? front.ActiveView : null, host.View as ElementId);
        if (view == null)
        {
            var mesh = AnalyticalExport.Run(doc, out var details);
            host.Deliver(new ViewerModel("Analytical model", TimeSpan.Zero, details + " Open a 3D view and reload to see the building.",
                new SceneBuilder().Build(), mesh) { File = host.FileName });
            return;
        }
        host.View = view.Id;
        var cancel = host.NewRead();
        host.Status($"Reading \"{view.Name}\" from Revit…");
        try
        {
            var clock = Stopwatch.StartNew();
            var scene = SceneExport.Run(doc, view, cancel, out var sceneNotes, out var around);
            if (cancel.IsCancellationRequested) return;
            var analytical = AnalyticalExport.Run(doc, out var analyticalNotes);
            var notes = string.Join(" ", new[] { sceneNotes, analyticalNotes }.Where(s => s.Length > 0));
            host.Deliver(new ViewerModel(view.Name, clock.Elapsed, notes, scene, analytical, SceneExport.LookOf(doc, view)) { File = host.FileName, Views = SceneExport.Views(doc), Around = around });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // Whatever it is, it stays here: a model that cannot be read must not trouble Revit.
            ViewerLog.Write("reading the model: " + ex);
            host.Failed("Konstrui could not read the model: " + ex.Message);
        }
    }
}

/// <summary>Opens the 3D window of the file in front (or brings it forward) and reads the model into it.</summary>
[Transaction(TransactionMode.ReadOnly)]
public sealed class OpenWindowCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
        Open(commandData.Application, ref message);

    private static Result Open(UIApplication ui, ref string message)
    {
        try
        {
            if (ui.ActiveUIDocument?.Document is not { } doc) { message = "Open a Revit model first."; return Result.Failed; }
            var problem = App.WindowOf(doc) is { } open ? open.Show() : ViewerHost.Open(ui.MainWindowHandle, LookOf(ui), doc, doc.PathName.Length > 0 ? Path.GetFileName(doc.PathName) : doc.Title, App.AskForModel);
            if (problem == null) return Result.Succeeded;
            message = problem;
        }
        catch (Exception ex)
        {
            ViewerLog.Write("opening the 3D window: " + ex);
            message = "The 3D window could not be opened: " + ex.Message;
        }
        return Result.Failed;
    }

    private static ViewerLook LookOf(UIApplication ui)
    {
        var c = ui.Application.BackgroundColor;
        var dark = UIThemeManager.CurrentTheme == UITheme.Dark;
        return c is { IsValid: true } ? new ViewerLook(c.Red, c.Green, c.Blue, dark) : ViewerLook.Default with { Dark = dark };
    }
}

/// <summary>A button on the ribbon that has the analysis do something. What goes wrong is said in the pane or, before there is one, by Revit.</summary>
public abstract class AnalysisCommand : IExternalCommand
{
    internal abstract void Do(UIApplication ui);

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        try { Do(commandData.Application); return Result.Succeeded; }
        catch (Exception ex)
        {
            if (ex is not InvalidOperationException) ViewerLog.Write(GetType().Name + ": " + ex);
            message = ex.Message;
            return Result.Failed;
        }
    }
}

[Transaction(TransactionMode.Manual)] public sealed class AnalyseCommand : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Analyse(ui); }
[Transaction(TransactionMode.Manual)] public sealed class KeepCommand : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Keep(ui); }
[Transaction(TransactionMode.Manual)] public sealed class PaneCommand : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.ShowPane(ui); }
[Transaction(TransactionMode.Manual)] public sealed class ShowUse : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Show(ui, Shown.Use); }
[Transaction(TransactionMode.Manual)] public sealed class ShowBending : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Show(ui, Shown.Bending); }
[Transaction(TransactionMode.Manual)] public sealed class ShowShear : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Show(ui, Shown.Shear); }
[Transaction(TransactionMode.Manual)] public sealed class ShowAxial : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Show(ui, Shown.Axial); }
[Transaction(TransactionMode.Manual)] public sealed class ShowSideBending : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Show(ui, Shown.SideBending); }
[Transaction(TransactionMode.Manual)] public sealed class ShowMovement : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Show(ui, Shown.Movement); }
[Transaction(TransactionMode.Manual)] public sealed class ShowNothing : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Show(ui, null); }

/// <summary>Reads the model into the window when Revit is free: after it opens, and on "Reload from Revit".</summary>
internal sealed class ReadHandler : IExternalEventHandler
{
    public void Execute(UIApplication app) => Guard.Run("reading the models", () => App.ReadWaiting(app));

    public string GetName() => "Konstrui: read the model into the 3D window";
}

/// <summary>Runs a window command of Revit's when Revit is free, after its shortcut was typed in the 3D window.</summary>
internal sealed class CommandHandler : IExternalEventHandler
{
    public void Execute(UIApplication app) => Guard.Run("a shortcut", () => App.RunCommand(app));

    public string GetName() => "Konstrui: a shortcut typed in the 3D window";
}

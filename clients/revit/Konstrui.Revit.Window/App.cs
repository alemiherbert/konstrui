using System.Diagnostics;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// The add-in: its tab on the ribbon (<see cref="Ribbon"/>), and the 3D windows. Each open Revit file has a 3D window of its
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
        Ribbon.Make(application);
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
        if (host.Reading.TooLong) return false; // too big to look after every edit
        try { return AnalysisState.PrintOf(ReadFrame(host, file)) == host.FrameGiven; }
        catch (Exception ex) { ViewerLog.Write($"looking at the frame for the 3D window: {ex}"); return false; } // what can't be read is not what was analysed
    }

    private static FrameInput ReadFrame(ViewerHost host, Document file)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try { return FrameExport.Run(file); }
        finally { host.Reading.Took(clock.Elapsed); }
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
                            host.AnalysisFailed("The model changed. Run the analysis again before adding loads.");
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

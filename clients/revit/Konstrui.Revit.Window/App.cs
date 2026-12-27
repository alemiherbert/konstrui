using System.Diagnostics;
using System.Reflection;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// The add-in: a "3D window" button on the Konstrui tab, and the event that rereads the model. Each open
/// Revit file has a 3D window of its own, as it has views of its own. Everything here runs on Revit's thread.
/// </summary>
public sealed class App : IExternalApplication
{
    private static ExternalEvent? _readEvent, _commandEvent;
    private static RevitCommandId? _toRun;
    private static readonly List<Document> ToRead = new();
    private static readonly Dictionary<int, ViewerHost> Closing = new();

    public Result OnStartup(UIControlledApplication application)
    {
        const string tab = "Konstrui";
        try { application.CreateRibbonTab(tab); } catch (Autodesk.Revit.Exceptions.ArgumentException) { /* another Konstrui add-in made it */ }
        var panel = application.CreateRibbonPanel(tab, "3D window");
        var dll = Assembly.GetExecutingAssembly().Location;
        if (panel.AddItem(new PushButtonData("KonstruiOpenWindow", "3D\nwindow", dll, typeof(OpenWindowCommand).FullName)) is PushButton b)
            b.ToolTip = "Opens Konstrui's own 3D window with the building and its analytical model, drawn on the graphics card.";
        _readEvent = ExternalEvent.Create(new ReadHandler());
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
        ViewerHost.KeyPressed = null;
        _readEvent?.Dispose();
        _commandEvent?.Dispose();
        _readEvent = _commandEvent = null;
        return Result.Succeeded;
    }

    /// <summary>The 3D window of a file, if it has one.</summary>
    internal static ViewerHost? WindowOf(Document file) =>
        ViewerHost.All.FirstOrDefault(h => h.RevitFile is Document { IsValidObject: true } d && d.Equals(file));

    /// <summary>Has a file's model read into its window when Revit is next free. False if Revit does not take the request.</summary>
    internal static bool AskForModel(object file)
    {
        if (file is not Document { IsValidObject: true } doc) return false;
        if (!ToRead.Contains(doc)) ToRead.Add(doc);
        return _readEvent?.Raise() is ExternalEventRequest.Accepted or ExternalEventRequest.Pending;
    }

    internal static void ReadWaiting(UIApplication ui)
    {
        var files = ToRead.ToArray();
        ToRead.Clear();
        foreach (var f in files)
            if (f.IsValidObject && WindowOf(f) is { } host) Guard.Run("reading the model", () => ReadInto(host, f, ui));
    }

    /// <summary>Reads a file's model and hands it to its window. The file need not be the one in front.</summary>
    private static void ReadInto(ViewerHost host, Document doc, UIApplication ui)
    {
        var front = ui.ActiveUIDocument;
        var view = SceneExport.PickView(doc, front != null && front.Document.Equals(doc) ? front.ActiveView : null, host.View as ElementId);
        if (view == null) { host.Failed("Open a 3D view in Revit (or keep the default {3D} view) so Konstrui knows what to show."); return; }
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
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        try
        {
            var ui = commandData.Application;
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

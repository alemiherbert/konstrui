using System.Diagnostics;
using System.Reflection;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>The add-in: a "3D window" button on the Konstrui tab, and the event that rereads the model.</summary>
public sealed class App : IExternalApplication
{
    private static ExternalEvent? _readEvent;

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
        Hear(application, PostableCommand.TileViews, () => ViewerHost.Current?.RevitArranges(tile: true));
        Hear(application, PostableCommand.TabViews, () => ViewerHost.Current?.RevitArranges(tile: false));
        // Take Konstrui's tab away before Revit saves its layout and closes, and with the last model.
        application.ApplicationClosing += (_, _) => Guard.Run("Revit closing", () => ViewerHost.Current?.CloseAtOnce());
        application.ControlledApplication.DocumentClosed += (sender, _) => Guard.Run("model closed", () =>
        {
            if (sender is Autodesk.Revit.ApplicationServices.Application { Documents.IsEmpty: true } && ViewerHost.Current is { InTab: true } host) host.Close();
        });
        return Result.Succeeded;
    }

    private static void Hear(UIControlledApplication application, PostableCommand command, Action before) => Guard.Run("hearing " + command, () =>
    {
        var id = RevitCommandId.LookupPostableCommandId(command);
        if (id is { CanHaveBinding: true }) application.CreateAddInCommandBinding(id).BeforeExecuted += (_, _) => Guard.Run(command.ToString(), before);
    });

    public Result OnShutdown(UIControlledApplication application)
    {
        Guard.Run("Revit closing", () => ViewerHost.Current?.CloseAtOnce());
        _readEvent?.Dispose();
        _readEvent = null;
        return Result.Succeeded;
    }

    /// <summary>Has the model read into the window when Revit is next free. False if Revit does not take the request.</summary>
    internal static bool AskForModel() => _readEvent?.Raise() is ExternalEventRequest.Accepted or ExternalEventRequest.Pending;

    /// <summary>Reads the open model and hands it to the window. Must run on Revit's thread.</summary>
    internal static void ReadInto(ViewerHost host, UIApplication ui)
    {
        var uidoc = ui.ActiveUIDocument;
        if (uidoc == null) { host.Failed("Open a Revit model first."); return; }
        var doc = uidoc.Document;
        var view = SceneExport.PickView(doc, uidoc.ActiveView);
        if (view == null) { host.Failed("Open a 3D view in Revit (or keep the default {3D} view) so Konstrui knows what to show."); return; }
        var cancel = host.NewRead();
        host.Status($"Reading \"{view.Name}\" from Revit…");
        try
        {
            var clock = Stopwatch.StartNew();
            var scene = SceneExport.Run(doc, view, cancel, out var sceneNotes);
            if (cancel.IsCancellationRequested) return;
            var analytical = AnalyticalExport.Run(doc, out var analyticalNotes);
            var notes = string.Join(" ", new[] { sceneNotes, analyticalNotes }.Where(s => s.Length > 0));
            host.Deliver(new ViewerModel(view.Name, clock.Elapsed, notes, scene, analytical));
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

/// <summary>Opens the window (or brings it forward) and reads the model into it.</summary>
[Transaction(TransactionMode.ReadOnly)]
public sealed class OpenWindowCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        try
        {
            var ui = commandData.Application;
            if (ViewerHost.OpenOrShow(ui.MainWindowHandle, LookOf(ui), App.AskForModel) is not { } problem) return Result.Succeeded;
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
    public void Execute(UIApplication app)
    {
        if (ViewerHost.Current is { } host) Guard.Run("reading the model", () => App.ReadInto(host, app));
    }

    public string GetName() => "Konstrui: read the model into the 3D window";
}

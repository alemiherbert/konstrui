using System.Diagnostics;
using System.Reflection;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Konstrui.Revit.Window;

/// <summary>The add-in: a "3D window" button on the Konstrui tab, and the event that rereads the model.</summary>
public sealed class App : IExternalApplication
{
    internal static ExternalEvent? ReloadEvent { get; private set; }

    public Result OnStartup(UIControlledApplication application)
    {
        const string tab = "Konstrui";
        try { application.CreateRibbonTab(tab); } catch (Autodesk.Revit.Exceptions.ArgumentException) { /* another Konstrui add-in made it */ }
        var panel = application.CreateRibbonPanel(tab, "3D window");
        var dll = Assembly.GetExecutingAssembly().Location;
        if (panel.AddItem(new PushButtonData("KonstruiOpenWindow", "3D\nwindow", dll, typeof(OpenWindowCommand).FullName)) is PushButton b)
            b.ToolTip = "Opens Konstrui's own 3D window with the building and its analytical model, drawn on the graphics card.";
        ReloadEvent = ExternalEvent.Create(new ReloadHandler());
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        ViewerHost.Current?.Close();
        ReloadEvent?.Dispose();
        ReloadEvent = null;
        return Result.Succeeded;
    }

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
            host.Deliver(new Snapshot($"{doc.Title}: {view.Name}", scene, analytical, clock.Elapsed, notes));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ApplicationException or InvalidOperationException or ArgumentException or OutOfMemoryException)
        {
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
        var opened = ViewerHost.OpenOrShow();
        var host = ViewerHost.Current;
        if (host == null) { message = "The 3D window could not be opened."; return Result.Failed; }
        // A window that was already open keeps its model until "Reload from Revit" is pressed.
        if (opened) App.ReadInto(host, commandData.Application);
        return Result.Succeeded;
    }
}

/// <summary>Runs when the window's "Reload from Revit" button raises the event.</summary>
internal sealed class ReloadHandler : IExternalEventHandler
{
    public void Execute(UIApplication app)
    {
        var host = ViewerHost.Current;
        if (host != null) App.ReadInto(host, app);
    }

    public string GetName() => "Konstrui: read the model into the 3D window";
}

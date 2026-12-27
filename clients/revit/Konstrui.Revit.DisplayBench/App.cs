using System.Reflection;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using Konstrui.Display.Gpu;

namespace Konstrui.Revit.DisplayBench;

/// <summary>
/// The add-in: a Konstrui ribbon tab, the DirectContext3D server, and an idle-time driver that
/// keeps animations and the speed test moving.
/// </summary>
public sealed class App : IExternalApplication
{
    internal static App? Instance { get; private set; }

    internal MeshServer Server { get; } = new();
    internal BenchRunner? Bench { get; private set; }
    internal string RevitVersion { get; private set; } = "";
    private bool _idlingHooked;
    private UIControlledApplication? _app;

    public Result OnStartup(UIControlledApplication application)
    {
        Instance = this;
        _app = application;
        RevitVersion = $"{application.ControlledApplication.VersionName} ({application.ControlledApplication.VersionBuild})";
        MeshServer.Register(Server);

        const string tab = "Konstrui";
        try { application.CreateRibbonTab(tab); } catch (Autodesk.Revit.Exceptions.ArgumentException) { /* another Konstrui add-in made it */ }
        var panel = application.CreateRibbonPanel(tab, "Display test");
        var dll = Assembly.GetExecutingAssembly().Location;
        void Add(string name, string text, Type command, string tip)
        {
            if (panel.AddItem(new PushButtonData(name, text, dll, command.FullName)) is PushButton b) b.ToolTip = tip;
        }
        Add("KonstruiShowMesh", "Show\nmesh", typeof(ShowMeshCommand), "Draws a generated slab building's mesh, coloured and bent by a sway shape.");
        Add("KonstruiAnimate", "Animate", typeof(AnimateCommand), "Starts or stops animating the shape on the mesh that is showing.");
        Add("KonstruiEngineModes", "Engine\nmodes", typeof(EngineModesCommand), "Runs Konstrui's engine for the mode shapes of a generated building and animates the one you pick.");
        Add("KonstruiSpeedTest", "Speed\ntest", typeof(SpeedTestCommand), "Times drawing and animating meshes from 2,000 to 5,000,000 triangles in the active view and saves the results.");
        Add("KonstruiClear", "Clear", typeof(ClearCommand), "Removes the drawing and stops any animation or speed test.");
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        Unhook();
        Server.Scene = null;
        Server.ReleaseBuffers();
        Server.Live.Dispose();
        MeshServer.Unregister();
        Instance = null;
        return Result.Succeeded;
    }

    internal void StartBench(BenchPlan plan, GraphicsCard.Info? card = null)
    {
        Bench?.Stop();
        Bench = new BenchRunner(Server, plan, RevitVersion) { Card = card };
        Hook();
    }

    /// <summary>Keeps Revit redrawing while the scene animates or the speed test runs.</summary>
    internal void Hook()
    {
        if (_idlingHooked || _app == null) return;
        _app.Idling += OnIdling;
        _idlingHooked = true;
    }

    internal void Unhook()
    {
        if (!_idlingHooked || _app == null) return;
        _app.Idling -= OnIdling;
        _idlingHooked = false;
    }

    internal void StopAll()
    {
        var bench = Bench;
        Bench = null;
        bench?.Stop();
        Unhook();
        Server.Scene = null;
        Server.ReleaseBuffers();
        if (bench != null) ShowBenchResults(bench);
    }

    private void OnIdling(object? sender, IdlingEventArgs e)
    {
        if (sender is not UIApplication uiApp) return;
        var uidoc = uiApp.ActiveUIDocument;
        void Refresh()
        {
            uidoc?.RefreshActiveView();
            if (Server.Scene is { Animate: true } shown) Server.Live.ScreenUpdate(shown);
        }

        if (Bench != null)
        {
            e.SetRaiseWithoutDelay();
            if (!Bench.Step(Refresh))
            {
                var done = Bench;
                Bench = null;
                Unhook();
                Refresh();
                ShowBenchResults(done);
            }
            return;
        }

        var scene = Server.Scene;
        if (scene is { Animate: true } && Server.LastError == null)
        {
            e.SetRaiseWithoutDelay();
            Refresh();
        }
        else
        {
            Unhook();
            if (Server.LastError != null) TaskDialog.Show("Konstrui", "The drawing stopped: " + Server.LastError);
        }
    }

    private static void ShowBenchResults(BenchRunner bench)
    {
        var d = new TaskDialog("Konstrui speed test")
        {
            MainInstruction = bench.Results.Count == bench.CaseCount ? "Speed test finished" : $"Speed test stopped after {bench.Results.Count} of {bench.CaseCount} cases",
            MainContent = bench.Summary(),
            FooterText = bench.ResultsPath != null ? "Results saved to " + bench.ResultsPath : "Results could not be saved: " + bench.WriteError,
        };
        d.Show();
    }
}

using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Konstrui.Display;
using Konstrui.Display.Gpu;
using Konstrui.Engine;

namespace Konstrui.Revit.DisplayBench;

internal static class Ui
{
    public static App? AppOrFail(ref string message)
    {
        var app = App.Instance;
        if (app == null) message = "The Konstrui display add-in did not start.";
        return app;
    }

    public static bool HasView(ExternalCommandData data, ref string message)
    {
        if (data.Application.ActiveUIDocument?.ActiveView is View v && !v.IsTemplate) return true;
        message = "Open a model view first.";
        return false;
    }

    /// <summary>Asks for a mesh size; null when cancelled. Revit's dialogs hold four choices, so the four largest sizes are offered.</summary>
    public static int? PickSize(string title, string instruction)
    {
        var d = new TaskDialog(title) { MainInstruction = instruction, CommonButtons = TaskDialogCommonButtons.Cancel };
        var sizes = BenchPlan.DefaultSizes.TakeLast(4).ToArray();
        var ids = new[] { TaskDialogCommandLinkId.CommandLink1, TaskDialogCommandLinkId.CommandLink2, TaskDialogCommandLinkId.CommandLink3, TaskDialogCommandLinkId.CommandLink4 };
        for (var i = 0; i < sizes.Length && i < ids.Length; i++) d.AddCommandLink(ids[i], $"About {sizes[i]:N0} triangles");
        var r = d.Show();
        for (var i = 0; i < ids.Length; i++) if (r == (TaskDialogResult)ids[i]) return sizes[i];
        return null;
    }

    public static void Refresh(ExternalCommandData data) => data.Application.ActiveUIDocument?.RefreshActiveView();
}

/// <summary>Shows a generated building, bent by a sway shape and coloured by how far each point moves.</summary>
[Transaction(TransactionMode.ReadOnly)]
public sealed class ShowMeshCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var app = Ui.AppOrFail(ref message);
        if (app == null || !Ui.HasView(commandData, ref message)) return Result.Failed;
        var size = Ui.PickSize("Konstrui", "How big a mesh?");
        if (size == null) return Result.Cancelled;
        app.StopAll();
        var sb = SyntheticBuilding.WithAboutTriangles(size.Value);
        var shape = sb.SwayShape();
        app.Server.Scene = new Scene(sb.Mesh, shape, Deformation.SuggestScale(sb.Mesh, shape), animate: false, FillMode.Static,
            $"Sway shape, {sb.Mesh.TriangleCount:N0} triangles");
        Ui.Refresh(commandData);
        return Result.Succeeded;
    }
}

/// <summary>Starts or stops animating the shape on the mesh that is showing.</summary>
[Transaction(TransactionMode.ReadOnly)]
public sealed class AnimateCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var app = Ui.AppOrFail(ref message);
        if (app == null || !Ui.HasView(commandData, ref message)) return Result.Failed;
        if (app.Run != null) { message = "A speed or soak test is running; press Clear to stop it."; return Result.Failed; }
        var s = app.Server.Scene;
        if (s?.Shape == null)
        {
            // Nothing showing: animate a 20,000-triangle building.
            var sb = SyntheticBuilding.WithAboutTriangles(20_000);
            var shape = sb.SwayShape();
            app.Server.Scene = new Scene(sb.Mesh, shape, Deformation.SuggestScale(sb.Mesh, shape), animate: true, FillMode.RawRefill, "Sway shape");
        }
        else
        {
            var animate = !s.Animate;
            app.Server.Scene = new Scene(s.Mesh, s.Shape, s.Scale, animate, animate ? FillMode.RawRefill : FillMode.Static, s.Title);
        }
        if (app.Server.Scene!.Animate) app.Hook();
        Ui.Refresh(commandData);
        return Result.Succeeded;
    }
}

/// <summary>Runs the engine's modal analysis on a generated building and animates a chosen mode.</summary>
[Transaction(TransactionMode.ReadOnly)]
public sealed class EngineModesCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var app = Ui.AppOrFail(ref message);
        if (app == null || !Ui.HasView(commandData, ref message)) return Result.Failed;
        var exe = FindEngine();
        if (exe == null)
        {
            message = "Konstrui's engine was not found. Put konstrui-engine.exe next to the add-in, or set KONSTRUI_ENGINE_EXE to its path.";
            return Result.Failed;
        }

        var sb = new SyntheticBuilding(3, 3, 5, 6);
        IReadOnlyList<ModeShape> modes;
        try
        {
            using var client = new EngineClient(new EngineClientOptions { ExecutablePath = exe, RequestTimeout = TimeSpan.FromMinutes(2) });
            var input = System.Text.Encoding.UTF8.GetBytes($"{{\"solver\":{sb.EngineModelJson(withSlabLoad: false)},\"densities\":{{\"1\":2500}}}}");
            // The client never resumes on this thread, so waiting here cannot deadlock.
            using var result = client.CallAsync("modal3d", input, new AnalysisOptions { NumModes = 6 }).GetAwaiter().GetResult();
            using var doc = result.Parse();
            modes = EngineResults.Modes(doc.RootElement, sb.Mesh);
        }
        catch (EngineFailureException ex)
        {
            message = "The engine could not run the modal analysis: " + ex.Message;
            return Result.Failed;
        }
        if (modes.Count == 0) { message = "The engine found no modes."; return Result.Failed; }

        var d = new TaskDialog("Konstrui")
        {
            MainInstruction = "Which mode shape?",
            MainContent = $"3 × 3 bays, 5 storeys, {sb.Mesh.TriangleCount:N0} shell triangles, analysed by Konstrui's engine.",
            CommonButtons = TaskDialogCommonButtons.Cancel,
        };
        var ids = new[] { TaskDialogCommandLinkId.CommandLink1, TaskDialogCommandLinkId.CommandLink2, TaskDialogCommandLinkId.CommandLink3, TaskDialogCommandLinkId.CommandLink4 };
        for (var i = 0; i < modes.Count && i < ids.Length; i++)
            d.AddCommandLink(ids[i], $"Mode {modes[i].Number}", $"Period {modes[i].Period:0.000} s, {modes[i].Frequency:0.00} Hz");
        var r = d.Show();
        var pick = Array.FindIndex(ids, id => r == (TaskDialogResult)id);
        if (pick < 0) return Result.Cancelled;

        app.StopAll();
        var m = modes[pick];
        app.Server.Scene = new Scene(sb.Mesh, m.Shape, Deformation.SuggestScale(sb.Mesh, m.Shape), animate: true, FillMode.RawRefill,
            $"Mode {m.Number}, T = {m.Period:0.000} s");
        app.Hook();
        Ui.Refresh(commandData);
        return Result.Succeeded;
    }

    private static string? FindEngine()
    {
        var env = Environment.GetEnvironmentVariable("KONSTRUI_ENGINE_EXE");
        if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
        var here = Path.Combine(Path.GetDirectoryName(typeof(EngineModesCommand).Assembly.Location)!, "konstrui-engine.exe");
        return File.Exists(here) ? here : null;
    }
}

/// <summary>Runs the speed test in the active view.</summary>
[Transaction(TransactionMode.ReadOnly)]
public sealed class SpeedTestCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var app = Ui.AppOrFail(ref message);
        if (app == null || !Ui.HasView(commandData, ref message)) return Result.Failed;
        var card = GraphicsCard.Find();
        var budget = BenchPlan.BudgetForGraphicsMemory(card?.DedicatedBytes ?? 0);
        var plan = new BenchPlan { PreuploadBudgetBytes = budget };
        var view = commandData.Application.ActiveUIDocument.ActiveView;
        var d = new TaskDialog("Konstrui speed test")
        {
            MainInstruction = "Run the display speed test?",
            MainContent =
                $"It animates generated buildings in the active view ({view.Name}) in up to {plan.Cases().Count(c => c.TargetTriangles == plan.Sizes[0])} ways each. " +
                $"Pre-made frames may use up to {budget >> 20:N0} MB ({GraphicsCard.Describe(card)}). " +
                $"Revit's own per-vertex methods are left out above {plan.StreamRefillTriangleLimit:N0} triangles, where each draw would take seconds. " +
                "Revit may stop responding for several seconds while it loads the biggest mesh.\n\n" +
                "Leave Revit alone while it runs: don't move the view or switch windows. A 3D view at a fixed angle gives the most useful numbers. " +
                "Press Clear on the Konstrui tab to stop early.\n\nResults go to Documents\\Konstrui.",
            CommonButtons = TaskDialogCommonButtons.Cancel,
        };
        var largest = plan.Sizes[^1];
        d.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, $"About {largest:N0} triangles only", "About a minute or two.");
        d.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, $"All sizes, {plan.Sizes[0]:N0} to {largest:N0} triangles", "A few minutes.");
        switch (d.Show())
        {
            case TaskDialogResult.CommandLink1: plan = new BenchPlan { Sizes = new[] { largest }, PreuploadBudgetBytes = budget }; break;
            case TaskDialogResult.CommandLink2: break;
            default: return Result.Cancelled;
        }
        app.StopAll();
        app.StartBench(plan, card);
        return Result.Succeeded;
    }
}

/// <summary>Runs the soak test in the active view.</summary>
[Transaction(TransactionMode.ReadOnly)]
public sealed class SoakTestCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var app = Ui.AppOrFail(ref message);
        if (app == null || !Ui.HasView(commandData, ref message)) return Result.Failed;
        var card = GraphicsCard.Find();
        var budget = BenchPlan.BudgetForGraphicsMemory(card?.DedicatedBytes ?? 0);
        var basePlan = new SoakPlan { PreuploadBudgetBytes = budget };
        var view = commandData.Application.ActiveUIDocument.ActiveView;
        var d = new TaskDialog("Konstrui soak test")
        {
            MainInstruction = "Run the display soak test?",
            MainContent =
                $"It animates a generated building of about {basePlan.TargetTriangles:N0} triangles in the active view ({view.Name}), " +
                $"throws the graphics buffers away every {basePlan.RebuildEvery.TotalSeconds:0} seconds and builds them again, switching between " +
                $"{string.Join(" and ", basePlan.Modes)}, and writes memory and frame rate down every second. " +
                $"Pre-made frames may use up to {budget >> 20:N0} MB ({GraphicsCard.Describe(card)}).\n\n" +
                "Leave Revit alone while it runs. Press Clear on the Konstrui tab to stop early; what was measured is still saved.\n\nResults go to Documents\\Konstrui.",
            CommonButtons = TaskDialogCommonButtons.Cancel,
        };
        d.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "2 minutes", "A quick check: 4 rebuilds.");
        d.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "10 minutes", "20 rebuilds: enough to see memory creep.");
        d.AddCommandLink(TaskDialogCommandLinkId.CommandLink3, "30 minutes", "60 rebuilds.");
        var minutes = d.Show() switch
        {
            TaskDialogResult.CommandLink1 => 2,
            TaskDialogResult.CommandLink2 => 10,
            TaskDialogResult.CommandLink3 => 30,
            _ => 0,
        };
        if (minutes == 0) return Result.Cancelled;
        app.StopAll();
        app.StartSoak(new SoakPlan { PreuploadBudgetBytes = budget, Duration = TimeSpan.FromMinutes(minutes) }, card);
        return Result.Succeeded;
    }
}

/// <summary>Removes the drawing and stops any animation, speed test or soak test.</summary>
[Transaction(TransactionMode.ReadOnly)]
public sealed class ClearCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        var app = Ui.AppOrFail(ref message);
        if (app == null) return Result.Failed;
        app.StopAll();
        Ui.Refresh(commandData);
        return Result.Succeeded;
    }
}

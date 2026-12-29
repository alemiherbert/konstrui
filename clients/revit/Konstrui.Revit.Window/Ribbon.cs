using System.Reflection;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// Konstrui's own tab, in the order of the work: analyse, look at results, check the design, report. Modelling, loads and
/// combinations are on Revit's Analyze tab, and nothing of them is repeated here.
/// </summary>
internal static class Ribbon
{
    private const string Tab = "Konstrui";
    private static readonly List<(RibbonButton Button, string Picture)> Made = new();

    public static void Make(UIControlledApplication application)
    {
        try { application.CreateRibbonTab(Tab); }
        catch (Autodesk.Revit.Exceptions.ArgumentException) { /* another of Konstrui's add-ins made it */ }
        Made.Clear();
        var dll = Assembly.GetExecutingAssembly().Location;
        PushButtonData Button<T>(string text, string tip) where T : IExternalCommand => new("Konstrui" + typeof(T).Name, text, dll, typeof(T).FullName) { ToolTip = tip };
        void Keep(RibbonItem? b, string picture) { if (b is RibbonButton r) Made.Add((r, picture)); }
        void Large(RibbonPanel panel, PushButtonData b, string picture) => Keep(panel.AddItem(b), picture);
        void Stack(RibbonPanel panel, params (PushButtonData Data, string Picture)[] of)
        {
            var made = of.Length == 2 ? panel.AddStackedItems(of[0].Data, of[1].Data) : panel.AddStackedItems(of[0].Data, of[1].Data, of[2].Data);
            for (var i = 0; i < made.Count; i++) Keep(made[i], of[i].Picture);
        }

        var analyse = application.CreateRibbonPanel(Tab, "Analyse");
        Large(analyse, Button<AnalyseCommand>("Run\nAnalysis", "Reads the steel frame, its loads and combinations from Revit, works out the forces and checks every member. Revit goes on meanwhile."), "run");
        Large(analyse, Button<SettingsCommand>("Analysis\nSettings", "How the frame is analysed and checked: joints, diaphragms, second-order effects, modes, limits. Saved in the project."), "settings");

        const string again = " Press again to take it off the view.";
        var results = application.CreateRibbonPanel(Tab, "Results");
        Stack(results, (Button<ShowBending>("Bending Moment", "Major-axis bending moment, on the tension side, in the view in front." + again), "bending"), (Button<ShowShear>("Shear Force", "Shear along the web, in the view in front." + again), "shear"), (Button<ShowAxial>("Axial Force", "Tension positive and red, compression blue, in the view in front." + again), "axial"));
        Stack(results, (Button<ShowMovement>("Deflection", "The deflected shape, magnified, under a serviceability combination. Animate in the pane moves it." + again), "deflection"), (Button<ShowReactions>("Reactions", "What each support carries, in the view and in a list." + again), "reactions"), (Button<ShowDrift>("Storey Drift", "How far columns lean between floors, under the combination that drifts most, coloured by how much of the limit they use." + again), "drift"));
        Stack(results, (Button<ShowSideBending>("Minor-Axis Bending", "Bending about the minor axis, in the view in front." + again), "minor"), (Button<ShowNothing>("Clear Results", "Takes the results off the view."), "clear"));

        var design = application.CreateRibbonPanel(Tab, "Design");
        Large(design, Button<ShowUse>("Utilisation", "Colours every member by how much of its hardest check is used up. The Design tab of the pane shows one kind of member at a time." + again), "utilisation");
        Stack(design, (Button<ShowStatus>("Design Status", "Colours every member by pass, warning and fail." + again), "status"), (Button<ShowSections>("Section Sizes", "Gives each section a colour of its own, with a legend in the pane." + again), "sections"));
        Large(application.CreateRibbonPanel(Tab, "Report"), Button<KeepCommand>("Store\nResults", "Writes the results into the project: for Revit's Results Explorer, a schedule and a coloured 3D view. One step to undo."), "store");
        Stack(application.CreateRibbonPanel(Tab, "Panels"), (Button<PaneCommand>("Results", "The pane with loads, results and the design of every member, beside Properties."), "pane"), (Button<MemberCommand>("Member Detail", "One member: its forces along it, every check with its clause, and other sections to try and apply."), "member"), (Button<OpenWindowCommand>("3D Viewer", "Konstrui's own 3D window, for what Revit can't show: how the building moves and sways."), "window"));
        Dress();
    }

    /// <summary>The pictures, in Revit's light or dark look.</summary>
    public static void Dress()
    {
        var dark = UIThemeManager.CurrentTheme == UITheme.Dark;
        foreach (var (b, picture) in Made) (b.LargeImage, b.Image) = (Pictures.Of(picture, 32, dark), Pictures.Of(picture, 16, dark));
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
[Transaction(TransactionMode.Manual)] public sealed class SettingsCommand : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Set(ui); }
[Transaction(TransactionMode.Manual)] public sealed class KeepCommand : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Keep(ui); }
[Transaction(TransactionMode.Manual)] public sealed class PaneCommand : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.ShowPane(ui); }
[Transaction(TransactionMode.Manual)] public sealed class MemberCommand : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.ShowMember(ui); }
[Transaction(TransactionMode.Manual)] public sealed class ShowUse : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Press(ui, Shown.Utilisation); }
[Transaction(TransactionMode.Manual)] public sealed class ShowStatus : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Press(ui, Shown.Status); }
[Transaction(TransactionMode.Manual)] public sealed class ShowSections : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Press(ui, Shown.Sections); }
[Transaction(TransactionMode.Manual)] public sealed class ShowBending : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Press(ui, Shown.Bending); }
[Transaction(TransactionMode.Manual)] public sealed class ShowShear : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Press(ui, Shown.Shear); }
[Transaction(TransactionMode.Manual)] public sealed class ShowAxial : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Press(ui, Shown.Axial); }
[Transaction(TransactionMode.Manual)] public sealed class ShowSideBending : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Press(ui, Shown.MinorBending); }
[Transaction(TransactionMode.Manual)] public sealed class ShowMovement : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Press(ui, Shown.Deflection); }
[Transaction(TransactionMode.Manual)] public sealed class ShowReactions : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Press(ui, Shown.Reactions); }
[Transaction(TransactionMode.Manual)] public sealed class ShowDrift : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Press(ui, Shown.Drift); }
[Transaction(TransactionMode.Manual)] public sealed class ShowNothing : AnalysisCommand { internal override void Do(UIApplication ui) => Analyses.Press(ui, null); }

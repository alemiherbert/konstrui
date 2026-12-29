using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Analysis;

namespace Konstrui.Revit.Window;

/// <summary>
/// The analysis display styles that Revit's Results Explorer draws member results with. It makes them the first time it
/// is used in a file, with the values written at every member, and uses the ones that are there from then on. In a
/// building of any size that text hides the diagrams, and Revit takes seconds to draw it at every pan and zoom, so
/// Konstrui sees to it that they are there before, without it. The rest is as the Explorer has it.
/// </summary>
internal static class ExplorerLooks
{
    private static readonly (string Name, Color Low, Color High)[] Diagrams =
    {
        ("Diagram forces", new(191, 96, 0), new(0, 98, 40)), ("Diagram moments", new(0, 0, 255), new(255, 0, 0)), ("Diagram displacements", new(255, 102, 170), new(0, 128, 190)),
    };

    /// <summary>Inside a transaction.</summary>
    public static void Set(Document doc, bool numbers)
    {
        var text = numbers ? AnalysisDisplayStyleDiagramTextLabelType.ShowPredefined : AnalysisDisplayStyleDiagramTextLabelType.ShowNone;
        foreach (var (name, low, high) in Diagrams)
        {
            var id = AnalysisDisplayStyle.FindByName(doc, name);
            if (id == null || id == ElementId.InvalidElementId)
            {
                var colours = new AnalysisDisplayColorSettings { ColorSettingsType = AnalysisDisplayStyleColorSettingsType.SolidColorRanges, MinColor = low, MaxColor = high };
                colours.SetIntermediateColors(new List<AnalysisDisplayColorEntry> { new(low, 0) });
                AnalysisDisplayStyle.CreateAnalysisDisplayStyle(doc, name,
                    new AnalysisDisplayDiagramSettings { OutlineLineWeight = 1, OutlineColor = new Color(108, 100, 108), Transparency = 50, Rounding = 0.01, TextLabelType = text, FenceType = AnalysisDisplayStyleDiagramFenceType.ShowAll },
                    colours, new AnalysisDisplayLegendSettings { ShowLegend = true, ShowUnits = true, ShowDataName = true, ShowDataDescription = false, Rounding = 0.01, NumberOfSteps = 0 });
            }
            else if (doc.GetElement(id) is AnalysisDisplayStyle there && there.HasDiagramSettings() && there.GetDiagramSettings() is var look && look.TextLabelType != text)
            {
                look.TextLabelType = text;
                there.SetDiagramSettings(look);
            }
        }
    }
}

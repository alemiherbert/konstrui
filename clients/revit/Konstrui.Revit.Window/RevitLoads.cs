using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Konstrui.Scene;
using LoadNature = Konstrui.Scene.LoadNature;
using RevitNature = Autodesk.Revit.DB.Structure.LoadNature;

namespace Konstrui.Revit.Window;

/// <summary>
/// Draws loads, load cases and load combinations in a Revit file as Revit's own: they show in its views, are
/// changed with its own tools and go with Undo, in one step. Loads hang on their analytical member or panel,
/// so they follow it when it moves.
/// </summary>
internal static class RevitLoads
{
    /// <summary>What Undo calls it.</summary>
    public const string Step = "Konstrui: usual loads and combinations";

    public static void Draw(Document doc, FrameLoadings add)
    {
        using var t = new Transaction(doc, Step);
        t.Start();
        var cases = add.Cases.Select(c => c.Element != 0 ? new ElementId(c.Element) : MakeCase(doc, c)).ToArray();
        foreach (var l in add.Loads.Where(l => l.Element == 0)) MakeLoad(doc, l).LoadCaseId = cases[l.Case];
        var names = new FilteredElementCollector(doc).OfClass(typeof(LoadCombination)).Select(c => c.Name).ToHashSet();
        foreach (var c in add.Combinations.Where(c => c.Element == 0))
        {
            var name = c.Name;
            for (var n = 2; !names.Add(name); n++) name = $"{c.Name} ({n})";
            LoadCombination.Create(doc, name, LoadCombinationType.Combination, c.State == LimitState.Serviceability ? LoadCombinationState.Serviceability : LoadCombinationState.Ultimate)
                .SetComponents(c.Parts.Select(p => new LoadComponent(cases[p.Case], p.Factor)).ToList());
        }
        if (t.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit could not commit the proposed loads. Check the file before trying again.");
    }

    private static ElementId MakeCase(Document doc, FrameCase c)
    {
        var category = c.Nature switch
        {
            LoadNature.Dead => LoadCaseCategory.Dead, LoadNature.RoofLive => LoadCaseCategory.RoofLive, LoadNature.Snow => LoadCaseCategory.Snow, LoadNature.Wind => LoadCaseCategory.Wind,
            LoadNature.Temperature => LoadCaseCategory.Temperature, LoadNature.Accidental => LoadCaseCategory.Accidental, LoadNature.Seismic => LoadCaseCategory.Seismic, _ => LoadCaseCategory.Live,
        };
        // The nature that the file's own cases of this kind have; its name depends on Revit's language.
        var builtIn = new ElementId(c.Nature switch
        {
            LoadNature.Dead => BuiltInCategory.OST_LoadCasesDead, LoadNature.RoofLive => BuiltInCategory.OST_LoadCasesRoofLive, LoadNature.Snow => BuiltInCategory.OST_LoadCasesSnow, LoadNature.Wind => BuiltInCategory.OST_LoadCasesWind,
            LoadNature.Temperature => BuiltInCategory.OST_LoadCasesTemperature, LoadNature.Accidental => BuiltInCategory.OST_LoadCasesAccidental, LoadNature.Seismic => BuiltInCategory.OST_LoadCasesSeismic, _ => BuiltInCategory.OST_LoadCasesLive,
        });
        var nature = new FilteredElementCollector(doc).OfClass(typeof(LoadCase)).Cast<LoadCase>().FirstOrDefault(x => x.SubcategoryId == builtIn)?.NatureId
            ?? new FilteredElementCollector(doc).OfClass(typeof(RevitNature)).FirstOrDefault(n => n.Name == category.ToString())?.Id
            ?? RevitNature.Create(doc, category.ToString()).Id;
        return LoadCase.Create(doc, c.Name, nature, category).Id;
    }

    private static LoadBase MakeLoad(Document doc, FrameLoad l)
    {
        static XYZ At(Point3 p) => new(p.X / 0.3048, p.Y / 0.3048, p.Z / 0.3048);
        static XYZ In(Point3 v, ForgeTypeId unit) => new(UnitUtils.ConvertToInternalUnits(v.X, unit), UnitUtils.ConvertToInternalUnits(v.Y, unit), UnitUtils.ConvertToInternalUnits(v.Z, unit));
        var host = new ElementId(l.Host);
        LoadBase made;
        switch (l.Kind)
        {
            case LoadKind.Point:
                made = PointLoad.Create(doc, host, At(l.Where[0][0]), In(l.Force[0], UnitTypeId.Kilonewtons), In(l.Moment.Length > 0 ? l.Moment[0] : default, UnitTypeId.KilonewtonMeters), null);
                break;
            case LoadKind.Line:
                var (force, moment) = (In(l.Force[0], UnitTypeId.KilonewtonsPerMeter), XYZ.Zero);
                Curve? on = (doc.GetElement(host) as AnalyticalMember)?.GetCurve();
                var (a, b) = (At(l.Where[0][0]), At(l.Where[0][1]));
                // Along all of a member it belongs to the member, and grows with it.
                var all = on != null && (Near(on.GetEndPoint(0), a) && Near(on.GetEndPoint(1), b) || Near(on.GetEndPoint(0), b) && Near(on.GetEndPoint(1), a));
                made = all ? LineLoad.Create(doc, host, force, moment, null) : LineLoad.Create(doc, host, Line.CreateBound(a, b), force, moment, null);
                break;
            default:
                var area = AreaLoad.Create(doc, host, In(l.Force[0], UnitTypeId.KilonewtonsPerSquareMeter), null); // all of the panel, less its openings
                if (l.Projected) area.IsProjected = true;
                made = area;
                break;
        }
        return made;

        static bool Near(XYZ p, XYZ q) => p.DistanceTo(q) < 0.02 / 0.3048;
    }
}

using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// Keeps the utilisation of each member as properties of its analytical member, so Revit's own schedules, tags and view filters
/// can use it, and makes a schedule and a coloured 3D view to begin with. They are Revit's like any other: they go on
/// sheets, can be changed, and are left alone once made. Nothing is written on the real beams and columns.
/// </summary>
internal static class MemberUse
{
    public const string View = "Konstrui - utilisation", Schedule = "Konstrui - member checks";
    private const string ViewBefore = "Konstrui - how hard members work";
    private static readonly (string Name, ForgeTypeId Type, Guid Id, string About)[] Wanted =
    {
        ("Konstrui member", SpecTypeId.String.Text, new("7B0A4C1E-52D3-4B0B-9A54-0D1C51F0A101"), "The mark of the beam, column or brace, as the analysis names it."),
        ("Konstrui utilisation %", SpecTypeId.Number, new("7B0A4C1E-52D3-4B0B-9A54-0D1C51F0A102"), "The part of its hardest check that is used up. Over 100 does not pass."),
        ("Konstrui governing check", SpecTypeId.String.Text, new("7B0A4C1E-52D3-4B0B-9A54-0D1C51F0A103"), "The check that is hardest on it, or why it was not checked."),
        ("Konstrui combination", SpecTypeId.String.Text, new("7B0A4C1E-52D3-4B0B-9A54-0D1C51F0A104"), "The load combination that check is under."),
    };

    /// <summary>Writes them all. Inside a transaction. Returns the names of members that could not be written, as when a colleague has them in a shared file.</summary>
    public static List<string> Keep(Document doc, FrameInput frame, FrameReport report)
    {
        Bind(doc);
        var left = new List<string>();
        foreach (var g in Enumerable.Range(0, frame.Members.Count).GroupBy(i => frame.Members[i].Element))
        {
            if (doc.GetElement(new ElementId(g.Key)) is not AnalyticalMember a) continue;
            var worst = g.MaxBy(i => report.Members[i].Checked ? report.Members[i].Use : -1); // the pieces of a curved one
            var m = report.Members[worst];
            try
            {
                a.get_Parameter(Wanted[0].Id)?.Set(frame.Members[worst].Name);
                a.get_Parameter(Wanted[1].Id)?.Set(m.Checked ? Math.Round(100 * m.Use, 1) : -1);
                a.get_Parameter(Wanted[2].Id)?.Set(m.Checked ? $"{m.Check}: {m.Forces}" : "Not checked: " + m.NotChecked);
                a.get_Parameter(Wanted[3].Id)?.Set(m.Combination);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { left.Add(frame.Members[worst].Name); }
        }
        // Made once. From then on they are the user's.
        if (!Has<ViewSchedule>(doc, Schedule)) MakeSchedule(doc);
        if (!Has<View3D>(doc, View) && !Has<View3D>(doc, ViewBefore)) MakeView(doc);
        return left;
    }

    private static bool Has<T>(Document doc, string name) where T : Element => new FilteredElementCollector(doc).OfClass(typeof(T)).Any(v => v.Name == name);

    private static void Bind(Document doc)
    {
        var known = new FilteredElementCollector(doc).OfClass(typeof(SharedParameterElement)).Cast<SharedParameterElement>().Select(p => p.GuidValue).ToHashSet();
        var lacks = Wanted.Where(w => !known.Contains(w.Id)).ToArray();
        if (lacks.Length == 0) return;
        // Revit takes shared parameters from a file, the one the user has chosen: borrow the choice for a moment.
        var app = doc.Application;
        var theirs = app.SharedParametersFilename;
        var file = Path.Combine(Path.GetTempPath(), $"konstrui-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(file, "");
            app.SharedParametersFilename = file;
            var group = app.OpenSharedParameterFile().Groups.Create("Konstrui");
            var on = app.Create.NewCategorySet();
            on.Insert(Category.GetCategory(doc, BuiltInCategory.OST_AnalyticalMember));
            foreach (var w in lacks)
            {
                var made = group.Definitions.Create(new ExternalDefinitionCreationOptions(w.Name, w.Type) { GUID = w.Id, Description = w.About, UserModifiable = false });
                doc.ParameterBindings.Insert(made, app.Create.NewInstanceBinding(on), GroupTypeId.AnalysisResults);
            }
        }
        finally
        {
            app.SharedParametersFilename = theirs;
            try { File.Delete(file); } catch (IOException) { /* a small file in the temporary folder */ }
        }
        doc.Regenerate();
    }

    private static ElementId Of(Document doc, int which) => SharedParameterElement.Lookup(doc, Wanted[which].Id).Id;

    private static void MakeSchedule(Document doc)
    {
        var s = ViewSchedule.CreateSchedule(doc, new ElementId(BuiltInCategory.OST_AnalyticalMember));
        s.Name = Schedule;
        var d = s.Definition;
        SchedulableField? Field(ElementId id) => d.GetSchedulableFields().FirstOrDefault(f => f.ParameterId == id);
        ScheduleField? Add(ElementId id, string heading, double wide)
        {
            if (Field(id) is not { } f) return null;
            var made = d.AddField(f);
            (made.ColumnHeading, made.SheetColumnWidth, made.GridColumnWidth) = (heading, wide / 304.8, wide / 304.8);
            return made;
        }
        Add(Of(doc, 0), "Member", 28);
        Add(new ElementId(BuiltInParameter.ANALYTICAL_MEMBER_SECTION_TYPE), "Section", 38);
        var use = Add(Of(doc, 1), "Utilisation, %", 24)!;
        use.HorizontalAlignment = ScheduleHorizontalAlignment.Right;
        use.SetFormatOptions(new FormatOptions(UnitTypeId.Fixed) { Accuracy = 0.1 });
        Add(Of(doc, 2), "Governing check", 105);
        Add(Of(doc, 3), "Combination", 60);
        d.AddSortGroupField(new ScheduleSortGroupField(use.FieldId, ScheduleSortOrder.Descending));
        d.AddSortGroupField(new ScheduleSortGroupField(d.GetField(0).FieldId, ScheduleSortOrder.Ascending));
    }

    private static void MakeView(Document doc)
    {
        var type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().First(t => t.ViewFamily == ViewFamily.ThreeDimensional);
        var v = View3D.CreateIsometric(doc, type.Id);
        v.Name = View;
        if (v.ViewTemplateId != ElementId.InvalidElementId) v.ViewTemplateId = ElementId.InvalidElementId;
        // Only the lines of the analytical members, thick, by how much of each is used up.
        (v.AreAnalyticalModelCategoriesHidden, v.AreModelCategoriesHidden, v.AreAnnotationCategoriesHidden) = (false, true, true);
        foreach (Category c in doc.Settings.Categories)
            if (c.CategoryType == CategoryType.AnalyticalModel && v.CanCategoryBeHidden(c.Id)) v.SetCategoryHidden(c.Id, c.BuiltInCategory != BuiltInCategory.OST_AnalyticalMember);
        var on = new List<ElementId> { new(BuiltInCategory.OST_AnalyticalMember) };
        var use = Of(doc, 1);
        void Paint(string name, Color colour, params FilterRule[] rules)
        {
            var made = new FilteredElementCollector(doc).OfClass(typeof(ParameterFilterElement)).FirstOrDefault(f => f.Name == name) as ParameterFilterElement
                ?? ParameterFilterElement.Create(doc, name, on, new ElementParameterFilter(rules));
            v.AddFilter(made.Id);
            v.SetFilterOverrides(made.Id, new OverrideGraphicSettings().SetProjectionLineColor(colour).SetProjectionLineWeight(8));
        }
        const double hair = 1e-6;
        Paint("Konstrui - over 100%", new Color(208, 45, 30), ParameterFilterRuleFactory.CreateGreaterRule(use, 100.0, hair));
        Paint("Konstrui - 90 to 100%", new Color(227, 157, 12), ParameterFilterRuleFactory.CreateGreaterOrEqualRule(use, 90.0, hair), ParameterFilterRuleFactory.CreateLessOrEqualRule(use, 100.0, hair));
        Paint("Konstrui - under 90%", new Color(44, 140, 85), ParameterFilterRuleFactory.CreateGreaterOrEqualRule(use, 0.0, hair), ParameterFilterRuleFactory.CreateLessRule(use, 90.0, hair));
        Paint("Konstrui - not checked", new Color(140, 148, 153), ParameterFilterRuleFactory.CreateLessRule(use, 0.0, hair));
    }
}

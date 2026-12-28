using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Analysis;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// Has Revit draw the results in one of its own views, with its own analysis display: diagrams on the members, and
/// a legend. That display is Revit's scratch paper. It changes nothing in the file, leaves no step to undo, and is
/// gone when it is cleared or the file is closed. Only the two looks it uses are kept in the file, made once.
/// </summary>
internal static class ForceView
{
    private const string Diagram = "Konstrui diagram", Marks = "Konstrui use of members";
    private const double Feet = 1 / 0.3048;

    /// <summary>Whether Revit can draw results in this kind of view.</summary>
    public static bool Suits(View? v) => v is { IsTemplate: false } and (View3D { IsPerspective: false } or ViewPlan or ViewSection);

    /// <summary>Draws one thing under one load. Not inside a transaction. Returns what is worth saying about it.</summary>
    public static string Show(View view, FrameInput frame, FrameReport report, ForcesUnder under, Shown what, bool numbers)
    {
        if (!HasLook(view.Document, what)) MakeLooks(view.Document);
        return Draw(view, frame, report, under, what, numbers, StyleOf(view.Document, what)!);
    }

    /// <summary>Whether the file has the look that this is drawn with. Making it is a change to the file, after which Revit has nothing left to redo.</summary>
    public static bool HasLook(Document doc, Shown what) => StyleOf(doc, what) != null;

    /// <summary>The same, unasked, after an undo or a redo: it must not touch the file, or Revit would forget what there is to redo. False when it cannot be done without.</summary>
    public static bool ShowAgain(View view, FrameInput frame, FrameReport report, ForcesUnder under, Shown what, bool numbers)
    {
        if (StyleOf(view.Document, what) is not { } style) { Clear(view); return false; }
        Draw(view, frame, report, under, what, numbers, style);
        return true;
    }

    private static string Draw(View view, FrameInput frame, FrameReport report, ForcesUnder under, Shown what, bool numbers, ElementId style)
    {
        var field = SpatialFieldManager.GetSpatialFieldManager(view);
        if (field != null && field.NumberOfMeasurements != 1) throw new InvalidOperationException("Another program's results are on show in this view. Clear them there first.");
        field ??= SpatialFieldManager.CreateSpatialFieldManager(view, 1);
        field.Clear();
        field.SetMeasurementNames(new List<string> { "Konstrui" });
        var about = what == Shown.Use ? "The part of its hardest check that is used up" : $"{under.Name}{(under.WithOwnWeight && under.Element != 0 ? " and the frame's own weight" : "")}";
        var schema = new AnalysisResultSchema(Name(what), about) { AnalysisDisplayStyleId = style };
        schema.SetUnits(new List<string> { what switch { Shown.Use => "%", Shown.Bending or Shown.SideBending => "kNm", Shown.Movement => "mm", _ => "kN" } }, new List<double> { 1 });
        var drawn = what == Shown.Use ? Use(field, frame, report, schema, numbers) : Diagrams(field, frame, under, what, schema, numbers);
        RenewLegend(view.Document);
        return drawn == 0 ? $"There is no {Name(what).ToLowerInvariant()} to show under {under.Name}." : "";
    }

    public static void Clear(View view)
    {
        if (SpatialFieldManager.GetSpatialFieldManager(view) is not { } field) return;
        field.Clear();
        RenewLegend(view.Document);
    }

    /// <summary>
    /// Revit draws the legend anew only in a transaction: until then the last one stays, over other results or none. One that is
    /// taken back does it too. It leaves no step to undo, and what there is to redo stays.
    /// </summary>
    private static void RenewLegend(Document doc)
    {
        if (doc.IsReadOnly || doc.IsModifiable) return;
        using var t = new Transaction(doc, "Konstrui: legend");
        t.Start();
        doc.Regenerate();
        t.RollBack();
    }

    public static string Name(Shown what) => what switch
    {
        Shown.Use => "How hard each member works", Shown.Bending => "Bending moment", Shown.SideBending => "Sideways bending moment",
        Shown.Shear => "Shear force", Shown.Axial => "Axial force, tension positive", _ => "Movement down",
    };

    /// <summary>A mark in the middle of every member that was checked, coloured by how much of it is used up, and numbered if asked.</summary>
    private static int Use(SpatialFieldManager field, FrameInput frame, FrameReport report, AnalysisResultSchema schema, bool numbers)
    {
        var points = new List<XYZ>();
        var values = new List<ValueAtPoint>();
        for (var i = 0; i < frame.Members.Count; i++)
        {
            if (!report.Members[i].Checked) continue;
            var (a, b) = (frame.Members[i].Start, frame.Members[i].End);
            points.Add(new XYZ((a.X + b.X) / 2 * Feet, (a.Y + b.Y) / 2 * Feet, (a.Z + b.Z) / 2 * Feet));
            var v = new ValueAtPoint(new List<double> { Math.Round(100 * report.Members[i].Use, 1) });
            if (numbers) v.SetFlags((int)ValueAtPointFlags.DisplayText);
            values.Add(v);
        }
        var result = field.RegisterResult(schema);
        if (points.Count > 0) field.UpdateSpatialFieldPrimitive(field.AddSpatialFieldPrimitive(), new FieldDomainPointsByXYZ(points), new FieldValues(values), result);
        return points.Count;
    }

    private static int Diagrams(SpatialFieldManager field, FrameInput frame, ForcesUnder under, Shown what, AnalysisResultSchema schema, bool numbers)
    {
        var (column, by) = what switch { Shown.Bending => (5, 1.0), Shown.SideBending => (6, 1.0), Shown.Shear => (3, 1.0), Shown.Axial => (1, 1.0), _ => (0, 1000.0) };
        // Movement is told as people see it: how far down, whichever way the member lies.
        double Value(int m, int row)
        {
            var a = under.Along[m];
            if (what != Shown.Movement) return a[row + column];
            var x = (frame.Members[m].End - frame.Members[m].Start).Unit();
            var (y, z) = MemberAxes.Of(frame.Members[m]);
            return -by * (a[row + 7] * x.Z + a[row + 8] * y.Z + a[row + 9] * z.Z);
        }
        var most = 0.0;
        for (var m = 0; m < frame.Members.Count; m++)
            for (var r = 0; r < under.Along[m].Length; r += ForcesUnder.Numbers) most = Math.Max(most, Math.Abs(Value(m, r)));
        if (most < 1e-3) { field.RegisterResult(schema); return 0; }
        // The largest as deep as a fifth of a usual member.
        var lengths = frame.Members.Select(m => (m.End - m.Start).Length).Order().ToArray();
        schema.Scale = 0.2 * lengths[lengths.Length / 2] * Feet / most;
        var result = field.RegisterResult(schema);
        var drawn = 0;
        for (var m = 0; m < frame.Members.Count; m++)
        {
            var a = under.Along[m];
            var rows = a.Length / ForcesUnder.Numbers;
            if (rows < 2) continue;
            var peak = Enumerable.Range(0, rows).MaxBy(r => Math.Abs(Value(m, r * ForcesUnder.Numbers)));
            var high = Math.Abs(Value(m, peak * ForcesUnder.Numbers));
            if (high < 0.005 * most) continue;
            var member = frame.Members[m];
            XYZ P(Point3 p) => new(p.X * Feet, p.Y * Feet, p.Z * Feet);
            if ((member.End - member.Start).Length < 0.01) continue; // Revit draws no lines that short
            var line = Line.CreateBound(P(member.Start), P(member.End));
            var (y, z) = MemberAxes.Of(member);
            // A moment is drawn on the side it pulls, as engineers do; the rest the way the web runs, and movement down.
            var side = what switch { Shown.Bending => -1.0 * z, Shown.SideBending => -1.0 * y, Shown.Movement => new Point3(0, 0, -1), _ => z };
            if (Math.Abs(side.Dot((member.End - member.Start).Unit())) > 0.99) continue; // down along a column shows nothing
            var places = new List<double>();
            var values = new List<ValueAtPoint>();
            var length = (member.End - member.Start).Length;
            for (var r = 0; r < rows; r++)
            {
                // Two values at one place, where the force jumps, stand a hair apart.
                var at = Math.Clamp(a[r * ForcesUnder.Numbers] / length, 0, 1);
                if (places.Count > 0 && at * line.Length <= places[^1] + 1e-4) { if (r == rows - 1) continue; at = (places[^1] + 1e-3) / line.Length; }
                if (at >= 1 && r < rows - 1) continue;
                places.Add(at * line.Length);
                var v = new ValueAtPoint(new List<double> { Value(m, r * ForcesUnder.Numbers) });
                if (numbers && r == peak && high > 0.1 * most) v.SetFlags((int)ValueAtPointFlags.DisplayText);
                values.Add(v);
            }
            if (places.Count < 2) continue;
            var way = new XYZ(side.X, side.Y, side.Z).Normalize();
            field.UpdateSpatialFieldPrimitive(field.AddSpatialFieldPrimitive(line, Transform.Identity), new FieldDomainPointsByParameter(places), new FieldValues(values, way), result);
            drawn++;
        }
        return drawn;
    }

    private static string StyleName(Shown what) => what == Shown.Use ? Marks : Diagram;

    private static ElementId? StyleOf(Document doc, Shown what) => AnalysisDisplayStyle.FindByName(doc, StyleName(what)) is { } id && id != ElementId.InvalidElementId ? id : null;

    /// <summary>The look of both kinds of display, made the first time in one step: the only thing this puts in the file, and one the user may change.</summary>
    private static void MakeLooks(Document doc)
    {
        using var t = new Transaction(doc, "Konstrui: look of results in views");
        t.Start();
        var legend = new AnalysisDisplayLegendSettings { ShowLegend = true, NumberOfSteps = 4, Rounding = 1 };
        if (!HasLook(doc, Shown.Use))
        {
            // Green under 90%, amber to 100%, red over it: Revit gives a colour to what lies below its value.
            var colours = new AnalysisDisplayColorSettings { ColorSettingsType = AnalysisDisplayStyleColorSettingsType.SolidColorRanges, MinColor = new Color(44, 140, 85), MaxColor = new Color(208, 45, 30) };
            colours.SetIntermediateColors(new List<AnalysisDisplayColorEntry> { new(new Color(44, 140, 85), 90), new(new Color(227, 157, 12), 100) });
            AnalysisDisplayStyle.CreateAnalysisDisplayStyle(doc, Marks, new AnalysisDisplayMarkersAndTextSettings { MarkerType = AnalysisDisplayStyleMarkerType.Circle, MarkerSize = 3 / 304.8, Rounding = 1, TextLabelType = AnalysisDisplayStyleMarkerTextLabelType.ShowPredefined }, colours, legend);
        }
        if (!HasLook(doc, Shown.Bending)) AnalysisDisplayStyle.CreateAnalysisDisplayStyle(doc, Diagram, new AnalysisDisplayDiagramSettings { Transparency = 40, Rounding = 0.1, OutlineLineWeight = 1, TextLabelType = AnalysisDisplayStyleDiagramTextLabelType.ShowPredefined, FenceType = AnalysisDisplayStyleDiagramFenceType.ShowNone },
            new AnalysisDisplayColorSettings { MinColor = new Color(60, 120, 200), MaxColor = new Color(208, 45, 30) }, legend);
        if (t.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit did not take the look of the results.");
    }
}

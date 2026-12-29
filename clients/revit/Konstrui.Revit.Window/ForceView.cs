using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Analysis;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// Has Revit draw the results in one of its own views, with its own analysis display: diagrams on the members, and
/// a legend. This is what goes on paper; <see cref="FastView"/> is what is quick on the screen. That display is Revit's scratch paper. It changes nothing in the file, leaves no step to undo, and is
/// gone when it is cleared or the file is closed. Only the looks it uses are kept in the file, made once.
/// </summary>
internal static class ForceView
{
    private const string Diagram = "Konstrui diagram", Marks = "Konstrui utilisation", Arrows = "Konstrui reactions", Text = "Konstrui values", Fine = "Konstrui small values";
    private const string MarksBefore = "Konstrui use of members";
    private const double Feet = 1 / 0.3048;

    /// <summary>Whether Revit can draw results in this kind of view.</summary>
    public static bool Suits(View? v) => v is { IsTemplate: false } and (View3D { IsPerspective: false } or ViewPlan or ViewSection);

    /// <summary>Draws one thing under one load. Not inside a transaction. Returns what is worth saying about it.</summary>
    public static string Show(View view, FrameInput frame, FrameReport report, ForcesUnder under, Shown what, Drawing.How how)
    {
        if (!HasLook(view.Document, what)) MakeLooks(view.Document, frame.Settings.Warning);
        return Draw(view, frame, report, under, what, how, StyleOf(view.Document, what)!);
    }

    /// <summary>Whether the file has the look that this is drawn with. Making it is a change to the file, after which Revit has nothing left to redo.</summary>
    public static bool HasLook(Document doc, Shown what) => StyleOf(doc, what) != null;

    /// <summary>The same, unasked, after an undo or a redo: it must not touch the file, or Revit would forget what there is to redo. False when it cannot be done without.</summary>
    public static bool ShowAgain(View view, FrameInput frame, FrameReport report, ForcesUnder under, Shown what, Drawing.How how)
    {
        if (StyleOf(view.Document, what) is not { } style) { Clear(view); return false; }
        Draw(view, frame, report, under, what, how, style);
        return true;
    }

    /// <summary>Whether the file has the look that values are written with beside the fast drawing.</summary>
    public static bool HasText(Document doc) => TextStyle(doc, Text) != null && TextStyle(doc, Fine) != null;

    private static ElementId? TextStyle(Document doc, string name) => AnalysisDisplayStyle.FindByName(doc, name) is { } id && id != ElementId.InvalidElementId ? id : null;

    /// <summary>Writes values at their places and draws nothing else: the graphics card has no letters. False when the file lacks the look for it and may not be given it now.</summary>
    public static bool Write(View view, IReadOnlyList<(Point3 At, double Value)> labels, Shown what, bool mayMake)
    {
        var doc = view.Document;
        if (!HasText(doc))
        {
            if (!mayMake) return false;
            using var t = new Transaction(doc, "Konstrui: look of values in views");
            t.Start();
            // Whole numbers, and tenths where all of them are small.
            foreach (var (name, step) in new[] { (Text, 1.0), (Fine, 0.1) })
                if (TextStyle(doc, name) == null) AnalysisDisplayStyle.CreateAnalysisDisplayStyle(doc, name, new AnalysisDisplayMarkersAndTextSettings { MarkerType = AnalysisDisplayStyleMarkerType.Circle, MarkerSize = 0.4 / 304.8, Rounding = step, TextLabelType = AnalysisDisplayStyleMarkerTextLabelType.ShowAll },
                    new AnalysisDisplayColorSettings { MinColor = new Color(40, 40, 40), MaxColor = new Color(40, 40, 40) }, new AnalysisDisplayLegendSettings { ShowLegend = false, NumberOfSteps = 0, Rounding = step });
            if (t.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit did not take the look of the values.");
        }
        var field = FieldOf(view);
        var schema = new AnalysisResultSchema(ShownValues.Name(what), "") { AnalysisDisplayStyleId = TextStyle(doc, labels.Count > 0 && Math.Abs(labels[0].Value) < 20 ? Fine : Text)! };
        schema.SetUnits(new List<string> { ShownValues.Unit(what) }, new List<double> { 1 });
        var result = field.RegisterResult(schema);
        if (labels.Count > 0) field.UpdateSpatialFieldPrimitive(field.AddSpatialFieldPrimitive(), new FieldDomainPointsByXYZ(labels.Select(l => new XYZ(l.At.X * Feet, l.At.Y * Feet, l.At.Z * Feet)).ToList()),
            new FieldValues(labels.Select(l => new ValueAtPoint(new List<double> { Math.Round(l.Value, 1) })).ToList()), result);
        return true;
    }

    /// <summary>The view's own scratch paper, empty.</summary>
    private static SpatialFieldManager FieldOf(View view)
    {
        var field = SpatialFieldManager.GetSpatialFieldManager(view);
        if (field != null && field.NumberOfMeasurements != 1) throw new InvalidOperationException("Another program's results are on show in this view. Clear them there first.");
        field ??= SpatialFieldManager.CreateSpatialFieldManager(view, 1);
        field.Clear();
        field.SetMeasurementNames(new List<string> { "Konstrui" });
        return field;
    }

    private static string Draw(View view, FrameInput frame, FrameReport report, ForcesUnder under, Shown what, Drawing.How how, ElementId style)
    {
        var field = FieldOf(view);
        var about = ShownValues.IsDesign(what) ? "Hardest check of all strength and serviceability combinations" : $"{under.Name}{(under.WithOwnWeight && under.Element != 0 ? " with self-weight" : "")}";
        var schema = new AnalysisResultSchema(what == Shown.Axial ? "Axial force, tension positive" : ShownValues.Name(what), about) { AnalysisDisplayStyleId = style };
        schema.SetUnits(new List<string> { ShownValues.Unit(what) }, new List<double> { 1 });
        var drawn = what switch { Shown.Utilisation or Shown.Status => Use(field, frame, report, schema, how), Shown.Reactions => Reactions(field, report, under, schema), _ => Diagrams(field, frame, under, what, schema, how) };
        RenewLegend(view.Document);
        return drawn == 0 ? $"There is no {ShownValues.Name(what).ToLowerInvariant()} to show{(ShownValues.IsDesign(what) ? "" : $" under {under.Name}")}." : "";
    }

    public static void Clear(View view)
    {
        if (SpatialFieldManager.GetSpatialFieldManager(view) is not { } field || field.GetRegisteredResults().Count == 0) return;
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

    /// <summary>A mark in the middle of every member that was checked, coloured by how much of it is used up, and numbered if asked.</summary>
    private static int Use(SpatialFieldManager field, FrameInput frame, FrameReport report, AnalysisResultSchema schema, Drawing.How how)
    {
        var points = new List<XYZ>();
        var values = new List<ValueAtPoint>();
        for (var i = 0; i < frame.Members.Count; i++)
        {
            if (!report.Members[i].Checked || how.Only is { } only && !only.Contains(i)) continue;
            var (a, b) = (frame.Members[i].Start, frame.Members[i].End);
            points.Add(new XYZ((a.X + b.X) / 2 * Feet, (a.Y + b.Y) / 2 * Feet, (a.Z + b.Z) / 2 * Feet));
            var v = new ValueAtPoint(new List<double> { Math.Round(100 * report.Members[i].Use, 1) });
            if (how.Numbers) v.SetFlags((int)ValueAtPointFlags.DisplayText);
            values.Add(v);
        }
        var result = field.RegisterResult(schema);
        if (points.Count > 0) field.UpdateSpatialFieldPrimitive(field.AddSpatialFieldPrimitive(), new FieldDomainPointsByXYZ(points), new FieldValues(values), result);
        return points.Count;
    }

    /// <summary>An arrow under each support, the way it pushes back, with its size.</summary>
    private static int Reactions(SpatialFieldManager field, FrameReport report, ForcesUnder under, AnalysisResultSchema schema)
    {
        var points = new List<XYZ>();
        var values = new List<VectorAtPoint>();
        var most = 0.0;
        for (var i = 0; i < report.Supports.Count && 6 * i + 5 < under.Reactions.Length; i++)
        {
            var up = under.Reactions[6 * i + 2];
            if (Math.Abs(up) < 0.05) continue;
            most = Math.Max(most, Math.Abs(up));
            var at = report.Supports[i].At;
            points.Add(new XYZ(at.X * Feet, at.Y * Feet, at.Z * Feet));
            values.Add(new VectorAtPoint(new List<XYZ> { new(0, 0, Math.Round(up, 1)) }));
        }
        if (most > 0) schema.Scale = 2 * Feet / most; // the largest two metres long
        var result = field.RegisterResult(schema);
        if (points.Count > 0) field.UpdateSpatialFieldPrimitive(field.AddSpatialFieldPrimitive(), new FieldDomainPointsByXYZ(points), new FieldValues(values), result);
        return points.Count;
    }

    private static int Diagrams(SpatialFieldManager field, FrameInput frame, ForcesUnder under, Shown what, AnalysisResultSchema schema, Drawing.How how)
    {
        // Drift is told by how columns move sideways, each drawn the way it moves most.
        var ways = new Point3[what == Shown.Drift ? frame.Members.Count : 0];
        for (var m = 0; m < ways.Length; m++)
        {
            if (frame.Members[m].Role != MemberRole.Column) continue;
            for (var r = 0; r < under.Along[m].Length; r += ForcesUnder.Numbers)
                if (ShownValues.Moved(frame.Members[m], under.Along[m], r) is var u && new Point3(u.X, u.Y, 0) is var side && side.Length > ways[m].Length) ways[m] = side;
            ways[m] = ways[m].Unit();
        }
        double Value(int m, int row) => what == Shown.Drift ? 1000 * ShownValues.Moved(frame.Members[m], under.Along[m], row).Dot(ways[m]) : ShownValues.At(what, frame.Members[m], under.Along[m], row);
        var most = 0.0;
        for (var m = 0; m < frame.Members.Count; m++)
            for (var r = 0; r < under.Along[m].Length; r += ForcesUnder.Numbers) most = Math.Max(most, Math.Abs(Value(m, r)));
        if (most < 1e-3) { field.RegisterResult(schema); return 0; }
        // The largest as deep as a fifth of a usual member.
        var lengths = frame.Members.Select(m => (m.End - m.Start).Length).Order().ToArray();
        schema.Scale = how.Scale * 0.2 * lengths[lengths.Length / 2] * Feet / most;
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
            var side = what switch { Shown.Bending => -1.0 * z, Shown.MinorBending => -1.0 * y, Shown.Deflection => new Point3(0, 0, -1), Shown.Drift => ways[m], _ => z };
            if (side.Length < 0.5) continue;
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
                if (how.Numbers && r == peak && high > 0.1 * most) v.SetFlags((int)ValueAtPointFlags.DisplayText);
                values.Add(v);
            }
            if (places.Count < 2) continue;
            var way = new XYZ(side.X, side.Y, side.Z).Normalize();
            field.UpdateSpatialFieldPrimitive(field.AddSpatialFieldPrimitive(line, Transform.Identity), new FieldDomainPointsByParameter(places), new FieldValues(values, way), result);
            drawn++;
        }
        return drawn;
    }

    private static string StyleName(Shown what) => what switch { Shown.Utilisation or Shown.Status => Marks, Shown.Reactions => Arrows, _ => Diagram };

    private static ElementId? StyleOf(Document doc, Shown what) => AnalysisDisplayStyle.FindByName(doc, StyleName(what)) is { } id && id != ElementId.InvalidElementId ? id : null;

    // Green up to the warning level, amber to 100%, red over it: Revit gives a colour to what lies below its value.
    private static void Colour(AnalysisDisplayColorSettings colours, double warning) =>
        colours.SetIntermediateColors(new List<AnalysisDisplayColorEntry> { new(new Color(44, 140, 85), Math.Clamp(100 * warning, 1, 99.9)), new(new Color(227, 157, 12), 100) });

    /// <summary>Has the marks follow the warning level that was set. Inside a transaction.</summary>
    public static void Warn(Document doc, double warning)
    {
        if (StyleOf(doc, Shown.Utilisation) is not { } id || doc.GetElement(id) is not AnalysisDisplayStyle style) return;
        var colours = style.GetColorSettings();
        Colour(colours, warning);
        style.SetColorSettings(colours);
    }

    /// <summary>The look of every kind of display, made the first time in one step: the only thing this puts in the file, and one the user may change.</summary>
    private static void MakeLooks(Document doc, double warning)
    {
        using var t = new Transaction(doc, "Konstrui: look of results in views");
        t.Start();
        var legend = new AnalysisDisplayLegendSettings { ShowLegend = true, NumberOfSteps = 4, Rounding = 1 };
        // Files from before have it under an older name.
        if (!HasLook(doc, Shown.Utilisation) && AnalysisDisplayStyle.FindByName(doc, MarksBefore) is { } old && doc.GetElement(old) is AnalysisDisplayStyle before) before.Name = Marks;
        if (!HasLook(doc, Shown.Utilisation))
        {
            var colours = new AnalysisDisplayColorSettings { ColorSettingsType = AnalysisDisplayStyleColorSettingsType.SolidColorRanges, MinColor = new Color(44, 140, 85), MaxColor = new Color(208, 45, 30) };
            Colour(colours, warning);
            AnalysisDisplayStyle.CreateAnalysisDisplayStyle(doc, Marks, new AnalysisDisplayMarkersAndTextSettings { MarkerType = AnalysisDisplayStyleMarkerType.Circle, MarkerSize = 3 / 304.8, Rounding = 1, TextLabelType = AnalysisDisplayStyleMarkerTextLabelType.ShowPredefined }, colours, legend);
        }
        if (!HasLook(doc, Shown.Bending)) AnalysisDisplayStyle.CreateAnalysisDisplayStyle(doc, Diagram, new AnalysisDisplayDiagramSettings { Transparency = 40, Rounding = 0.1, OutlineLineWeight = 1, TextLabelType = AnalysisDisplayStyleDiagramTextLabelType.ShowPredefined, FenceType = AnalysisDisplayStyleDiagramFenceType.ShowNone },
            new AnalysisDisplayColorSettings { MinColor = new Color(60, 120, 200), MaxColor = new Color(208, 45, 30) }, legend);
        if (!HasLook(doc, Shown.Reactions)) AnalysisDisplayStyle.CreateAnalysisDisplayStyle(doc, Arrows, new AnalysisDisplayVectorSettings { ArrowLineWeight = 5, ArrowheadScale = AnalysisDisplayStyleVectorArrowheadScale.Length5Percent, VectorPosition = AnalysisDisplayStyleVectorPosition.ToDataPoint, VectorOrientation = AnalysisDisplayStyleVectorOrientation.Linear, VectorTextType = AnalysisDisplayStyleVectorTextType.ShowAll, Rounding = 1 },
            new AnalysisDisplayColorSettings { MinColor = new Color(60, 120, 200), MaxColor = new Color(60, 120, 200) }, new AnalysisDisplayLegendSettings { ShowLegend = true, NumberOfSteps = 0, Rounding = 1 });
        if (t.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit did not take the look of the results.");
    }
}

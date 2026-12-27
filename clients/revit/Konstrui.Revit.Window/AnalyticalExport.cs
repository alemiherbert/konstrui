using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Konstrui.Display;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// Reads the analytical model (members and the outlines of panels) as lines joined at shared
/// points, in metres. Panels are drawn as outlines: there is no mesher yet.
/// </summary>
internal static class AnalyticalExport
{
    private const double FeetToMetres = 0.3048;

    public static DisplayMesh Run(Document doc, out string notes)
    {
        var lines = new LineModelBuilder(tolerance: 0.001);
        int members = 0, panels = 0, failed = 0;
        var buffer = new List<double>(64);

        void AddCurve(Curve? c)
        {
            if (c == null) return;
            buffer.Clear();
            foreach (var p in c.Tessellate())
            {
                buffer.Add(p.X * FeetToMetres);
                buffer.Add(p.Y * FeetToMetres);
                buffer.Add(p.Z * FeetToMetres);
            }
            lines.AddPolyline(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(buffer));
        }

        foreach (var m in new FilteredElementCollector(doc).OfClass(typeof(AnalyticalMember)).Cast<AnalyticalMember>())
        {
            try { AddCurve(m.GetCurve()); members++; }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { failed++; }
        }
        foreach (var p in new FilteredElementCollector(doc).OfClass(typeof(AnalyticalPanel)).Cast<AnalyticalPanel>())
        {
            try
            {
                var loop = p.GetOuterContour();
                if (loop == null) continue;
                foreach (var c in loop) AddCurve(c);
                panels++;
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { failed++; }
        }

        var parts = new List<string> { $"{members:N0} analytical members, {panels:N0} panels (outlines)" };
        if (failed > 0) parts.Add($"{failed:N0} could not be read");
        if (lines.Duplicates > 0) parts.Add($"{lines.Duplicates:N0} repeated segments merged");
        notes = string.Join(", ", parts);
        return lines.Build();
    }
}

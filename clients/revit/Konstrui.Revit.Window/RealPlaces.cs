using Autodesk.Revit.DB;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// Where members really are, seen from the lines they are analysed on: a floor beam hangs under its line by the slab and half its own
/// depth. For drawing results on the real members. Measured on the family's own shape, once for all members of a type that are placed alike.
/// </summary>
internal static class RealPlaces
{
    private static readonly BuiltInParameter[] Placed =
    {
        BuiltInParameter.YZ_JUSTIFICATION, BuiltInParameter.Y_JUSTIFICATION, BuiltInParameter.Y_OFFSET_VALUE, BuiltInParameter.Z_JUSTIFICATION, BuiltInParameter.Z_OFFSET_VALUE,
        BuiltInParameter.START_Y_JUSTIFICATION, BuiltInParameter.START_Y_OFFSET_VALUE, BuiltInParameter.START_Z_JUSTIFICATION, BuiltInParameter.START_Z_OFFSET_VALUE,
        BuiltInParameter.END_Y_JUSTIFICATION, BuiltInParameter.END_Y_OFFSET_VALUE, BuiltInParameter.END_Z_JUSTIFICATION, BuiltInParameter.END_Z_OFFSET_VALUE, BuiltInParameter.STRUCTURAL_BEND_DIR_ANGLE,
    };
    /// <summary>Further off than this it is not the same member any more, metres.</summary>
    private const double Far = 2;
    private const double Metres = 0.3048;

    /// <summary>Whether a view is of the real building. If not, results belong on the lines.</summary>
    public static bool ShowIn(View view)
    {
        var framing = new ElementId(BuiltInCategory.OST_StructuralFraming);
        return !view.AreModelCategoriesHidden && !(view.CanCategoryBeHidden(framing) && view.GetCategoryHidden(framing));
    }

    /// <summary>For each member, from its line to the middle of the real one, metres. Nothing for one that has no real one, or that can't be measured.</summary>
    public static Point3[] Of(Document doc, FrameInput frame)
    {
        var alike = new Dictionary<string, (double Y, double Z)>();
        var all = new Point3[frame.Members.Count];
        for (var i = 0; i < all.Length; i++)
        {
            var m = frame.Members[i];
            if (m.Physical == 0 || doc.GetElement(new ElementId(m.Physical)) is not FamilyInstance real) continue;
            try
            {
                var x = (m.End - m.Start).Unit();
                var (y, z) = MemberAxes.Of(m);
                // Any place on the line it was drawn by; a column's goes up from its point.
                if ((real.Location switch { LocationCurve c => c.Curve.GetEndPoint(0), LocationPoint p => p.Point, _ => null }) is not { } on) continue;
                var line = new Point3(on.X * Metres, on.Y * Metres, on.Z * Metres) - m.Start;
                var key = real.GetTypeId().Value + "|" + string.Join("|", Placed.Select(p => real.get_Parameter(p) is { } v ? v.StorageType == StorageType.Integer ? v.AsInteger().ToString() : v.AsDouble().ToString("0.0000") : ""));
                if (!alike.TryGetValue(key, out var off)) alike[key] = off = Middle(real, m, y, z) is { } middle ? (middle.Dot(y) - line.Dot(y), middle.Dot(z) - line.Dot(z)) : (0, 0);
                var to = (line.Dot(y) + off.Y) * y + (line.Dot(z) + off.Z) * z;
                if (to.Length < Far) all[i] = to;
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex) { ViewerLog.Write($"finding where {m.Name} is: {ex.Message}"); }
        }
        return all;
    }

    /// <summary>From a member's start to the middle of the real one's section, across the member. By its overall size, as sections are drawn.</summary>
    private static Point3? Middle(FamilyInstance real, FrameMember m, Point3 y, Point3 z)
    {
        double y0 = double.MaxValue, y1 = double.MinValue, z0 = double.MaxValue, z1 = double.MinValue;
        void Look(GeometryElement? all)
        {
            foreach (var g in all ?? Enumerable.Empty<GeometryObject>())
                if (g is GeometryInstance i) Look(i.GetInstanceGeometry());
                else if (g is Solid { Volume: > 0 } s)
                    foreach (Edge e in s.Edges)
                        foreach (var p in e.Tessellate())
                        {
                            var v = new Point3(p.X * Metres, p.Y * Metres, p.Z * Metres) - m.Start;
                            double a = v.Dot(y), b = v.Dot(z);
                            (y0, y1, z0, z1) = (Math.Min(y0, a), Math.Max(y1, a), Math.Min(z0, b), Math.Max(z1, b));
                        }
        }
        Look(real.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine }));
        return y1 < y0 ? null : (y0 + y1) / 2 * y + (z0 + z1) / 2 * z;
    }
}

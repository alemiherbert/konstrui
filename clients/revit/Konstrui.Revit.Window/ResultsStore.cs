using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// Keeps an analysis in the Revit file as Revit's own kind of results. Analyze > Results Explorer then draws them on
/// the analytical model, adds the load cases up by the file's own load combinations, and goes on doing so after the
/// file is closed and opened again, with or without Konstrui.
/// The store comes with Revit as an add-in of its own, not in the API that add-ins are built against, so it is
/// found among what Revit has loaded and called by name. It takes metres, newtons, newton-metres and radians, in the
/// analytical member's own directions, and only results under load cases.
/// </summary>
internal sealed class ResultsStore
{
    /// <summary>One set for each file: keeping results again replaces the ones before.</summary>
    private static readonly Guid Set = new("5D0F6B0E-6B1B-4B57-9C0A-3E0B7B1D7C11");
    private const string Space = "Autodesk.Revit.DB.ResultsBuilder.";
    private readonly Assembly _store;
    private readonly Type _access, _units, _kinds, _linear, _domain;

    private ResultsStore(Assembly store)
    {
        _store = store;
        (_access, _units, _kinds, _linear, _domain) = (Of("ResultsAccess"), Of("UnitsSystem"), Of("ResultsPackageTypes"), Of("LinearResultType"), Of("DomainResultType"));
    }

    private Type Of(string name) => _store.GetType(Space + name, throwOnError: true)!;

    /// <summary>Revit's results store, or null when this Revit runs without it.</summary>
    public static ResultsStore? Find()
    {
        var store = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Autodesk.ResultsBuilder.DBApplication");
        try { return store == null ? null : new(store); }
        catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException) { ViewerLog.Write("Revit's results store is of a kind Konstrui does not know: " + ex.Message); return null; }
    }

    /// <summary>Writes the forces and movement under every load case. Inside a transaction. Returns how many members have results.</summary>
    public int Keep(Document doc, FrameInput frame, FrameReport report)
    {
        var access = Call(_access, null, "CreateResultsAccess", doc)!;
        // Results Explorer, when open, answers a deleted set with a change of its own, which Revit refuses in the middle of ours: the old set is written over.
        var old = Call(_access, access, "GetResultsPackage", Set);
        var (oldMembers, oldLoads) = (Ids(old, "ElementIds"), Ids(old, "LoadCaseIds"));
        var into = old != null ? Call(_access, access, "UpdateResultsPackage", Set)!
            : Call(_access, access, "CreateResultsPackage", Set, "Konstrui", Enum.Parse(_units, "Metric"), Enum.Parse(_kinds, "Static"))!;
        void Say(string what, object value) => Call(into.GetType(), into, what, value);
        Say("SetModelName", doc.Title);
        Say("SetAnalysisName", "Konstrui");
        Say("SetProviderName", "Konstrui");
        Say("SetVendorId", "KONSTRUI");
        Say("SetVendorDescription", "Konstrui");
        Say("SetDescription", $"Each load case by itself, first order.{(report.Forces.FirstOrDefault(f => f.WithOwnWeight && f.Element != 0) is { } dead ? $" The frame's own weight is in {dead.Name}." : "")}");
        Say("SetCreationTime", DateTimeOffset.Now);

        // A curved member is several straight ones in the frame, one after the other.
        var members = Enumerable.Range(0, frame.Members.Count).GroupBy(i => frame.Members[i].Element).ToArray();
        var quantities = new[] { "Fx", "Fy", "Fz", "Mx", "My", "Mz", "Ux", "Uy", "Uz" }.Select(q => Enum.Parse(_linear, q)).ToArray();
        var along = Enum.Parse(_domain, "X");
        var written = new HashSet<(long Member, long Load)>();
        foreach (var under in report.Forces)
        {
            if (under.Element == 0 || doc.GetElement(new ElementId(under.Element)) is not LoadCase load) continue;
            foreach (var m in members)
            {
                if (doc.GetElement(new ElementId(m.Key)) is not AnalyticalMember a) continue;
                var (at, values) = InOwnDirections(a, m, frame, under);
                if (at.Count < 2) continue;
                Call(into.GetType(), into, "SetBarResult", a.Id, load.Id, along, at);
                for (var q = 0; q < quantities.Length; q++) Call(into.GetType(), into, "SetBarResult", a.Id, load.Id, quantities[q], values[q]);
                written.Add((m.Key, under.Element));
            }
        }
        // The store keeps what a new set says nothing about: the results of a load case that has no loads any more, say. They are written over with nothing.
        foreach (var load in oldLoads.Union(written.Select(w => w.Load)))
            foreach (var m in oldMembers)
            {
                if (written.Contains((m, load)) || doc.GetElement(new ElementId(load)) is not LoadCase || doc.GetElement(new ElementId(m)) is not AnalyticalMember a) continue;
                Call(into.GetType(), into, "SetBarResult", a.Id, new ElementId(load), along, new List<double> { 0, a.GetCurve().Length * 0.3048 });
                foreach (var q in quantities) Call(into.GetType(), into, "SetBarResult", a.Id, new ElementId(load), q, new List<double> { 0, 0 });
            }
        Call(into.GetType(), into, "SetResultsStatus", Enum.Parse(Of("ResultsStatus"), "Available"));
        Call(into.GetType(), into, "Finish");
        return written.Select(w => w.Member).Distinct().Count();
    }

    private static long[] Ids(object? package, string which) => ((package?.GetType().GetProperty(which)?.GetValue(package) as System.Collections.IEnumerable)?.OfType<ElementId>() ?? Enumerable.Empty<ElementId>()).Select(id => id.Value).ToArray();

    /// <summary>A member's results in SI and in the directions of Revit's analytical member, which need not be the real one's.</summary>
    private static (List<double> At, List<double>[] Values) InOwnDirections(AnalyticalMember a, IEnumerable<int> pieces, FrameInput frame, ForcesUnder under)
    {
        var axes = a.GetTransform();
        var at = new List<double>();
        var values = Enumerable.Range(0, 9).Select(_ => new List<double>()).ToArray();
        var from = 0.0;
        foreach (var i in pieces)
        {
            var m = frame.Members[i];
            var (y, z) = MemberAxes.Of(m);
            var rows = under.Along[i];
            // How Konstrui's directions across the member lie in Revit's.
            double yy = y.X * axes.BasisY.X + y.Y * axes.BasisY.Y + y.Z * axes.BasisY.Z, yz = y.X * axes.BasisZ.X + y.Y * axes.BasisZ.Y + y.Z * axes.BasisZ.Z;
            double zy = z.X * axes.BasisY.X + z.Y * axes.BasisY.Y + z.Z * axes.BasisY.Z, zz = z.X * axes.BasisZ.X + z.Y * axes.BasisZ.Y + z.Z * axes.BasisZ.Z;
            for (var r = 0; r < rows.Length; r += ForcesUnder.Numbers)
            {
                double V(int c) => rows[r + c];
                at.Add(from + V(0));
                values[0].Add(1000 * V(1));
                values[1].Add(1000 * (V(2) * yy + V(3) * zy));
                values[2].Add(1000 * (V(2) * yz + V(3) * zz));
                values[3].Add(1000 * V(4));
                values[4].Add(1000 * (V(6) * yz + V(5) * zz)); // a moment goes by the side it pulls
                values[5].Add(1000 * (V(6) * yy + V(5) * zy));
                values[6].Add(V(7));
                values[7].Add(V(8) * yy + V(9) * zy);
                values[8].Add(V(8) * yz + V(9) * zz);
            }
            from += (m.End - m.Start).Length;
        }
        return (at, values);
    }

    /// <summary>Calls the method that takes these, and lets its own error through.</summary>
    private static object? Call(Type type, object? on, string name, params object[] with)
    {
        var method = type.GetMethods().FirstOrDefault(m => m.Name == name && m.GetParameters() is var p && p.Length == with.Length && p.Zip(with).All(x => x.First.ParameterType.IsInstanceOfType(x.Second)))
            ?? throw new MissingMethodException(type.FullName, name);
        try { return method.Invoke(on, with); }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}

/// <summary>A frame member's own directions, as the analysis takes them: z the way its web runs, y across.</summary>
internal static class MemberAxes
{
    public static (Point3 Y, Point3 Z) Of(FrameMember m)
    {
        var x = (m.End - m.Start).Unit();
        var z = m.Web - m.Web.Dot(x) * x;
        if (z.Length < 1e-3) z = Math.Abs(x.Z) < 0.9 ? new Point3(0, 0, 1) - x.Z * x : new Point3(0, 1, 0) - x.Y * x;
        z = z.Unit();
        return (z.Cross(x), z);
    }
}

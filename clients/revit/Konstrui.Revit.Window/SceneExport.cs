using Autodesk.Revit.DB;
using Konstrui.Scene;
using View = Autodesk.Revit.DB.View;

namespace Konstrui.Revit.Window;

/// <summary>
/// Turns what a 3D view shows into a <see cref="SceneModel"/> with Revit's own exporter. Family
/// types drawn many times are kept once and drawn as copies on the graphics card.
/// Runs on Revit's thread (the API allows no other); the window keeps working meanwhile.
/// </summary>
internal sealed class SceneExport : IExportContext
{
    private const double FeetToMetres = 0.3048;
    private readonly SceneBuilder _b;
    private readonly Stack<int> _scopes = new();
    private readonly Stack<Document> _files = new(); // the file, and any linked ones being read inside it
    private int _nextScope;
    private ElementId? _leftOut;
    private readonly View3D _view;
    private readonly double[] _around = { double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue }; // least and most x y z, feet
    private double[] _points = new double[3 * 1024];
    private double[] _normals = new double[3 * 1024];
    private int[] _facets = new int[3 * 1024];

    private SceneExport(Document doc, View3D view, SceneBuilderOptions options)
    {
        _view = view;
        _files.Push(doc);
        _b = new SceneBuilder(options);
        _scopes.Push(0);
    }

    /// <summary>The view to read: the active 3D view, else the one shown before, else the default {3D} view.</summary>
    public static View3D? PickView(Document doc, View? active, ElementId? before)
    {
        if (active is View3D { IsTemplate: false } a) return a;
        if (before != null && doc.GetElement(before) is View3D { IsTemplate: false } b) return b;
        return new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
            .Where(v => !v.IsTemplate)
            .OrderByDescending(v => v.Name == "{3D}")
            .FirstOrDefault(v => v.Name == "{3D}");
    }

    /// <summary>How Revit's own view looks at the model, and where true north is.</summary>
    public static ViewerView LookOf(Document doc, View3D view)
    {
        var (yaw, pitch) = Along(view);
        return new ViewerView(yaw, pitch, !view.IsPerspective, doc.ActiveProjectLocation?.GetProjectPosition(XYZ.Zero)?.Angle ?? 0);
    }

    /// <summary>The file's views that look along some direction, by kind: what "Orient to View" on the view cube offers.</summary>
    public static IReadOnlyList<NamedView> Views(Document doc)
    {
        (int, string)? Kind(ViewType t) => t switch
        {
            ViewType.FloorPlan => (0, "Floor Plans"), ViewType.EngineeringPlan => (1, "Structural Plans"), ViewType.CeilingPlan => (2, "Reflected Ceiling Plans"),
            ViewType.AreaPlan => (3, "Area Plans"), ViewType.Elevation => (4, "Elevations"), ViewType.Section => (5, "Sections"), ViewType.ThreeD => (6, "3D Views"),
            _ => null,
        };
        var all = new List<(int Order, NamedView View)>();
        foreach (var v in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
        {
            if (v.IsTemplate || Kind(v.ViewType) is not var (order, group)) continue;
            try
            {
                var (yaw, pitch) = Along(v);
                all.Add((order, new NamedView(group, v.Name, yaw, pitch)));
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { /* a view with no direction to give */ }
        }
        return all.OrderBy(v => v.Order).ThenBy(v => v.View.Name, StringComparer.CurrentCultureIgnoreCase).Select(v => v.View).ToArray();
    }

    /// <summary>Which way a view looks, as a yaw and a pitch in radians (see <see cref="ViewerView"/>).</summary>
    private static (double Yaw, double Pitch) Along(View view)
    {
        XYZ ahead, up;
        if (view is View3D v)
        {
            var o = v.GetOrientation();
            (ahead, up) = (o.ForwardDirection, o.UpDirection);
        }
        else (ahead, up) = (-view.ViewDirection, view.UpDirection);
        // Looking straight down or up, only what is up on screen says how the view is turned.
        var yaw = Math.Abs(ahead.Z) < 0.9999 ? Math.Atan2(ahead.X, ahead.Y) : ahead.Z < 0 ? Math.Atan2(up.X, up.Y) : Math.Atan2(-up.X, -up.Y);
        return (yaw, Math.Asin(Math.Clamp(-ahead.Z, -1, 1)));
    }

    /// <param name="around">How far the levels and grids in the view reach (see <see cref="ViewerModel.Around"/>).</param>
    public static SceneModel Run(Document doc, View3D view, CancellationToken cancel, out string notes, out SceneBounds around)
    {
        var context = new SceneExport(doc, view, new SceneBuilderOptions { UnitsToMetres = FeetToMetres, Cancel = cancel });
        using var exporter = new CustomExporter(doc, context)
        {
            IncludeGeometricObjects = false,
            ShouldStopOnError = false,
        };
        exporter.Export(view);
        var model = context._b.Build();
        around = context.Around(model.Origin);
        notes = context._b.UnbalancedCalls > 0 ? $"Revit's exporter gave {context._b.UnbalancedCalls} unmatched begin/end calls; the scene was kept." : "";
        return model;
    }

    public bool Start() => true;
    public void Finish() { }
    public bool IsCanceled() => _b.IsCancelled;

    public RenderNodeAction OnViewBegin(ViewNode node) => RenderNodeAction.Proceed;
    public void OnViewEnd(ElementId elementId) { }

    public RenderNodeAction OnElementBegin(ElementId elementId)
    {
        // The heads of levels and grids come as loose filled shapes, without their lines and text.
        if (_files.Peek().GetElement(elementId) is { Category.CategoryType: CategoryType.Annotation } mark)
        {
            // Not those of a linked file, which have no size in this view.
            if (_files.Count == 1 && mark.Category.BuiltInCategory is (BuiltInCategory.OST_Levels or BuiltInCategory.OST_Grids)) Reaches(mark);
            _leftOut = elementId;
            return RenderNodeAction.Skip;
        }
        _leftOut = null; // a linked file may use the same number for something else
        _b.BeginElement(elementId.Value);
        return RenderNodeAction.Proceed;
    }

    /// <summary>Makes room for something that is not drawn: Revit counts it in what a view shows.</summary>
    private void Reaches(Element mark)
    {
        BoundingBoxXYZ? box;
        try { box = mark.get_BoundingBox(_view); }
        catch (Autodesk.Revit.Exceptions.ApplicationException) { return; }
        if (box == null) return;
        for (var i = 0; i < 8; i++)
        {
            var p = box.Transform.OfPoint(new XYZ((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z));
            for (var k = 0; k < 3; k++) (_around[k], _around[k + 3]) = (Math.Min(_around[k], p[k]), Math.Max(_around[k + 3], p[k]));
        }
    }

    private SceneBounds Around(SceneOrigin origin)
    {
        if (_around[0] > _around[3]) return SceneBounds.Empty;
        var m = Array.ConvertAll(_around, feet => feet * FeetToMetres);
        return new SceneBounds(origin.ToScene(m[0], m[1], m[2]), origin.ToScene(m[3], m[4], m[5]));
    }

    public void OnElementEnd(ElementId elementId)
    {
        if (elementId == _leftOut) _leftOut = null;
        else _b.EndElement();
    }

    public RenderNodeAction OnInstanceBegin(InstanceNode node)
    {
        // The same symbol geometry in a linked file is a different family: key it by link too.
        var key = $"{_scopes.Peek()}:{node.GetSymbolGeometryId().AsUniqueIdentifier()}";
        return _b.BeginInstance(key, ToAffine(node.GetTransform())) ? RenderNodeAction.Proceed : RenderNodeAction.Skip;
    }

    public void OnInstanceEnd(InstanceNode node) =>
        _b.EndInstance($"{_scopes.Peek()}:{node.GetSymbolGeometryId().AsUniqueIdentifier()}");

    public RenderNodeAction OnLinkBegin(LinkNode node)
    {
        _scopes.Push(++_nextScope);
        _files.Push(node.GetDocument() ?? _files.Peek());
        _b.BeginLink(ToAffine(node.GetTransform()));
        return RenderNodeAction.Proceed;
    }

    public void OnLinkEnd(LinkNode node)
    {
        _b.EndLink();
        if (_scopes.Count > 1) _scopes.Pop();
        if (_files.Count > 1) _files.Pop();
    }

    public RenderNodeAction OnFaceBegin(FaceNode node) => RenderNodeAction.Proceed;
    public void OnFaceEnd(FaceNode node) { }
    public void OnRPC(RPCNode node) { }
    public void OnLight(LightNode node) { }

    public void OnMaterial(MaterialNode node)
    {
        var c = node.Color;
        _b.SetMaterial(c != null && c.IsValid ? Rgba.FromRevit(c.Red, c.Green, c.Blue, node.Transparency) : Rgba.Default);
    }

    public void OnPolymesh(PolymeshTopology mesh)
    {
        var np = mesh.NumberOfPoints;
        var nf = mesh.NumberOfFacets;
        var nn = mesh.NumberOfNormals;
        if (np < 3 || nf < 1) return;
        Grow(ref _points, 3 * np);
        Grow(ref _normals, 3 * nn);
        Grow(ref _facets, 3 * nf);
        var pts = mesh.GetPoints();
        for (var i = 0; i < np; i++) { var p = pts[i]; _points[3 * i] = p.X; _points[3 * i + 1] = p.Y; _points[3 * i + 2] = p.Z; }
        var nrm = mesh.GetNormals();
        for (var i = 0; i < nn; i++) { var n = nrm[i]; _normals[3 * i] = n.X; _normals[3 * i + 1] = n.Y; _normals[3 * i + 2] = n.Z; }
        var fac = mesh.GetFacets();
        for (var i = 0; i < nf; i++) { var f = fac[i]; _facets[3 * i] = f.V1; _facets[3 * i + 1] = f.V2; _facets[3 * i + 2] = f.V3; }
        var dist = mesh.DistributionOfNormals switch
        {
            DistributionOfNormals.AtEachPoint => NormalDistribution.AtEachPoint,
            DistributionOfNormals.OnEachFacet => NormalDistribution.OnEachFacet,
            _ => NormalDistribution.OnePerFace,
        };
        _b.AddPolymesh(_points.AsSpan(0, 3 * np), _normals.AsSpan(0, 3 * nn), dist, _facets.AsSpan(0, 3 * nf));
    }

    private static void Grow<T>(ref T[] a, int n)
    {
        if (a.Length < n) a = new T[Math.Max(n, a.Length * 2)];
    }

    internal static Affine3d ToAffine(Transform t) => new(
        t.BasisX.X, t.BasisX.Y, t.BasisX.Z,
        t.BasisY.X, t.BasisY.Y, t.BasisY.Z,
        t.BasisZ.X, t.BasisZ.Y, t.BasisZ.Z,
        t.Origin.X, t.Origin.Y, t.Origin.Z);
}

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
    private int _nextScope;
    private double[] _points = new double[3 * 1024];
    private double[] _normals = new double[3 * 1024];
    private int[] _facets = new int[3 * 1024];

    private SceneExport(SceneBuilderOptions options)
    {
        _b = new SceneBuilder(options);
        _scopes.Push(0);
    }

    /// <summary>The view to read: the active 3D view, else the default {3D} view.</summary>
    public static View3D? PickView(Document doc, View? active)
    {
        if (active is View3D { IsTemplate: false } a) return a;
        return new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
            .Where(v => !v.IsTemplate)
            .OrderByDescending(v => v.Name == "{3D}")
            .FirstOrDefault(v => v.Name == "{3D}");
    }

    public static SceneModel Run(Document doc, View3D view, CancellationToken cancel, out string notes)
    {
        var context = new SceneExport(new SceneBuilderOptions { UnitsToMetres = FeetToMetres, Cancel = cancel });
        using var exporter = new CustomExporter(doc, context)
        {
            IncludeGeometricObjects = false,
            ShouldStopOnError = false,
        };
        exporter.Export(view);
        var model = context._b.Build();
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
        _b.BeginElement(elementId.Value);
        return RenderNodeAction.Proceed;
    }

    public void OnElementEnd(ElementId elementId) => _b.EndElement();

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
        _b.BeginLink(ToAffine(node.GetTransform()));
        return RenderNodeAction.Proceed;
    }

    public void OnLinkEnd(LinkNode node)
    {
        _b.EndLink();
        if (_scopes.Count > 1) _scopes.Pop();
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

using Konstrui.Scene;

namespace Konstrui.Scene.Tests;

/// <summary>Small polymeshes, as Revit hands them to an export context.</summary>
internal static class Meshes
{
    /// <summary>A right triangle in the XY plane with legs of <paramref name="size"/>, normal +z.</summary>
    public static (double[] Points, double[] Normals, int[] Facets) Triangle(double size = 1, double x = 0, double y = 0, double z = 0) =>
        (new[] { x, y, z, x + size, y, z, x, y + size, z }, new[] { 0.0, 0, 1 }, new[] { 0, 1, 2 });

    /// <summary>An axis-aligned box: 8 points, 12 triangles, normals one per facet.</summary>
    public static (double[] Points, double[] Normals, int[] Facets) Box(double sx = 1, double sy = 1, double sz = 1, double x = 0, double y = 0, double z = 0)
    {
        var pts = new List<double>();
        for (var i = 0; i < 8; i++) { pts.Add(x + ((i & 1) != 0 ? sx : 0)); pts.Add(y + ((i & 2) != 0 ? sy : 0)); pts.Add(z + ((i & 4) != 0 ? sz : 0)); }
        int[] f =
        {
            0, 2, 1, 1, 2, 3, // bottom (-z)
            4, 5, 6, 5, 7, 6, // top (+z)
            0, 1, 4, 1, 5, 4, // front (-y)
            2, 6, 3, 3, 6, 7, // back (+y)
            0, 4, 2, 2, 4, 6, // left (-x)
            1, 3, 5, 3, 7, 5, // right (+x)
        };
        double[] n =
        {
            0, 0, -1, 0, 0, -1, 0, 0, 1, 0, 0, 1, 0, -1, 0, 0, -1, 0,
            0, 1, 0, 0, 1, 0, -1, 0, 0, -1, 0, 0, 1, 0, 0, 1, 0, 0,
        };
        return (pts.ToArray(), n, f);
    }

    public static void Add(this SceneBuilder b, (double[] Points, double[] Normals, int[] Facets) m, NormalDistribution d = NormalDistribution.OnEachFacet) =>
        b.AddPolymesh(m.Points, m.Normals, d, m.Facets);

    /// <summary>All triangles of a batch as world-space corner triples (static batch, or definition placed by an instance).</summary>
    public static IEnumerable<(System.Numerics.Vector3 A, System.Numerics.Vector3 B, System.Numerics.Vector3 C)> Triangles(SceneBatch batch, InstanceTransform? t = null)
    {
        foreach (var list in new[] { batch.Opaque, batch.Transparent })
            for (var i = 0; i < list.Length; i += 3)
            {
                System.Numerics.Vector3 P(uint k) => t is { } tt ? tt.OfPoint(batch.Vertices[k].Position) : batch.Vertices[k].Position;
                yield return (P(list[i]), P(list[i + 1]), P(list[i + 2]));
            }
    }

    /// <summary>Every drawn triangle of a scene, instances expanded.</summary>
    public static List<(System.Numerics.Vector3 A, System.Numerics.Vector3 B, System.Numerics.Vector3 C)> AllTriangles(SceneModel s)
    {
        var all = Triangles(s.Static).ToList();
        foreach (var d in s.Definitions)
            foreach (var inst in d.Instances)
                all.AddRange(Triangles(d.Batch, inst.Transform));
        return all;
    }
}

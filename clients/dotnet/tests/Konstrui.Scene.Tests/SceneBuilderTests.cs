using System.Numerics;
using Konstrui.Scene;

namespace Konstrui.Scene.Tests;

public class SceneBuilderTests
{
    private static void Near(Vector3 expected, Vector3 actual, float tol = 1e-5f) =>
        Assert.True((expected - actual).Length() <= tol, $"expected {expected}, got {actual}");

    [Fact]
    public void Static_geometry_is_scaled_to_metres_and_moved_to_the_origin()
    {
        var b = new SceneBuilder(new SceneBuilderOptions { UnitsToMetres = 0.3048 });
        b.BeginElement(7);
        b.Add(Meshes.Triangle(10, 100, 200, 30)); // feet
        b.EndElement();
        var s = b.Build();

        // Origin is the first point in metres, rounded.
        Assert.Equal(new SceneOrigin(Math.Round(30.48), Math.Round(60.96), Math.Round(9.144)), s.Origin);
        var tri = Meshes.AllTriangles(s).Single();
        Near(s.Origin.ToScene(30.48, 60.96, 9.144), tri.A);
        Near(s.Origin.ToScene(33.528, 60.96, 9.144), tri.B);
        Near(s.Origin.ToScene(30.48, 64.008, 9.144), tri.C);
        Assert.Equal(1, s.Stats.Elements);
        Assert.Equal(1, s.Stats.TrianglesKept);
        Assert.Equal(0, b.UnbalancedCalls);
    }

    [Fact]
    public void Far_from_the_survey_point_precision_stays_below_a_tenth_of_a_millimetre()
    {
        // A building 3 000 km from the project origin: raw floats would be off by ~0.25 m.
        const double far = 3_000_000;
        var b = new SceneBuilder();
        b.BeginElement(1);
        b.Add(Meshes.Triangle(0.001, far + 0.1234, far - 0.5678, 12.3456));
        b.EndElement();
        var s = b.Build();
        var t = Meshes.AllTriangles(s).Single();
        Assert.Equal(0.001, (double)(t.B - t.A).Length(), 6);
        var back = new Vector3D(t.A, s.Origin);
        Assert.Equal(far + 0.1234, back.X, 4);
        Assert.Equal(far - 0.5678, back.Y, 4);
        Assert.Equal(12.3456, back.Z, 4);
    }

    private readonly record struct Vector3D(double X, double Y, double Z)
    {
        public Vector3D(Vector3 v, SceneOrigin o) : this(v.X + o.X, v.Y + o.Y, v.Z + o.Z) { }
    }

    [Fact]
    public void A_given_origin_is_used_as_is()
    {
        var o = new SceneOrigin(10, 20, 0);
        var b = new SceneBuilder(new SceneBuilderOptions { Origin = o });
        b.BeginElement(1);
        b.Add(Meshes.Triangle(1, 11, 22, 3));
        b.EndElement();
        var s = b.Build();
        Assert.Equal(o, s.Origin);
        Near(new Vector3(1, 2, 3), Meshes.AllTriangles(s).Single().A);
    }

    [Fact]
    public void Repeated_family_geometry_is_stored_once_and_placed_by_instances()
    {
        var b = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
        for (var i = 0; i < 5; i++)
        {
            b.BeginElement(100 + i);
            var keep = b.BeginInstance("chair", Affine3d.Translation(i * 2, 0, 0).Then(Affine3d.RotationZ(i * 0.3)));
            Assert.Equal(i == 0, keep);
            if (keep) b.Add(Meshes.Box());
            b.EndInstance("chair");
            b.EndElement();
        }
        var s = b.Build();
        Assert.Empty(s.Static.Vertices);
        var d = Assert.Single(s.Definitions);
        Assert.Equal(12, d.Batch.TriangleCount);
        Assert.Equal(5, d.Instances.Length);
        Assert.Equal(new long[] { 100, 101, 102, 103, 104 }, d.Instances.Select(x => x.ElementId));
        Assert.Equal(60, s.DrawnTriangles);
        Assert.Equal(4, s.Stats.InstancesSkipped);
        Assert.True(b.EndCalledAfterSkip);
        Assert.Equal(0, b.UnbalancedCalls);

        // Instance 3 places the box's corner (1,1,1) where the transform says.
        var t3 = Affine3d.Translation(6, 0, 0).Then(Affine3d.RotationZ(0.9));
        var (ex, ey, ez) = t3.OfPoint(1, 1, 1);
        var corner = d.Batch.Vertices.Select(v => d.Instances[3].Transform.OfPoint(v.Position))
            .OrderBy(p => (p - new Vector3((float)ex, (float)ey, (float)ez)).Length()).First();
        Near(new Vector3((float)ex, (float)ey, (float)ez), corner);
    }

    [Fact]
    public void Skipped_instances_work_whether_or_not_the_source_reports_their_end()
    {
        SceneModel Run(bool reportEnd, out SceneBuilder b)
        {
            b = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
            for (var i = 0; i < 3; i++)
            {
                b.BeginElement(i);
                if (b.BeginInstance("k", Affine3d.Translation(i, 0, 0)))
                {
                    b.Add(Meshes.Triangle());
                    b.EndInstance("k");
                }
                else if (reportEnd) b.EndInstance("k");
                // Static geometry after the instance, still inside the element.
                b.Add(Meshes.Triangle(1, 0, 0, 5 + i));
                b.EndElement();
            }
            return b.Build();
        }
        var with = Run(true, out var bw);
        var without = Run(false, out var bo);
        Assert.True(bw.EndCalledAfterSkip);
        Assert.False(bo.EndCalledAfterSkip);
        Assert.Equal(0, bw.UnbalancedCalls);
        Assert.Equal(0, bo.UnbalancedCalls);
        foreach (var s in new[] { with, without })
        {
            Assert.Equal(3, s.Static.TriangleCount); // the static triangles were not swallowed by a skipped frame
            Assert.Equal(3, s.Definitions.Single().Instances.Length);
            // Static triangle i sits at z = 5 + i, untouched by instance transforms.
            Assert.Equal(new[] { 5f, 6f, 7f }, Meshes.Triangles(s.Static).Select(t => t.A.Z).OrderBy(z => z));
        }
    }

    [Fact]
    public void Nested_instances_are_flattened_into_the_outer_definition()
    {
        var b = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
        for (var i = 0; i < 2; i++)
        {
            b.BeginElement(i);
            if (b.BeginInstance("table", Affine3d.Translation(10 * i, 0, 0)))
            {
                b.Add(Meshes.Box(2, 1, 0.1, 0, 0, 0.7)); // top
                for (var leg = 0; leg < 4; leg++)
                {
                    Assert.True(b.BeginInstance("leg", Affine3d.Translation(leg % 2 * 1.9, leg / 2 * 0.9, 0)));
                    b.Add(Meshes.Box(0.1, 0.1, 0.7));
                    b.EndInstance("leg");
                }
                b.EndInstance("table");
            }
            else b.EndInstance("table");
            b.EndElement();
        }
        var s = b.Build();
        var d = Assert.Single(s.Definitions);
        Assert.Equal("table", d.Key);
        Assert.Equal(5 * 12, d.Batch.TriangleCount);
        Assert.Equal(2, d.Instances.Length);
        // Leg 3 of table 1 reaches x = 10 + 1.9 + 0.1 = 12.
        var maxX = Meshes.AllTriangles(s).SelectMany(t => new[] { t.A.X, t.B.X, t.C.X }).Max();
        Assert.Equal(12f, maxX, 4);
    }

    [Fact]
    public void Geometry_used_once_is_baked_into_the_static_batch()
    {
        var b = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
        b.BeginElement(42);
        b.BeginInstance("unique", Affine3d.Translation(5, 0, 0));
        b.SetMaterial(new Rgba(10, 20, 30));
        b.Add(Meshes.Box());
        b.EndInstance("unique");
        b.EndElement();
        var s = b.Build();
        Assert.Empty(s.Definitions);
        Assert.Equal(1, s.Stats.DefinitionsBaked);
        Assert.Equal(12, s.Static.TriangleCount);
        Assert.All(s.Static.Vertices, v => Assert.InRange(v.X, 5f, 6f));
        Assert.All(s.Static.Vertices, v => Assert.Equal(new Rgba(10, 20, 30).Packed, v.Rgba));
        var span = Assert.Single(s.Static.Elements);
        Assert.Equal(42, span.ElementId);
        Assert.Equal(36, span.IndexCount);
    }

    [Fact]
    public void Baked_normals_are_rotated_with_the_instance()
    {
        var b = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
        b.BeginElement(1);
        // Rotate 90° about z: a +x normal becomes +y.
        b.BeginInstance("u", Affine3d.RotationZ(Math.PI / 2));
        b.AddPolymesh(new double[] { 0, 0, 0, 0, 1, 0, 0, 0, 1 }, new double[] { 1, 0, 0 }, NormalDistribution.OnePerFace, new[] { 0, 1, 2 });
        b.EndInstance("u");
        b.EndElement();
        var s = b.Build();
        Assert.All(s.Static.Vertices, v => Near(Vector3.UnitY, v.Normal, 1e-3f));
    }

    [Fact]
    public void Instancing_can_be_turned_off()
    {
        var b = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero, UseInstancing = false });
        for (var i = 0; i < 3; i++)
        {
            b.BeginElement(i);
            Assert.True(b.BeginInstance("k", Affine3d.Translation(i, 0, 0)));
            b.Add(Meshes.Triangle());
            b.EndInstance("k");
            b.EndElement();
        }
        var s = b.Build();
        Assert.Empty(s.Definitions);
        Assert.Equal(3, s.Static.TriangleCount);
        Assert.Equal(new[] { 0f, 1f, 2f }, Meshes.Triangles(s.Static).Select(t => t.A.X).OrderBy(x => x));
    }

    [Fact]
    public void The_same_family_in_two_links_is_kept_apart()
    {
        var b = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
        for (var link = 0; link < 2; link++)
        {
            b.BeginElement(1000 + link);
            b.BeginLink(Affine3d.Translation(0, 100 * link, 0));
            for (var i = 0; i < 2; i++)
            {
                b.BeginElement(i);
                if (b.BeginInstance("door", Affine3d.Translation(i, 0, 0))) { b.Add(Meshes.Triangle()); }
                b.EndInstance("door");
                b.EndElement();
            }
            b.EndLink();
            b.EndElement();
        }
        var s = b.Build();
        Assert.Equal(2, s.Definitions.Count);
        Assert.All(s.Definitions, d => Assert.Equal(2, d.Instances.Length));
        // Link 1's doors are 100 m away in y.
        var ys = Meshes.AllTriangles(s).Select(t => t.A.Y).OrderBy(y => y).ToArray();
        Assert.Equal(new[] { 0f, 0f, 100f, 100f }, ys);
    }

    [Fact]
    public void Transparent_materials_go_to_their_own_list_and_spans_name_elements()
    {
        var b = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
        b.BeginElement(1);
        b.Add(Meshes.Box());
        b.EndElement();
        b.BeginElement(2);
        b.SetMaterial(Rgba.FromRevit(100, 150, 200, 0.5));
        b.Add(Meshes.Triangle());
        b.EndElement();
        var s = b.Build();
        Assert.Equal(36, s.Static.Opaque.Length);
        Assert.Equal(3, s.Static.Transparent.Length);
        Assert.Contains(s.Static.Elements, e => e.ElementId == 1 && !e.Transparent && e.FirstIndex == 0 && e.IndexCount == 36);
        Assert.Contains(s.Static.Elements, e => e.ElementId == 2 && e.Transparent && e.FirstIndex == 0 && e.IndexCount == 3);
        var glass = Rgba.Unpack(s.Static.Vertices[s.Static.Transparent[0]].Rgba);
        Assert.Equal(new Rgba(100, 150, 200, 128), glass);
        // A new element starts with the default material.
        Assert.Equal(Rgba.Default.Packed, s.Static.Vertices[s.Static.Opaque[0]].Rgba);
    }

    [Fact]
    public void Material_resets_at_each_element()
    {
        var b = new SceneBuilder();
        b.BeginElement(1);
        b.SetMaterial(new Rgba(1, 2, 3));
        b.EndElement();
        b.BeginElement(2);
        b.Add(Meshes.Triangle());
        b.EndElement();
        Assert.All(b.Build().Static.Vertices, v => Assert.Equal(Rgba.Default.Packed, v.Rgba));
    }

    [Fact]
    public void Bad_triangles_are_dropped_and_counted()
    {
        var b = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
        b.BeginElement(1);
        double[] pts = { 0, 0, 0, 1, 0, 0, 0, 1, 0, 2, 0, 0, double.NaN, 0, 0, 0, double.PositiveInfinity, 0 };
        int[] facets =
        {
            0, 1, 2, // good
            0, 1, 3, // collinear
            0, 0, 1, // repeated point
            0, 1, 4, // NaN
            0, 1, 5, // infinity
            0, 1, 99, // out of range
            0, 1, -1, // negative index
        };
        b.AddPolymesh(pts, Array.Empty<double>(), NormalDistribution.OnEachFacet, facets);
        b.EndElement();
        var s = b.Build();
        Assert.Equal(7, s.Stats.TrianglesIn);
        Assert.Equal(1, s.Stats.TrianglesKept);
        Assert.Equal(6, s.Stats.TrianglesDropped);
        Assert.All(s.Static.Vertices, v => Assert.True(float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z)));
    }

    [Fact]
    public void Missing_or_bad_normals_fall_back_to_the_face_normal()
    {
        var b = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
        b.BeginElement(1);
        b.AddPolymesh(new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, new double[] { 0, 0, 0, double.NaN, 1, 0 }, NormalDistribution.AtEachPoint, new[] { 0, 1, 2 });
        b.EndElement();
        var s = b.Build();
        Assert.All(s.Static.Vertices, v => Near(Vector3.UnitZ, v.Normal, 1e-3f));
    }

    [Fact]
    public void Shared_points_share_vertices_unless_normals_are_per_facet()
    {
        var box = Meshes.Box();
        var shared = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
        shared.BeginElement(1);
        shared.AddPolymesh(box.Points, Array.Empty<double>(), NormalDistribution.AtEachPoint, box.Facets);
        shared.EndElement();
        Assert.Equal(8, shared.Build().Static.Vertices.Length);

        var faceted = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
        faceted.BeginElement(1);
        faceted.Add(box, NormalDistribution.OnEachFacet);
        faceted.EndElement();
        var f = faceted.Build();
        Assert.Equal(36, f.Static.Vertices.Length);
        // Each facet's corners carry the facet's own normal.
        for (var t = 0; t < 12; t++)
        {
            var expected = new Vector3((float)box.Normals[3 * t], (float)box.Normals[3 * t + 1], (float)box.Normals[3 * t + 2]);
            for (var k = 0; k < 3; k++) Near(expected, f.Static.Vertices[f.Static.Opaque[3 * t + k]].Normal, 1e-3f);
        }
    }

    [Fact]
    public void Truncates_at_the_triangle_limit()
    {
        var b = new SceneBuilder(new SceneBuilderOptions { MaxTriangles = 20 });
        b.BeginElement(1);
        for (var i = 0; i < 5; i++) b.Add(Meshes.Box(1, 1, 1, i * 2, 0, 0));
        b.EndElement();
        var s = b.Build();
        Assert.True(s.Stats.Truncated);
        Assert.Equal(20, s.Static.TriangleCount);
        Assert.Equal(20, s.Stats.TrianglesKept);
    }

    [Fact]
    public void Unbalanced_calls_are_repaired_and_counted()
    {
        var b = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
        b.EndElement();            // end without begin
        b.EndInstance("x");        // end without begin
        b.EndLink();               // end without begin
        b.BeginElement(1);
        b.BeginInstance("a", Affine3d.Translation(1, 0, 0)); // never ended
        b.Add(Meshes.Triangle());
        b.EndElement();            // closes the instance too
        b.BeginElement(2);
        b.Add(Meshes.Triangle(1, 0, 0, 3));   // must not be inside instance "a"
        b.EndElement();
        var s = b.Build();
        Assert.Equal(4, b.UnbalancedCalls);
        Assert.Contains(Meshes.Triangles(s.Static), t => t.A.Z == 3f && t.A.X == 0f);
    }

    [Fact]
    public void A_cancelled_build_reports_it()
    {
        using var cts = new CancellationTokenSource();
        var b = new SceneBuilder(new SceneBuilderOptions { Cancel = cts.Token });
        Assert.False(b.IsCancelled);
        cts.Cancel();
        Assert.True(b.IsCancelled);
    }

    [Fact]
    public void The_builder_cannot_be_used_after_build()
    {
        var b = new SceneBuilder();
        b.Build();
        Assert.Throws<InvalidOperationException>(() => b.BeginElement(1));
        Assert.Throws<InvalidOperationException>(() => b.Build());
    }

    [Fact]
    public void Bad_units_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SceneBuilder(new SceneBuilderOptions { UnitsToMetres = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SceneBuilder(new SceneBuilderOptions { UnitsToMetres = double.NaN }));
    }

    [Fact]
    public void Bounds_cover_static_geometry_and_every_instance()
    {
        var b = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
        b.BeginElement(1);
        b.Add(Meshes.Box(1, 1, 1));
        b.EndElement();
        for (var i = 0; i < 3; i++)
        {
            b.BeginElement(10 + i);
            if (b.BeginInstance("k", Affine3d.Translation(0, 0, 10 * (i + 1)))) b.Add(Meshes.Box());
            b.EndInstance("k");
            b.EndElement();
        }
        var s = b.Build();
        Near(Vector3.Zero, s.Bounds.Min);
        Near(new Vector3(1, 1, 31), s.Bounds.Max);
    }

    [Fact]
    public void An_empty_export_builds_an_empty_scene()
    {
        var s = new SceneBuilder().Build();
        Assert.True(s.Bounds.IsEmpty);
        Assert.Equal(0, s.DrawnTriangles);
        Assert.Equal(SceneOrigin.Zero, s.Origin);
    }
}

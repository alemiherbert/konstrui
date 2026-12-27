using System.Diagnostics;
using Konstrui.Display;
using Konstrui.Scene;
using Xunit.Abstractions;

namespace Konstrui.Scene.Tests;

/// <summary>Big inputs: build time, memory and correctness at the sizes Konstrui must handle.</summary>
[Collection(MeasuredAlone.Name)]
public class StressTests
{
    private readonly ITestOutputHelper _out;
    public StressTests(ITestOutputHelper o) { _out = o; }

    [Fact]
    public void Five_million_static_triangles_build_quickly_and_compactly()
    {
        // A 1000 × 2500 grid of quads, fed as 250 faces like Revit's per-face polymeshes.
        const int nx = 1000, ny = 2500, faces = 250, rowsPerFace = ny / faces;
        GC.Collect();
        var before = GC.GetTotalAllocatedBytes(true);
        var clock = Stopwatch.StartNew();
        var b = new SceneBuilder(new SceneBuilderOptions { UnitsToMetres = 0.3048 });
        var pts = new double[(nx + 1) * (rowsPerFace + 1) * 3];
        var facets = new int[nx * rowsPerFace * 6];
        for (var face = 0; face < faces; face++)
        {
            b.BeginElement(face);
            var k = 0;
            for (var j = 0; j <= rowsPerFace; j++)
                for (var i = 0; i <= nx; i++)
                { pts[k++] = i * 0.5; pts[k++] = (face * rowsPerFace + j) * 0.5; pts[k++] = 0.01 * Math.Sin(i * 0.1); }
            k = 0;
            for (var j = 0; j < rowsPerFace; j++)
                for (var i = 0; i < nx; i++)
                {
                    int a = j * (nx + 1) + i, c = a + nx + 1;
                    facets[k++] = a; facets[k++] = a + 1; facets[k++] = c;
                    facets[k++] = a + 1; facets[k++] = c + 1; facets[k++] = c;
                }
            b.AddPolymesh(pts, Array.Empty<double>(), NormalDistribution.AtEachPoint, facets);
            b.EndElement();
        }
        var s = b.Build();
        clock.Stop();
        var allocated = GC.GetTotalAllocatedBytes(true) - before;
        _out.WriteLine($"{s.Static.TriangleCount:N0} triangles, {s.Static.Vertices.Length:N0} vertices, built in {clock.Elapsed.TotalSeconds:F2} s, {allocated >> 20:N0} MB allocated, {s.GpuBytes >> 20:N0} MB on the card");
        Assert.Equal(5_000_000, s.Static.TriangleCount);
        Assert.Equal(0, s.Stats.TrianglesDropped);
        Assert.Equal(faces, s.Static.Elements.Length);
        // 20 B per vertex + 12 B per triangle: ~110 MB on the card for 5 M triangles.
        Assert.True(s.GpuBytes < 120L << 20, $"{s.GpuBytes >> 20} MB");
        // Chunked buffers: allocations stay within a small multiple of the result.
        Assert.True(allocated < 4 * s.GpuBytes + (64L << 20), $"{allocated >> 20} MB allocated");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"{clock.Elapsed}");
    }

    [Fact]
    public void Fifty_thousand_copies_of_twenty_families()
    {
        var b = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
        var box = Meshes.Box();
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < 50_000; i++)
        {
            b.BeginElement(i);
            var key = $"family-{i % 20}";
            if (b.BeginInstance(key, Affine3d.Translation(i % 250 * 3, i / 250 * 3, 0).Then(Affine3d.RotationZ(i * 0.01))))
                b.Add(box);
            b.EndInstance(key);
            b.EndElement();
        }
        var s = b.Build();
        clock.Stop();
        _out.WriteLine($"{s.Definitions.Count} definitions, {s.DrawnTriangles:N0} triangles drawn, {s.GpuBytes >> 10:N0} KB on the card, {clock.ElapsedMilliseconds} ms");
        Assert.Equal(20, s.Definitions.Count);
        Assert.Equal(50_000 * 12, s.DrawnTriangles);
        Assert.Equal(50_000, s.Definitions.Sum(d => d.Instances.Length));
        // Stored once: 20 boxes + 50 000 transforms ≈ 2.4 MB, against ~25 MB expanded.
        Assert.True(s.GpuBytes < 3L << 20);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Analysis_layer_for_a_large_model_with_a_long_time_history()
    {
        var b = SyntheticBuilding.WithAboutTriangles(1_000_000);
        var n = b.Mesh.NodeCount;
        var sway = b.SwayShape().Values;
        // 2 000 frames would need ~12 GB at full size; the budget of 256 MB forces thinning.
        var frames = new NodalField[2000];
        for (var k = 0; k < frames.Length; k++)
        {
            var s = (float)Math.Sin(k * 0.05);
            var v = new float[3 * n];
            for (var i = 0; i < v.Length; i++) v[i] = sway[i] * s;
            frames[k] = new NodalField(v);
            if (k > 20) frames[k] = frames[k % 20]; // share arrays so the test itself stays small
        }
        var clock = Stopwatch.StartNew();
        var layer = AnalysisLayer.Build(b.Mesh, SceneOrigin.Zero, new[] { new ShapeSetInput("th", ShapeKind.TimeHistory, frames, TimeStep: 0.01) }, 256L << 20);
        clock.Stop();
        _out.WriteLine($"{n:N0} nodes, {layer.Sets[0].ShapeCount} of 2 000 frames kept (every {layer.Sets[0].Stride}), {layer.GpuBytes >> 20:N0} MB, {clock.ElapsedMilliseconds} ms");
        Assert.True(layer.Shapes.Length * 4L <= 256L << 20);
        Assert.True(layer.Sets[0].Stride > 1);
    }

    [Fact]
    public void Random_call_orders_never_crash_or_leak_frames()
    {
        var rng = new Random(11);
        for (var run = 0; run < 200; run++)
        {
            var b = new SceneBuilder();
            var keys = new[] { "a", "b", "c" };
            for (var step = 0; step < 300; step++)
            {
                switch (rng.Next(8))
                {
                    case 0: b.BeginElement(rng.Next(50)); break;
                    case 1: b.EndElement(); break;
                    case 2: b.BeginInstance(keys[rng.Next(3)], Affine3d.Translation(rng.NextDouble(), 0, 0)); break;
                    case 3: b.EndInstance(keys[rng.Next(3)]); break;
                    case 4: b.BeginLink(Affine3d.Translation(0, rng.Next(5), 0)); break;
                    case 5: b.EndLink(); break;
                    case 6: b.SetMaterial(new Rgba(1, 2, 3, (byte)rng.Next(256))); break;
                    default: b.Add(Meshes.Triangle(1 + rng.NextDouble(), rng.NextDouble(), 0, 0)); break;
                }
            }
            var s = b.Build();
            foreach (var t in Meshes.AllTriangles(s))
                Assert.True(float.IsFinite(t.A.X) && float.IsFinite(t.B.Y) && float.IsFinite(t.C.Z));
            foreach (var batch in s.Definitions.Select(d => d.Batch).Append(s.Static))
                foreach (var i in batch.Opaque.Concat(batch.Transparent)) Assert.True(i < batch.Vertices.Length);
        }
    }
}

/// <summary>For tests that measure the memory or time of the whole process: they run with no other test beside them.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public class MeasuredAlone
{
    public const string Name = "Measured alone";
}

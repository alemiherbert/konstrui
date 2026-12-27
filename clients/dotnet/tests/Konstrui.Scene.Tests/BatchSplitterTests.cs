using Konstrui.Scene;

namespace Konstrui.Scene.Tests;

public class BatchSplitterTests
{
    private static SceneBatch Grid(int quads, out SceneModel model, bool withGlass = false)
    {
        var b = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
        for (var e = 0; e < 4; e++)
        {
            b.BeginElement(e);
            if (withGlass && e == 3) b.SetMaterial(new Rgba(1, 2, 3, 100));
            var pts = new List<double>();
            var f = new List<int>();
            for (var i = 0; i <= quads; i++) { pts.AddRange(new double[] { i, e, 0, i, e + 1, 0 }); }
            for (var i = 0; i < quads; i++) { int a = 2 * i; f.AddRange(new[] { a, a + 2, a + 1, a + 2, a + 3, a + 1 }); }
            b.AddPolymesh(pts.ToArray(), Array.Empty<double>(), NormalDistribution.AtEachPoint, f.ToArray());
            b.EndElement();
        }
        model = b.Build();
        return model.Static;
    }

    [Fact]
    public void A_small_batch_is_returned_as_is()
    {
        var batch = Grid(10, out _);
        Assert.Same(batch, Assert.Single(BatchSplitter.Split(batch)));
    }

    [Theory]
    [InlineData(30, 1000, false)]
    [InlineData(1000, 33, false)]
    [InlineData(7, 9, true)]
    [InlineData(3, 3, true)]
    public void Parts_respect_the_limits_and_keep_every_triangle_and_span(int maxVertices, int maxIndices, bool glass)
    {
        var batch = Grid(50, out _, glass);
        var parts = BatchSplitter.Split(batch, maxVertices, maxIndices);
        Assert.True(parts.Count > 1);
        Assert.All(parts, p =>
        {
            Assert.True(p.Vertices.Length <= maxVertices);
            Assert.True(p.Opaque.Length + p.Transparent.Length <= maxIndices);
            Assert.All(p.Opaque.Concat(p.Transparent), i => Assert.True(i < p.Vertices.Length));
        });
        // Same triangles, same order, same corners.
        var before = Meshes.Triangles(batch).ToList();
        var opaqueAfter = parts.SelectMany(p => Meshes.Triangles(new SceneBatch(p.Vertices, p.Opaque, Array.Empty<uint>(), Array.Empty<ElementSpan>()))).ToList();
        var glassAfter = parts.SelectMany(p => Meshes.Triangles(new SceneBatch(p.Vertices, Array.Empty<uint>(), p.Transparent, Array.Empty<ElementSpan>()))).ToList();
        Assert.Equal(before, opaqueAfter.Concat(glassAfter).ToList());
        // Each element's index count adds up across parts.
        foreach (var g in batch.Elements.GroupBy(e => (e.ElementId, e.Transparent)))
            Assert.Equal(g.Sum(e => e.IndexCount), parts.SelectMany(p => p.Elements).Where(e => (e.ElementId, e.Transparent) == g.Key).Sum(e => e.IndexCount));
        // Spans point inside their part's list.
        foreach (var p in parts)
            foreach (var s in p.Elements)
                Assert.True(s.FirstIndex + s.IndexCount <= (s.Transparent ? p.Transparent.Length : p.Opaque.Length));
    }

    [Fact]
    public void Limits_below_one_triangle_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => BatchSplitter.Split(SceneBatch.Empty, 2, 100));
    }
}

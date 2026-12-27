namespace Konstrui.Display.Tests;

public class ChunkerTests
{
    /// <summary>Every chunk is within the limit, and mapping local indices back gives the input exactly.</summary>
    private static void CheckRoundTrip(int[] indices, int per, int nodes, int max)
    {
        var chunks = MeshChunker.Split(indices, per, nodes, max);
        var back = new List<int>();
        foreach (var c in chunks)
        {
            Assert.InRange(c.VertexCount, 1, max);
            Assert.Equal(c.GlobalVertex.Length, c.GlobalVertex.Distinct().Count());
            Assert.All(c.LocalIndices, i => Assert.InRange(i, 0, c.VertexCount - 1));
            // Every vertex in a chunk is used by it.
            Assert.Equal(c.VertexCount, c.LocalIndices.Distinct().Count());
            back.AddRange(c.LocalIndices.Select(i => c.GlobalVertex[i]));
        }
        Assert.Equal(indices, back);
    }

    [Fact]
    public void Small_mesh_is_one_chunk()
    {
        var m = new SyntheticBuilding(2, 2, 2, 4).Mesh;
        var chunks = MeshChunker.Split(m.Triangles, 3, m.NodeCount);
        Assert.Single(chunks);
        CheckRoundTrip(m.Triangles, 3, m.NodeCount, MeshChunker.MaxVerticesPerChunk);
    }

    [Theory]
    [InlineData(3, 3)]
    [InlineData(3, 4)]
    [InlineData(3, 50)]
    [InlineData(3, 1000)]
    [InlineData(2, 2)]
    [InlineData(2, 37)]
    public void Splits_round_trip_under_any_limit(int per, int max)
    {
        var m = new SyntheticBuilding(3, 2, 3, 5).Mesh;
        var idx = per == 3 ? m.Triangles : m.Edges;
        CheckRoundTrip(idx, per, m.NodeCount, max);
    }

    [Fact]
    public void Big_mesh_splits_at_65536_vertices()
    {
        // About 300,000 triangles: more nodes than one 16-bit buffer can address.
        var m = SyntheticBuilding.WithAboutTriangles(300_000).Mesh;
        Assert.True(m.NodeCount > 65_536);
        var chunks = MeshChunker.Split(m.Triangles, 3, m.NodeCount);
        Assert.True(chunks.Count >= 3);
        Assert.Equal(m.TriangleCount, chunks.Sum(c => c.PrimitiveCount));
        Assert.All(chunks, c => Assert.True(c.VertexCount <= 65_536));
        // Greedy filling: every chunk but the last is close to full.
        Assert.All(chunks.SkipLast(1), c => Assert.True(c.VertexCount > 60_000));
        // Duplication of shared nodes across chunks stays small.
        Assert.True(chunks.Sum(c => c.VertexCount) < m.NodeCount * 1.05);
        CheckRoundTrip(m.Triangles, 3, m.NodeCount, MeshChunker.MaxVerticesPerChunk);
    }

    [Fact]
    public void Repeated_vertex_inside_a_primitive_counts_once()
    {
        // A degenerate triangle (0,0,1) must fit a 2-vertex budget.
        CheckRoundTrip(new[] { 0, 0, 1, 1, 2, 2 }, 3, 3, 3);
        var chunks = MeshChunker.Split(new[] { 0, 0, 1 }, 3, 2, 3);
        Assert.Equal(2, chunks[0].VertexCount);
    }

    [Fact]
    public void Empty_input_gives_no_chunks() => Assert.Empty(MeshChunker.Split(Array.Empty<int>(), 3, 0));

    [Fact]
    public void Bad_input_is_refused()
    {
        Assert.Throws<ArgumentException>(() => MeshChunker.Split(new[] { 0, 1 }, 3, 2));
        Assert.Throws<ArgumentException>(() => MeshChunker.Split(new[] { 0, 1, 5 }, 3, 3));
        Assert.Throws<ArgumentException>(() => MeshChunker.Split(new[] { 0, 1, -1 }, 3, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => MeshChunker.Split(new[] { 0, 1, 2 }, 3, 3, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => MeshChunker.Split(new[] { 0, 1, 2 }, 3, 3, 70_000));
        Assert.Throws<ArgumentOutOfRangeException>(() => MeshChunker.Split(new[] { 0, 1, 2 }, 5, 3));
    }

    [Fact]
    public void Random_meshes_round_trip()
    {
        var rng = new Random(1234);
        for (var trial = 0; trial < 200; trial++)
        {
            var nodes = rng.Next(1, 300);
            var per = rng.Next(1, 4);
            var prims = rng.Next(0, 400);
            var idx = new int[prims * per];
            for (var i = 0; i < idx.Length; i++) idx[i] = rng.Next(nodes);
            var max = rng.Next(per, 120);
            CheckRoundTrip(idx, per, nodes, max);
        }
    }
}

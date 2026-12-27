namespace Konstrui.Display;

/// <summary>
/// A piece of a mesh small enough for one Revit draw call. Revit's DirectContext3D index buffers
/// hold 16-bit indices, so one buffer can address at most 65,536 vertices; bigger meshes are split.
/// </summary>
public sealed class MeshChunk
{
    internal MeshChunk(int[] globalVertex, int[] localIndices, int verticesPerPrimitive)
    {
        GlobalVertex = globalVertex;
        LocalIndices = localIndices;
        VerticesPerPrimitive = verticesPerPrimitive;
    }

    /// <summary>For each vertex of this chunk, the mesh node index it shows.</summary>
    public int[] GlobalVertex { get; }

    /// <summary>Primitives as indices into <see cref="GlobalVertex"/> (all below 65,536).</summary>
    public int[] LocalIndices { get; }

    /// <summary>3 for triangles, 2 for lines.</summary>
    public int VerticesPerPrimitive { get; }

    public int VertexCount => GlobalVertex.Length;
    public int PrimitiveCount => LocalIndices.Length / VerticesPerPrimitive;
}

/// <summary>Splits triangle or line lists into <see cref="MeshChunk"/>s that each fit one 16-bit index buffer.</summary>
public static class MeshChunker
{
    /// <summary>The most vertices a 16-bit index buffer can address.</summary>
    public const int MaxVerticesPerChunk = 65_536;

    /// <summary>
    /// Splits <paramref name="indices"/> (groups of <paramref name="verticesPerPrimitive"/> node
    /// indices below <paramref name="nodeCount"/>) into chunks of at most <paramref name="maxVertices"/>
    /// distinct vertices each, keeping primitives in their original order. Every primitive ends up
    /// in exactly one chunk; vertices shared across a chunk boundary are repeated in both.
    /// </summary>
    public static IReadOnlyList<MeshChunk> Split(ReadOnlySpan<int> indices, int verticesPerPrimitive, int nodeCount,
        int maxVertices = MaxVerticesPerChunk)
    {
        if (verticesPerPrimitive is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(verticesPerPrimitive));
        if (maxVertices < verticesPerPrimitive || maxVertices > MaxVerticesPerChunk) throw new ArgumentOutOfRangeException(nameof(maxVertices));
        if (indices.Length % verticesPerPrimitive != 0) throw new ArgumentException("Index count is not a whole number of primitives.");

        return Split(indices, verticesPerPrimitive, nodeCount, maxVertices, new Scratch(nodeCount));
    }

    /// <summary>Working arrays sized to the node count, reusable across many splits of one mesh.</summary>
    internal sealed class Scratch
    {
        public Scratch(int nodeCount) { Local = new int[nodeCount]; Stamp = new int[nodeCount]; }
        // Local[g] = local index of node g in the current chunk; Stamp[g] = which chunk set it.
        public readonly int[] Local, Stamp;
        public int ChunkNo;
        // Growing lists for the chunk being filled, kept between splits so they grow only once.
        public readonly List<int> Verts = new(), Loc = new();
    }

    internal static IReadOnlyList<MeshChunk> Split(ReadOnlySpan<int> indices, int verticesPerPrimitive, int nodeCount, int maxVertices, Scratch scratch) =>
        Split(indices, verticesPerPrimitive, nodeCount, maxVertices, scratch, ReadOnlySpan<int>.Empty, indices.Length / verticesPerPrimitive);

    /// <summary>
    /// Splits only the primitives listed in <paramref name="primitives"/> (primitive numbers into
    /// <paramref name="indices"/>, in drawing order), or all <paramref name="count"/> primitives when the list is empty.
    /// </summary>
    internal static IReadOnlyList<MeshChunk> Split(ReadOnlySpan<int> indices, int verticesPerPrimitive, int nodeCount, int maxVertices, Scratch scratch,
        ReadOnlySpan<int> primitives, int count)
    {
        if (scratch.Local.Length != nodeCount) throw new ArgumentException("Scratch arrays do not match the node count.");
        var chunks = new List<MeshChunk>();
        var local = scratch.Local;
        var stamp = scratch.Stamp;
        var chunkNo = ++scratch.ChunkNo;
        var verts = scratch.Verts;
        var loc = scratch.Loc;
        verts.Clear(); loc.Clear();
        var all = primitives.IsEmpty;

        for (var i = 0; i < count; i++)
        {
            var p = (all ? i : primitives[i]) * verticesPerPrimitive;
            var fresh = 0;
            for (var k = 0; k < verticesPerPrimitive; k++)
            {
                var g = indices[p + k];
                if ((uint)g >= (uint)nodeCount) throw new ArgumentException($"Index {g} is outside the {nodeCount} nodes.");
                if (stamp[g] != chunkNo)
                {
                    // Count each new node once, even if it repeats inside this primitive.
                    var dup = false;
                    for (var j = 0; j < k; j++) if (indices[p + j] == g) { dup = true; break; }
                    if (!dup) fresh++;
                }
            }
            if (verts.Count + fresh > maxVertices)
            {
                chunks.Add(new MeshChunk(verts.ToArray(), loc.ToArray(), verticesPerPrimitive));
                verts.Clear(); loc.Clear();
                chunkNo = ++scratch.ChunkNo;
            }
            for (var k = 0; k < verticesPerPrimitive; k++)
            {
                var g = indices[p + k];
                if (stamp[g] != chunkNo) { stamp[g] = chunkNo; local[g] = verts.Count; verts.Add(g); }
                loc.Add(local[g]);
            }
        }
        if (loc.Count > 0) chunks.Add(new MeshChunk(verts.ToArray(), loc.ToArray(), verticesPerPrimitive));
        verts.Clear(); loc.Clear();
        return chunks;
    }
}

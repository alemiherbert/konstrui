namespace Konstrui.Display.Gpu;

/// <summary>The triangles of one colour band inside a <see cref="CompactPart"/>, as 16-bit local indices.</summary>
public readonly record struct BandTriangles(byte Band, ushort[] Indices)
{
    public int TriangleCount => Indices.Length / 3;
}

/// <summary>
/// One vertex buffer's worth of a <see cref="CompactLayout"/>: the vertices hold a position only,
/// the triangles are grouped by colour band so each band is drawn with its own colour, and the
/// edges that run between this part's vertices are drawn from the same vertices.
/// </summary>
public sealed class CompactPart
{
    internal CompactPart(int[] globalVertex, (float X, float Y, float Z)? moves, BandTriangles[] triangles, ushort[] lines)
    {
        GlobalVertex = globalVertex;
        Moves = moves;
        Triangles = triangles;
        Lines = lines;
    }

    /// <summary>For each vertex, the mesh node it shows.</summary>
    public int[] GlobalVertex { get; }

    /// <summary>For a part that moves as a whole, its movement per unit of the field; null when it deforms.</summary>
    public (float X, float Y, float Z)? Moves { get; }

    /// <summary>Triangles per colour band, lowest band first; bands with no triangles are left out.</summary>
    public IReadOnlyList<BandTriangles> Triangles { get; }

    /// <summary>Lines (edges and members) as pairs of local indices; empty when none run inside this part.</summary>
    public ushort[] Lines { get; }

    public int VertexCount => GlobalVertex.Length;
    public bool Deforms => Moves == null;
    public bool Still => Moves == (0f, 0f, 0f);
    public int TriangleCount => Triangles.Sum(b => b.TriangleCount);
    public int LineCount => Lines.Length / 2;

    /// <summary>16-bit indices this part needs in index buffers.</summary>
    public long IndexShorts => Triangles.Sum(b => (long)b.Indices.Length) + Lines.Length;
}

/// <summary>
/// A leaner way to lay a mesh out in graphics memory than one coloured vertex per node per chunk
/// plus a second set of vertices for the lines:
/// <list type="bullet">
/// <item>vertices hold only a position (12 bytes instead of 16): colour comes from the effect a band is drawn with, so each triangle takes one band's colour;</item>
/// <item>edges are drawn from the triangles' own vertices, so lines need no vertices of their own (they used to take about half of every frame);</item>
/// <item>parts whose nodes all move alike are stored once and moved as a whole (see <see cref="MotionSplit"/>).</item>
/// </list>
/// Only lines whose two ends never share a triangle part (members off the shells) get parts of their own.
/// </summary>
public sealed class CompactLayout
{
    /// <summary>Floats per vertex in this layout: x, y, z.</summary>
    public const int FloatsPerVertex = 3;

    private CompactLayout(List<CompactPart> parts) => Parts = parts;

    /// <summary>Parts moved as a whole first (so a draw changes the world transform once per group), then deforming parts.</summary>
    public IReadOnlyList<CompactPart> Parts { get; }

    public long VertexCount => Parts.Sum(p => (long)p.VertexCount);
    public long DeformingVertexCount => Parts.Where(p => p.Deforms).Sum(p => (long)p.VertexCount);
    public long IndexShorts => Parts.Sum(p => p.IndexShorts);
    public int TriangleCount => Parts.Sum(p => p.TriangleCount);
    public int LineCount => Parts.Sum(p => p.LineCount);
    public int TrianglePartCount => Parts.Count(p => p.Triangles.Count > 0);

    /// <summary>Share of vertices stored once and moved as a whole, in percent (0 for an empty mesh).</summary>
    public double MovedWholePercent
    {
        get
        {
            var all = VertexCount;
            return all == 0 ? 0 : 100.0 * (all - DeformingVertexCount) / all;
        }
    }

    /// <summary>Bytes of graphics memory for vertex and index buffers with <paramref name="storedFrames"/> copies of each deforming part.</summary>
    public long GraphicsBytes(int storedFrames)
    {
        if (storedFrames < 1) throw new ArgumentOutOfRangeException(nameof(storedFrames));
        long bytes = 0;
        foreach (var p in Parts)
            bytes += (long)p.VertexCount * FloatsPerVertex * 4 * (p.Deforms ? storedFrames : 1) + p.IndexShorts * 2;
        return bytes;
    }

    /// <summary>Bytes of one stored frame of the deforming parts.</summary>
    public long DeformingFrameBytes => DeformingVertexCount * FloatsPerVertex * 4;

    /// <summary>
    /// The colour band of a triangle from its three nodes' bands: the rounded mean, so a triangle
    /// across a band edge takes the band in the middle.
    /// </summary>
    public static byte TriangleBand(byte a, byte b, byte c) => (byte)((a + b + c + 1) / 3);

    /// <summary>
    /// Lays out <paramref name="mesh"/>. <paramref name="nodeBands"/> gives each node's colour band
    /// (below <paramref name="bandCount"/>). With a <paramref name="field"/> (xyz per node), parts whose
    /// nodes move alike within <paramref name="tolerance"/> are moved as a whole; with an empty field
    /// everything is one deforming group.
    /// </summary>
    public static CompactLayout Build(DisplayMesh mesh, ReadOnlySpan<byte> nodeBands, int bandCount, ReadOnlySpan<float> field = default,
        float tolerance = 0, int maxVertices = MeshChunker.MaxVerticesPerChunk, int minRigidPrimitives = MotionSplit.DefaultMinRigidPrimitives)
    {
        var n = mesh.NodeCount;
        if (nodeBands.Length != n) throw new ArgumentException("Every node needs a colour band.");
        if (bandCount is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(bandCount));
        foreach (var b in nodeBands)
            if (b >= bandCount) throw new ArgumentException($"Band {b} is outside the {bandCount} bands.");
        if (maxVertices is < 3 or > MeshChunker.MaxVerticesPerChunk) throw new ArgumentOutOfRangeException(nameof(maxVertices));
        var split = !field.IsEmpty;

        // 1. Triangle parts, grouped by how they move.
        var triParts = new List<(MeshChunk Chunk, (float, float, float)? Moves)>();
        if (split)
        {
            foreach (var g in MotionSplit.Split(mesh.Triangles, 3, n, field, tolerance, maxVertices, minRigidPrimitives))
                foreach (var c in g.Chunks) triParts.Add((c, g.Rigid ? g.Translation : null));
        }
        else
        {
            foreach (var c in MeshChunker.Split(mesh.Triangles, 3, n, maxVertices)) triParts.Add((c, null));
        }

        // 2. Give each line to a triangle part that holds both its ends.
        var lineCount = mesh.EdgeCount + mesh.MemberCount;
        int End(int line, int k) => line < mesh.EdgeCount ? mesh.Edges[2 * line + k] : mesh.Members[2 * (line - mesh.EdgeCount) + k];
        for (var l = 0; l < lineCount; l++)
            for (var k = 0; k < 2; k++)
                if ((uint)End(l, k) >= (uint)n) throw new ArgumentException($"Line node {End(l, k)} is outside the {n} nodes.");

        // Which parts hold each node: offsets into one flat list.
        var start = new int[n + 1];
        foreach (var (c, _) in triParts) foreach (var g in c.GlobalVertex) start[g + 1]++;
        for (var i = 0; i < n; i++) start[i + 1] += start[i];
        var holders = new int[start[n]];
        var fill = start.AsSpan(0, n).ToArray();
        for (var pi = 0; pi < triParts.Count; pi++) foreach (var g in triParts[pi].Chunk.GlobalVertex) holders[fill[g]++] = pi;

        var owner = new int[lineCount];
        var perPart = new int[triParts.Count + 1];
        var leftover = 0;
        for (var l = 0; l < lineCount; l++)
        {
            int a = End(l, 0), b = End(l, 1), found = -1;
            for (var i = start[a]; i < start[a + 1] && found < 0; i++)
                for (var j = start[b]; j < start[b + 1]; j++)
                    if (holders[i] == holders[j]) { found = holders[i]; break; }
            owner[l] = found;
            if (found >= 0) perPart[found + 1]++;
            else leftover++;
        }

        // Lines bucketed by part, in their original order inside each part.
        for (var i = 0; i < triParts.Count; i++) perPart[i + 1] += perPart[i];
        var bucket = new int[lineCount - leftover];
        var leftoverIdx = new int[2 * leftover];
        var at = perPart.AsSpan(0, triParts.Count).ToArray();
        var lo = 0;
        for (var l = 0; l < lineCount; l++)
        {
            if (owner[l] >= 0) bucket[at[owner[l]]++] = l;
            else { leftoverIdx[lo++] = End(l, 0); leftoverIdx[lo++] = End(l, 1); }
        }

        // 3. Build each triangle part: triangles sorted into bands, lines mapped to local indices.
        var local = new int[n];
        var parts = new List<CompactPart>(triParts.Count);
        var bandCounts = new int[bandCount];
        for (var pi = 0; pi < triParts.Count; pi++)
        {
            var (c, moves) = triParts[pi];
            var gv = c.GlobalVertex;
            var li = c.LocalIndices;
            Array.Clear(bandCounts);
            var triBand = new byte[c.PrimitiveCount];
            for (var t = 0; t < triBand.Length; t++)
            {
                triBand[t] = TriangleBand(nodeBands[gv[li[3 * t]]], nodeBands[gv[li[3 * t + 1]]], nodeBands[gv[li[3 * t + 2]]]);
                bandCounts[triBand[t]]++;
            }
            var bands = new List<BandTriangles>();
            var lists = new ushort[bandCount][];
            for (var b = 0; b < bandCount; b++)
                if (bandCounts[b] > 0) { lists[b] = new ushort[3 * bandCounts[b]]; bands.Add(new BandTriangles((byte)b, lists[b])); }
            Array.Clear(bandCounts);
            for (var t = 0; t < triBand.Length; t++)
            {
                var b = triBand[t];
                var o = 3 * bandCounts[b]++;
                lists[b][o] = (ushort)li[3 * t];
                lists[b][o + 1] = (ushort)li[3 * t + 1];
                lists[b][o + 2] = (ushort)li[3 * t + 2];
            }

            var lines = new ushort[2 * (perPart[pi + 1] - perPart[pi])];
            if (lines.Length > 0)
            {
                for (var v = 0; v < gv.Length; v++) local[gv[v]] = v;
                var o = 0;
                for (var i = perPart[pi]; i < perPart[pi + 1]; i++)
                {
                    lines[o++] = (ushort)local[End(bucket[i], 0)];
                    lines[o++] = (ushort)local[End(bucket[i], 1)];
                }
            }
            parts.Add(new CompactPart(gv, moves, bands.ToArray(), lines));
        }

        // 4. Lines with no triangle part holding both ends get parts of their own.
        if (leftover > 0)
        {
            var lineParts = new List<(MeshChunk Chunk, (float, float, float)? Moves)>();
            if (split)
            {
                foreach (var g in MotionSplit.Split(leftoverIdx, 2, n, field, tolerance, maxVertices, minRigidPrimitives))
                    foreach (var c in g.Chunks) lineParts.Add((c, g.Rigid ? g.Translation : null));
            }
            else
            {
                foreach (var c in MeshChunker.Split(leftoverIdx, 2, n, maxVertices)) lineParts.Add((c, null));
            }
            foreach (var (c, moves) in lineParts)
                parts.Add(new CompactPart(c.GlobalVertex, moves, Array.Empty<BandTriangles>(), Narrow(c.LocalIndices)));
        }

        // Parts moved whole first, keeping the order found.
        var ordered = new List<CompactPart>(parts.Count);
        ordered.AddRange(parts.Where(p => !p.Deforms));
        ordered.AddRange(parts.Where(p => p.Deforms));
        return new CompactLayout(ordered);
    }

    private static ushort[] Narrow(int[] indices)
    {
        var r = new ushort[indices.Length];
        for (var i = 0; i < r.Length; i++) r[i] = checked((ushort)indices[i]);
        return r;
    }
}

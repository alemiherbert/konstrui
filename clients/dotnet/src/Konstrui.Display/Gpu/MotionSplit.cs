namespace Konstrui.Display.Gpu;

/// <summary>
/// Primitives whose nodes all move by the same vector: the graphics card can draw them from one
/// stored copy moved as a whole, so they cost nothing per frame. A floor that sways as a rigid
/// plate is one such group; a group whose vector is zero never moves at all.
/// </summary>
public sealed class MotionGroup
{
    internal MotionGroup(bool rigid, (float X, float Y, float Z) translation, IReadOnlyList<MeshChunk> chunks)
    {
        Rigid = rigid;
        Translation = translation;
        Chunks = chunks;
    }

    /// <summary>True when every node of the group moves by <see cref="Translation"/>.</summary>
    public bool Rigid { get; }

    /// <summary>The movement of every node, in field units (per unit of the field's factor). Zero for deforming groups.</summary>
    public (float X, float Y, float Z) Translation { get; }

    /// <summary>True for a rigid group that does not move.</summary>
    public bool Static => Rigid && Translation == (0f, 0f, 0f);

    public IReadOnlyList<MeshChunk> Chunks { get; }

    public long VertexCount => Chunks.Sum(c => (long)c.VertexCount);
}

/// <summary>Sorts a triangle or line list into rigid groups and one deforming group.</summary>
public static class MotionSplit
{
    /// <summary>
    /// Smallest group worth its own draw: smaller rigid groups (say, a few triangles that happen to
    /// sit on a line that does not move) join the deforming group instead.
    /// </summary>
    public const int DefaultMinRigidPrimitives = 1024;

    /// <summary>
    /// Groups <paramref name="indices"/> by how the field moves each primitive. A primitive is rigid
    /// when its nodes' field vectors round to the same multiple of <paramref name="tolerance"/> in
    /// every axis (so they differ from the group's vector by at most half of it per axis); with a
    /// tolerance of 0 they must be exactly equal. Rigid groups with at least
    /// <paramref name="minRigidPrimitives"/> primitives come first, in order of first use, then the
    /// deforming group if any primitive deforms. Each group is chunked for 16-bit indices.
    /// </summary>
    public static IReadOnlyList<MotionGroup> Split(ReadOnlySpan<int> indices, int verticesPerPrimitive, int nodeCount,
        ReadOnlySpan<float> field, float tolerance, int maxVertices = MeshChunker.MaxVerticesPerChunk,
        int minRigidPrimitives = DefaultMinRigidPrimitives)
    {
        if (field.Length != 3 * nodeCount) throw new ArgumentException("The field needs xyz per node.");
        if (!(tolerance >= 0) || !float.IsFinite(tolerance)) throw new ArgumentOutOfRangeException(nameof(tolerance));
        if (verticesPerPrimitive is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(verticesPerPrimitive));
        if (indices.Length % verticesPerPrimitive != 0) throw new ArgumentException("Index count is not a whole number of primitives.");
        if (minRigidPrimitives < 1) throw new ArgumentOutOfRangeException(nameof(minRigidPrimitives));
        foreach (var g in indices)
            if ((uint)g >= (uint)nodeCount) throw new ArgumentException($"Index {g} is outside the {nodeCount} nodes.");

        // One key id per node, so each primitive compares small integers.
        var keyIds = new Dictionary<(long, long, long), int>();
        var keys = new List<(long, long, long)>();
        var firstNode = new List<int>();
        var nodeKey = new int[nodeCount];
        for (var n = 0; n < nodeCount; n++)
        {
            var k = Key(field, n, tolerance);
            if (!keyIds.TryGetValue(k, out var id))
            {
                id = keys.Count;
                keyIds[k] = id;
                keys.Add(k);
                firstNode.Add(n);
            }
            nodeKey[n] = id;
        }

        // Primitive p's group: its key id when rigid, −1 when it deforms.
        var prims = indices.Length / verticesPerPrimitive;
        var groupOf = new int[prims];
        var count = new int[keys.Count];
        for (var p = 0; p < prims; p++)
        {
            var o = p * verticesPerPrimitive;
            var id = nodeKey[indices[o]];
            for (var k = 1; k < verticesPerPrimitive; k++)
                if (nodeKey[indices[o + k]] != id) { id = -1; break; }
            groupOf[p] = id;
            if (id >= 0) count[id]++;
        }

        // Keep rigid groups big enough to be worth a draw, in order of first use; fold the rest into the deforming group.
        var slot = new int[keys.Count];
        Array.Fill(slot, -1);
        var kept = new List<int>();
        var deformingPrims = 0;
        for (var p = 0; p < prims; p++)
        {
            var id = groupOf[p];
            if (id >= 0 && count[id] >= minRigidPrimitives)
            {
                if (slot[id] < 0) { slot[id] = kept.Count; kept.Add(id); }
                groupOf[p] = slot[id];
            }
            else
            {
                groupOf[p] = -1;
                deformingPrims++;
            }
        }

        var lists = kept.Select(id => new int[count[id] * verticesPerPrimitive]).ToArray();
        var fill = new int[kept.Count];
        var deforming = new int[deformingPrims * verticesPerPrimitive];
        var dfill = 0;
        for (var p = 0; p < prims; p++)
        {
            var src = indices.Slice(p * verticesPerPrimitive, verticesPerPrimitive);
            var gi = groupOf[p];
            if (gi >= 0) { src.CopyTo(lists[gi].AsSpan(fill[gi])); fill[gi] += verticesPerPrimitive; }
            else { src.CopyTo(deforming.AsSpan(dfill)); dfill += verticesPerPrimitive; }
        }

        var scratch = new MeshChunker.Scratch(nodeCount);
        var groups = new List<MotionGroup>(kept.Count + 1);
        for (var i = 0; i < kept.Count; i++)
        {
            var id = kept[i];
            var t = Translation(keys[id], tolerance, field, firstNode[id]);
            groups.Add(new MotionGroup(true, t, MeshChunker.Split(lists[i], verticesPerPrimitive, nodeCount, maxVertices, scratch)));
        }
        if (deforming.Length > 0)
            groups.Add(new MotionGroup(false, (0, 0, 0), MeshChunker.Split(deforming, verticesPerPrimitive, nodeCount, maxVertices, scratch)));
        return groups;
    }

    private static (long, long, long) Key(ReadOnlySpan<float> f, int node, float q)
    {
        float x = f[3 * node], y = f[3 * node + 1], z = f[3 * node + 2];
        if (q == 0) return (Bits(x), Bits(y), Bits(z));
        return ((long)MathF.Round(x / q), (long)MathF.Round(y / q), (long)MathF.Round(z / q));
    }

    // +0 and −0 move nothing alike; treat them as one.
    private static long Bits(float v) => v == 0 ? 0 : BitConverter.SingleToInt32Bits(v);

    private static (float, float, float) Translation((long X, long Y, long Z) key, float q, ReadOnlySpan<float> f, int anyNode) =>
        q == 0 ? (f[3 * anyNode], f[3 * anyNode + 1], f[3 * anyNode + 2]) : (key.X * q, key.Y * q, key.Z * q);
}

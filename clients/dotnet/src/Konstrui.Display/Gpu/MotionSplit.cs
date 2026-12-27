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
        for (var i = 0; i < field.Length; i++)
            if (!float.IsFinite(field[i])) throw new ArgumentException($"The field's value at node {i / 3} is not a finite number.");

        // A primitive is rigid when its nodes' keys match. Key ids are only handed out to nodes of
        // rigid primitives, so a field where everything deforms costs no lookup table at all.
        var keyIds = new Dictionary<(long, long, long), int>();
        var keys = new List<(long, long, long)>();
        var firstNode = new List<int>();
        var nodeKey = new int[nodeCount];
        Array.Fill(nodeKey, -1);
        var prims = indices.Length / verticesPerPrimitive;
        var groupOf = new int[prims];
        var count = new List<int>();
        for (var p = 0; p < prims; p++)
        {
            var o = p * verticesPerPrimitive;
            var n0 = indices[o];
            var id = nodeKey[n0];
            var k0 = id >= 0 ? keys[id] : Key(field, n0, tolerance);
            var rigid = true;
            for (var k = 1; k < verticesPerPrimitive && rigid; k++)
            {
                var nk = indices[o + k];
                var known = nodeKey[nk];
                if (known < 0) rigid = Key(field, nk, tolerance) == k0;
                else rigid = id >= 0 ? known == id : keys[known] == k0;
            }
            if (!rigid) { groupOf[p] = -1; continue; }
            if (id < 0 && !keyIds.TryGetValue(k0, out id))
            {
                id = keys.Count;
                keyIds[k0] = id;
                keys.Add(k0);
                firstNode.Add(n0);
                count.Add(0);
            }
            for (var k = 0; k < verticesPerPrimitive; k++) nodeKey[indices[o + k]] = id;
            groupOf[p] = id;
            count[id]++;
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

        // Primitive numbers per group (deforming group last), in drawing order, in one array.
        var groupCount = kept.Count + (deformingPrims > 0 ? 1 : 0);
        var start = new int[groupCount + 1];
        for (var p = 0; p < prims; p++) start[(groupOf[p] < 0 ? kept.Count : groupOf[p]) + 1]++;
        for (var g = 0; g < groupCount; g++) start[g + 1] += start[g];
        var order = new int[prims];
        var at = start.AsSpan(0, groupCount).ToArray();
        for (var p = 0; p < prims; p++) order[at[groupOf[p] < 0 ? kept.Count : groupOf[p]]++] = p;

        var scratch = new MeshChunker.Scratch(nodeCount);
        var groups = new List<MotionGroup>(groupCount);
        for (var i = 0; i < groupCount; i++)
        {
            var sel = order.AsSpan(start[i], start[i + 1] - start[i]);
            var chunks = MeshChunker.Split(indices, verticesPerPrimitive, nodeCount, maxVertices, scratch, sel, sel.Length);
            if (i < kept.Count)
            {
                var id = kept[i];
                groups.Add(new MotionGroup(true, Translation(keys[id], tolerance, field, firstNode[id]), chunks));
            }
            else groups.Add(new MotionGroup(false, (0, 0, 0), chunks));
        }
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

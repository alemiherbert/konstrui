using Konstrui.Display;

namespace Konstrui.Scene;

/// <summary>What a set of shapes is.</summary>
public enum ShapeKind
{
    /// <summary>One deflected shape (a load case).</summary>
    Static,
    /// <summary>A mode shape, swung back and forth.</summary>
    Mode,
    /// <summary>Time-history frames played in order.</summary>
    TimeHistory,
    /// <summary>A number for each node, shown as a colour (the length of its three values). Nothing moves.</summary>
    Values,
}

/// <summary>Results to show on the analysis mesh: one or more nodal movement fields.</summary>
public sealed record ShapeSetInput(string Name, ShapeKind Kind, IReadOnlyList<NodalField> Frames, double Period = 0, double TimeStep = 0);

/// <summary>A set of shapes in the packed buffer.</summary>
public sealed record ShapeSet(string Name, ShapeKind Kind, int FirstShape, int ShapeCount, int Stride, double Period, double TimeStep, float MaxMagnitude, float SuggestedScale)
{
    /// <summary>Time between kept frames (time-history), after any thinning to fit the card.</summary>
    public double FrameTime => TimeStep * Stride;
}

/// <summary>
/// The analysis mesh (shells, element edges, members) and its results, packed for the graphics
/// card: one vertex per node at its resting position, and every shape (each mode, each
/// time-history frame) in one float buffer, node after node. The shader moves each vertex by its
/// node's movement, so the card does the animation and the CPU only sends a few numbers per frame.
/// </summary>
public sealed class AnalysisLayer
{
    private AnalysisLayer(DisplayMesh mesh, AnalysisVertex[] vertices, uint[] triangles, uint[] lines, float[] shapes,
        IReadOnlyList<ShapeSet> sets, IReadOnlyList<string> notes)
    {
        Mesh = mesh;
        Vertices = vertices;
        Triangles = triangles;
        Lines = lines;
        Shapes = shapes;
        Sets = sets;
        Notes = notes;
    }

    public DisplayMesh Mesh { get; }
    public AnalysisVertex[] Vertices { get; }
    /// <summary>Shell triangles, 3 vertex indices each.</summary>
    public uint[] Triangles { get; }
    /// <summary>Shell element edges then members, 2 vertex indices each.</summary>
    public uint[] Lines { get; }
    /// <summary>ux, uy, uz per node for shape 0, then shape 1, and so on (metres).</summary>
    public float[] Shapes { get; }
    public IReadOnlyList<ShapeSet> Sets { get; }
    /// <summary>What was changed to fit (for example time-history frames thinned).</summary>
    public IReadOnlyList<string> Notes { get; }

    /// <summary>The triangles of one element, by its number in the mesh (see <see cref="DisplayMesh.TriangleElement"/>).</summary>
    public uint[] TrianglesOf(int element)
    {
        var of = new List<uint>();
        for (var t = 0; t < Mesh.TriangleElement.Length; t++)
            if (DisplayMesh.FromElementKey(Mesh.TriangleElement[t]).Id == element) of.AddRange(Triangles.AsSpan(3 * t, 3));
        return of.ToArray();
    }

    public int NodeCount => Vertices.Length;
    public int ShapeCount => NodeCount == 0 ? 0 : Shapes.Length / (3 * NodeCount);

    /// <summary>Offset, in floats, of shape <paramref name="shape"/> in <see cref="Shapes"/>.</summary>
    public uint ShapeOffset(int shape) => (uint)(shape * 3 * NodeCount);

    public long GpuBytes => (long)Vertices.Length * AnalysisVertex.SizeInBytes + 4L * (Triangles.Length + Lines.Length) + 4L * Math.Max(Shapes.Length, 3);

    /// <summary>
    /// Packs <paramref name="mesh"/> (engine coordinates, metres) into the scene whose origin is
    /// <paramref name="origin"/>. <paramref name="engineToSource"/> is added to engine coordinates
    /// to get the source model's metres (zero when the engine model was made from the same model).
    /// Time-history frames beyond <paramref name="shapeBudgetBytes"/> are thinned evenly (every n-th
    /// kept, plus the last); static and mode shapes are never thinned.
    /// </summary>
    public static AnalysisLayer Build(DisplayMesh mesh, SceneOrigin origin, IReadOnlyList<ShapeSetInput>? sets = null,
        long shapeBudgetBytes = 512L << 20, (double X, double Y, double Z) engineToSource = default)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var n = mesh.NodeCount;
        var verts = new AnalysisVertex[n];
        var p = mesh.Positions;
        for (var i = 0; i < n; i++)
        {
            var v = origin.ToScene(p[3 * i] + engineToSource.X, p[3 * i + 1] + engineToSource.Y, p[3 * i + 2] + engineToSource.Z);
            verts[i] = new AnalysisVertex { X = v.X, Y = v.Y, Z = v.Z, Node = (uint)i };
        }
        var tris = Array.ConvertAll(mesh.Triangles, x => (uint)x);
        var lines = new uint[mesh.Edges.Length + mesh.Members.Length];
        for (var i = 0; i < mesh.Edges.Length; i++) lines[i] = (uint)mesh.Edges[i];
        for (var i = 0; i < mesh.Members.Length; i++) lines[mesh.Edges.Length + i] = (uint)mesh.Members[i];

        sets ??= Array.Empty<ShapeSetInput>();
        var notes = new List<string>();
        foreach (var s in sets)
            foreach (var f in s.Frames)
                if (f.NodeCount != n) throw new ArgumentException($"Shape set '{s.Name}': a frame has {f.NodeCount} nodes, the mesh has {n}.");

        // Fit: keep static and mode shapes whole; thin time histories evenly if over budget.
        long perShape = 12L * Math.Max(n, 1);
        long fixedShapes = sets.Where(s => s.Kind != ShapeKind.TimeHistory).Sum(s => (long)s.Frames.Count);
        long thFrames = sets.Where(s => s.Kind == ShapeKind.TimeHistory).Sum(s => (long)s.Frames.Count);
        var stride = 1;
        if (n > 0 && thFrames > 0)
        {
            var room = shapeBudgetBytes / perShape - fixedShapes;
            if (room < 2 * sets.Count(s => s.Kind == ShapeKind.TimeHistory))
                throw new InsufficientGraphicsMemoryException($"Not enough graphics memory for the results: {fixedShapes + thFrames:N0} shapes of {n:N0} nodes need {(fixedShapes + thFrames) * perShape >> 20:N0} MB, {shapeBudgetBytes >> 20:N0} MB allowed.");
            stride = GpuBudget.FrameStride(thFrames, room);
        }
        else if (n > 0 && fixedShapes * perShape > shapeBudgetBytes)
            throw new InsufficientGraphicsMemoryException($"Not enough graphics memory for the results: {fixedShapes:N0} shapes of {n:N0} nodes need {fixedShapes * perShape >> 20:N0} MB, {shapeBudgetBytes >> 20:N0} MB allowed.");
        if (stride > 1) notes.Add($"Time-history frames thinned to every {stride}th to fit the graphics card.");

        var kept = sets.Select(s => s.Kind == ShapeKind.TimeHistory ? KeepEvery(s.Frames, stride) : s.Frames).ToArray();
        var total = kept.Sum(k => (long)k.Count);
        if (total * 3 * n > Array.MaxLength) throw new InsufficientGraphicsMemoryException("Too many shapes for one buffer.");
        var shapes = new float[total * 3 * n];
        var outSets = new List<ShapeSet>();
        var at = 0;
        for (var si = 0; si < sets.Count; si++)
        {
            var s = sets[si];
            var max = 0f;
            foreach (var f in kept[si])
            {
                Array.Copy(f.Values, 0, shapes, (long)at * 3 * n, 3L * n);
                max = MathF.Max(max, f.MaxMagnitude());
                at++;
            }
            var first = at - kept[si].Count;
            var size = mesh.Size();
            var scale = s.Kind == ShapeKind.Values ? 0f : max > 0 && float.IsFinite(max) && size > 0 ? 0.05f * size / max : 1f;
            outSets.Add(new ShapeSet(s.Name, s.Kind, first, kept[si].Count, s.Kind == ShapeKind.TimeHistory ? stride : 1, s.Period, s.TimeStep, max, scale));
        }
        return new AnalysisLayer(mesh, verts, tris, lines, shapes, outSets, notes);
    }

    private static IReadOnlyList<NodalField> KeepEvery(IReadOnlyList<NodalField> frames, int stride)
    {
        if (stride <= 1) return frames;
        var list = new List<NodalField>();
        for (var i = 0; i < frames.Count; i += stride) list.Add(frames[i]);
        if ((frames.Count - 1) % stride != 0) list.Add(frames[^1]); // always keep the last frame
        return list;
    }
}

/// <summary>The results or model do not fit in the graphics memory allowed.</summary>
public sealed class InsufficientGraphicsMemoryException : Exception
{
    public InsufficientGraphicsMemoryException(string message) : base(message) { }
}

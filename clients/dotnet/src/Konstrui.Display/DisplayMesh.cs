namespace Konstrui.Display;

/// <summary>
/// A model ready to draw: one position per engine node, shell faces as triangles, shell element
/// edges and members as lines. All indices point into <see cref="Positions"/> (node index, not
/// engine node id). Coordinates are the engine's, in metres.
/// </summary>
public sealed class DisplayMesh
{
    internal DisplayMesh(int[] nodeIds, float[] positions, int[] triangles, int[] edges, int[] members,
        int[] triangleElement, IReadOnlyList<string> notDrawn)
    {
        NodeIds = nodeIds;
        Positions = positions;
        Triangles = triangles;
        Edges = edges;
        Members = members;
        TriangleElement = triangleElement;
        NotDrawn = notDrawn;
        var map = new Dictionary<int, int>(nodeIds.Length);
        for (var i = 0; i < nodeIds.Length; i++) map[nodeIds[i]] = i;
        _index = map;
    }

    private readonly Dictionary<int, int> _index;

    /// <summary>Engine node id of each node index.</summary>
    public int[] NodeIds { get; }

    /// <summary>x, y, z per node index (3 floats per node), metres.</summary>
    public float[] Positions { get; }

    /// <summary>Shell faces: 3 node indices per triangle. Quads are split into 2 triangles.</summary>
    public int[] Triangles { get; }

    /// <summary>Shell element edges, each shared edge once: 2 node indices per line.</summary>
    public int[] Edges { get; }

    /// <summary>Frame, truss and cable members: 2 node indices per line.</summary>
    public int[] Members { get; }

    /// <summary>For each triangle, the engine element it came from (as "family:id", see <see cref="ElementKey"/>).</summary>
    public int[] TriangleElement { get; }

    /// <summary>Element families in the model that this mesh doesn't draw (for example solid shells), with counts.</summary>
    public IReadOnlyList<string> NotDrawn { get; }

    public int NodeCount => NodeIds.Length;
    public int TriangleCount => Triangles.Length / 3;
    public int EdgeCount => Edges.Length / 2;
    public int MemberCount => Members.Length / 2;

    /// <summary>The node index of an engine node id, or -1.</summary>
    public int IndexOf(int nodeId) => _index.TryGetValue(nodeId, out var i) ? i : -1;

    /// <summary>Lowest and highest corner of the model.</summary>
    public (float MinX, float MinY, float MinZ, float MaxX, float MaxY, float MaxZ) Bounds()
    {
        if (NodeCount == 0) return (0, 0, 0, 0, 0, 0);
        float x0 = float.MaxValue, y0 = float.MaxValue, z0 = float.MaxValue;
        float x1 = float.MinValue, y1 = float.MinValue, z1 = float.MinValue;
        var p = Positions;
        for (var i = 0; i < p.Length; i += 3)
        {
            x0 = MathF.Min(x0, p[i]); x1 = MathF.Max(x1, p[i]);
            y0 = MathF.Min(y0, p[i + 1]); y1 = MathF.Max(y1, p[i + 1]);
            z0 = MathF.Min(z0, p[i + 2]); z1 = MathF.Max(z1, p[i + 2]);
        }
        return (x0, y0, z0, x1, y1, z1);
    }

    /// <summary>Length of the bounding box diagonal, metres.</summary>
    public float Size()
    {
        var b = Bounds();
        float dx = b.MaxX - b.MinX, dy = b.MaxY - b.MinY, dz = b.MaxZ - b.MinZ;
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    /// <summary>Packs an element family and id into one int for <see cref="TriangleElement"/>.</summary>
    public static int ElementKey(ShellFamily family, int id) => ((int)family << 28) | (id & 0x0FFFFFFF);

    /// <summary>Unpacks <see cref="ElementKey"/>.</summary>
    public static (ShellFamily Family, int Id) FromElementKey(int key) => ((ShellFamily)((key >> 28) & 0xF), key & 0x0FFFFFFF);
}

/// <summary>The engine's shell element families that are drawn.</summary>
public enum ShellFamily
{
    Quad = 1,
    Plate = 2,
    Quad9 = 3,
    CurvedShell = 4,
}

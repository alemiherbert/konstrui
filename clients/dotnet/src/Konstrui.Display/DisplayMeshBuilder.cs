using System.Text.Json;

namespace Konstrui.Display;

/// <summary>Builds a <see cref="DisplayMesh"/> node by node and element by element, or from an engine model.</summary>
public sealed class DisplayMeshBuilder
{
    private readonly List<int> _nodeIds = new();
    private readonly List<float> _pos = new();
    private readonly Dictionary<int, int> _index = new();
    private readonly List<int> _tris = new();
    private readonly List<int> _triElement = new();
    private readonly List<int> _members = new();
    // Every element edge as (low << 32 | high); duplicates are removed once, by sorting, in Build.
    // A hash set here was very slow on big grids: long's hash is low ^ high, which collides badly
    // for neighbouring node indices.
    private readonly List<long> _edgeKeys = new();
    private readonly Dictionary<string, int> _notDrawn = new();

    public DisplayMeshBuilder AddNode(int id, double x, double y, double z)
    {
        if (_index.ContainsKey(id)) throw new ArgumentException($"Node {id} added twice.");
        _index[id] = _nodeIds.Count;
        _nodeIds.Add(id);
        _pos.Add((float)x); _pos.Add((float)y); _pos.Add((float)z);
        return this;
    }

    private int Idx(int nodeId, string where) =>
        _index.TryGetValue(nodeId, out var i) ? i : throw new ArgumentException($"{where}: node {nodeId} does not exist.");

    /// <summary>A 3-node plate (DKT triangle).</summary>
    public DisplayMeshBuilder AddPlate(int id, int n1, int n2, int n3)
    {
        var w = $"plate {id}";
        int a = Idx(n1, w), b = Idx(n2, w), c = Idx(n3, w);
        Tri(a, b, c, DisplayMesh.ElementKey(ShellFamily.Plate, id));
        Edge(a, b); Edge(b, c); Edge(c, a);
        return this;
    }

    /// <summary>A 4-node quad (MITC4) or curved shell, corners in order around the element.</summary>
    public DisplayMeshBuilder AddQuad(int id, int n1, int n2, int n3, int n4, ShellFamily family = ShellFamily.Quad)
    {
        var w = $"{family} {id}";
        int a = Idx(n1, w), b = Idx(n2, w), c = Idx(n3, w), d = Idx(n4, w);
        var key = DisplayMesh.ElementKey(family, id);
        // Split along the shorter diagonal so a warped or skewed quad looks closest to its surface.
        if (Dist2(a, c) <= Dist2(b, d)) { Tri(a, b, c, key); Tri(a, c, d, key); }
        else { Tri(a, b, d, key); Tri(b, c, d, key); }
        Edge(a, b); Edge(b, c); Edge(c, d); Edge(d, a);
        return this;
    }

    /// <summary>A flat face with no lines round it, corners in order: for the sides of a solid shape. Drawn as a quad of element <paramref name="id"/>.</summary>
    public DisplayMeshBuilder AddFace(int id, int n1, int n2, int n3, int n4)
    {
        var w = $"face of {id}";
        int a = Idx(n1, w), b = Idx(n2, w), c = Idx(n3, w), d = Idx(n4, w);
        var key = DisplayMesh.ElementKey(ShellFamily.Quad, id);
        Tri(a, b, c, key);
        if (c != d) Tri(a, c, d, key);
        return this;
    }

    /// <summary>
    /// A 9-node quad. Node order: 4 corners, 4 mid-sides (side 1-2, 2-3, 3-4, 4-1), centre, as the
    /// engine's quad9. Drawn as 4 sub-quads so the curved edges show.
    /// </summary>
    public DisplayMeshBuilder AddQuad9(int id, ReadOnlySpan<int> nodes)
    {
        if (nodes.Length != 9) throw new ArgumentException($"quad9 {id}: needs 9 nodes.");
        var w = $"quad9 {id}";
        Span<int> n = stackalloc int[9];
        for (var i = 0; i < 9; i++) n[i] = Idx(nodes[i], w);
        var key = DisplayMesh.ElementKey(ShellFamily.Quad9, id);
        void Sub(int a, int b, int c, int d) { Tri(a, b, c, key); Tri(a, c, d, key); }
        Sub(n[0], n[4], n[8], n[7]);
        Sub(n[4], n[1], n[5], n[8]);
        Sub(n[8], n[5], n[2], n[6]);
        Sub(n[7], n[8], n[6], n[3]);
        Edge(n[0], n[4]); Edge(n[4], n[1]); Edge(n[1], n[5]); Edge(n[5], n[2]);
        Edge(n[2], n[6]); Edge(n[6], n[3]); Edge(n[3], n[7]); Edge(n[7], n[0]);
        return this;
    }

    /// <summary>A frame, truss or cable member between two nodes.</summary>
    public DisplayMeshBuilder AddMember(int id, int nodeI, int nodeJ)
    {
        var w = $"member {id}";
        _members.Add(Idx(nodeI, w));
        _members.Add(Idx(nodeJ, w));
        return this;
    }

    /// <summary>Records element families present in the model that aren't drawn.</summary>
    public DisplayMeshBuilder NotDrawn(string family, int count)
    {
        if (count > 0) _notDrawn[family] = _notDrawn.GetValueOrDefault(family) + count;
        return this;
    }

    private float Dist2(int a, int b)
    {
        float dx = _pos[3 * a] - _pos[3 * b], dy = _pos[3 * a + 1] - _pos[3 * b + 1], dz = _pos[3 * a + 2] - _pos[3 * b + 2];
        return dx * dx + dy * dy + dz * dz;
    }

    private void Tri(int a, int b, int c, int key)
    {
        _tris.Add(a); _tris.Add(b); _tris.Add(c);
        _triElement.Add(key);
    }

    private void Edge(int a, int b)
    {
        var (lo, hi) = a < b ? (a, b) : (b, a);
        if (lo == hi) return;
        _edgeKeys.Add(((long)lo << 32) | (uint)hi);
    }

    private int[] UniqueEdges()
    {
        var keys = _edgeKeys.ToArray();
        Array.Sort(keys);
        var edges = new List<int>(keys.Length);
        for (var i = 0; i < keys.Length; i++)
        {
            if (i > 0 && keys[i] == keys[i - 1]) continue;
            edges.Add((int)(keys[i] >> 32));
            edges.Add((int)(keys[i] & 0xFFFFFFFF));
        }
        return edges.ToArray();
    }

    /// <summary>The finished mesh. Edges come sorted by their lower node index, then the higher.</summary>
    public DisplayMesh Build() => new(
        _nodeIds.ToArray(), _pos.ToArray(), _tris.ToArray(), UniqueEdges(), _members.ToArray(), _triElement.ToArray(),
        _notDrawn.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}: {kv.Value}").ToArray());

    /// <summary>
    /// Builds the mesh from an engine 3D model in the engine's JSON form (the <c>input</c> sent to
    /// <c>linear3d</c>, or the <c>solver</c> part of a modal input): nodes, elements (frame, truss,
    /// cable), quads, plates, quad9s and curvedShells. Solid shells and curved beams are listed in
    /// <see cref="DisplayMesh.NotDrawn"/>.
    /// </summary>
    public static DisplayMesh FromEngineModel(JsonElement model)
    {
        var b = new DisplayMeshBuilder();
        // Sorted by id so the same model always gives the same node order.
        var nodes = Table(model, "nodes").Select(n => (Id: n.GetProperty("id").GetInt32(), N: n)).OrderBy(t => t.Id);
        foreach (var (id, n) in nodes)
            b.AddNode(id, n.GetProperty("x").GetDouble(), n.GetProperty("y").GetDouble(), n.GetProperty("z").GetDouble());

        foreach (var e in Sorted(model, "elements"))
            b.AddMember(e.GetProperty("id").GetInt32(), e.GetProperty("nodeI").GetInt32(), e.GetProperty("nodeJ").GetInt32());
        foreach (var e in Sorted(model, "quads"))
        {
            var n = Nodes(e, 4);
            b.AddQuad(e.GetProperty("id").GetInt32(), n[0], n[1], n[2], n[3]);
        }
        foreach (var e in Sorted(model, "curvedShells"))
        {
            var n = Nodes(e, 4);
            b.AddQuad(e.GetProperty("id").GetInt32(), n[0], n[1], n[2], n[3], ShellFamily.CurvedShell);
        }
        foreach (var e in Sorted(model, "plates"))
        {
            var n = Nodes(e, 3);
            b.AddPlate(e.GetProperty("id").GetInt32(), n[0], n[1], n[2]);
        }
        foreach (var e in Sorted(model, "quad9s"))
            b.AddQuad9(e.GetProperty("id").GetInt32(), Nodes(e, 9));

        b.NotDrawn("solidShells", Table(model, "solidShells").Count());
        if (model.TryGetProperty("curvedBeams", out var cb) && cb.ValueKind == JsonValueKind.Array)
            b.NotDrawn("curvedBeams", cb.GetArrayLength());
        return b.Build();
    }

    private static IEnumerable<JsonElement> Table(JsonElement model, string name)
    {
        if (!model.TryGetProperty(name, out var t)) return Array.Empty<JsonElement>();
        return t.ValueKind switch
        {
            JsonValueKind.Object => t.EnumerateObject().Select(p => p.Value),
            JsonValueKind.Array => t.EnumerateArray(),
            _ => Array.Empty<JsonElement>(),
        };
    }

    private static IEnumerable<JsonElement> Sorted(JsonElement model, string name) =>
        Table(model, name).OrderBy(e => e.GetProperty("id").GetInt32());

    private static int[] Nodes(JsonElement e, int count)
    {
        var arr = e.GetProperty("nodes");
        if (arr.GetArrayLength() != count)
            throw new ArgumentException($"element {e.GetProperty("id")}: expected {count} nodes, got {arr.GetArrayLength()}.");
        var n = new int[count];
        var i = 0;
        foreach (var v in arr.EnumerateArray()) n[i++] = v.GetInt32();
        return n;
    }
}

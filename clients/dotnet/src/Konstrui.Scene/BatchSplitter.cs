namespace Konstrui.Scene;

/// <summary>
/// Cuts a batch into pieces small enough for one Direct3D 11 buffer each. A single buffer may be
/// no bigger than max(128 MB, a quarter of the card's memory), so a 40 million triangle model must
/// go up in parts. Each part gets its own compact vertex list; triangles, their order and the
/// element spans are kept (a span cut by a part boundary continues in the next part).
/// </summary>
public static class BatchSplitter
{
    /// <summary>4 M vertices × 20 B = 80 MB.</summary>
    public const int DefaultMaxVertices = 4 << 20;

    /// <summary>24 M indices × 4 B = 96 MB (8 M triangles).</summary>
    public const int DefaultMaxIndices = 24 << 20;

    public static IReadOnlyList<SceneBatch> Split(SceneBatch batch, int maxVertices = DefaultMaxVertices, int maxIndices = DefaultMaxIndices)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (maxVertices < 3 || maxIndices < 3) throw new ArgumentOutOfRangeException(nameof(maxVertices), "A part must hold at least one triangle.");
        if (batch.Vertices.Length <= maxVertices && batch.Opaque.Length + batch.Transparent.Length <= maxIndices) return new[] { batch };

        var parts = new List<SceneBatch>();
        var map = new int[batch.Vertices.Length];     // new index of an old vertex in the current part
        var stamp = new int[batch.Vertices.Length];   // which part the map entry belongs to
        var part = new Part(1);

        void Close()
        {
            if (part.Vertices.Count == 0) return;
            parts.Add(part.ToBatch());
            part = new Part(part.Number + 1);
        }

        uint Vertex(uint old)
        {
            if (stamp[old] != part.Number)
            {
                stamp[old] = part.Number;
                map[old] = part.Vertices.Count;
                part.Vertices.Add(batch.Vertices[old]);
            }
            return (uint)map[old];
        }

        void Run(uint[] indices, bool transparent)
        {
            // Walk the spans in index order; triangles outside any span still go in, with no span.
            var spans = batch.Elements.Where(e => e.Transparent == transparent).OrderBy(e => e.FirstIndex).ToList();
            var at = 0;
            foreach (var s in spans.Append(new ElementSpan(-1, transparent, indices.Length, 0)))
            {
                if (s.FirstIndex > at) Triangles(indices, at, s.FirstIndex, -1, transparent, noSpan: true);
                if (s.IndexCount > 0) Triangles(indices, s.FirstIndex, s.FirstIndex + s.IndexCount, s.ElementId, transparent, noSpan: false);
                at = Math.Max(at, s.FirstIndex + s.IndexCount);
            }
        }

        void Triangles(uint[] indices, int from, int to, long element, bool transparent, bool noSpan)
        {
            var list = transparent ? part.Transparent : part.Opaque;
            var first = list.Count;
            to = Math.Min(to, indices.Length);
            for (var i = from; i + 2 < to; i += 3)
            {
                // Room for three new vertices and one triangle, or start a new part.
                if (part.Vertices.Count + 3 > maxVertices || part.Opaque.Count + part.Transparent.Count + 3 > maxIndices)
                {
                    if (!noSpan && list.Count > first) part.Elements.Add(new ElementSpan(element, transparent, first, list.Count - first));
                    Close();
                    list = transparent ? part.Transparent : part.Opaque;
                    first = list.Count;
                }
                list.Add(Vertex(indices[i]));
                list.Add(Vertex(indices[i + 1]));
                list.Add(Vertex(indices[i + 2]));
            }
            if (!noSpan && list.Count > first) part.Elements.Add(new ElementSpan(element, transparent, first, list.Count - first));
        }

        Run(batch.Opaque, false);
        Run(batch.Transparent, true);
        Close();
        return parts;
    }

    private sealed class Part
    {
        public Part(int number) { Number = number; }
        public int Number { get; }
        public readonly List<BuildingVertex> Vertices = new();
        public readonly List<uint> Opaque = new();
        public readonly List<uint> Transparent = new();
        public readonly List<ElementSpan> Elements = new();
        public SceneBatch ToBatch() => new(Vertices.ToArray(), Opaque.ToArray(), Transparent.ToArray(), Elements.ToArray());
    }
}

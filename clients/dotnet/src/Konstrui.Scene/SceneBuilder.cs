using System.Diagnostics;
using System.Numerics;

namespace Konstrui.Scene;

/// <summary>How a polymesh gives its normals (as Revit's DistributionOfNormals).</summary>
public enum NormalDistribution
{
    /// <summary>One normal per point.</summary>
    AtEachPoint,
    /// <summary>One normal per triangle.</summary>
    OnEachFacet,
    /// <summary>One normal for the whole face.</summary>
    OnePerFace,
}

public sealed class SceneBuilderOptions
{
    /// <summary>Metres per source unit: 0.3048 for Revit's internal feet.</summary>
    public double UnitsToMetres { get; init; } = 1.0;

    /// <summary>
    /// The source point (in metres) to use as scene (0, 0, 0). When not given, the first point
    /// exported, rounded to whole metres, is used: all geometry then sits close to the origin, so
    /// 32-bit coordinates stay precise even for models placed far from the survey point.
    /// </summary>
    public SceneOrigin? Origin { get; init; }

    /// <summary>Keep repeated family geometry once per type. Off exports every copy in full.</summary>
    public bool UseInstancing { get; init; } = true;

    /// <summary>A definition used fewer times than this is baked into the static batch (fewer draw calls).</summary>
    public int MinInstances { get; init; } = 2;

    /// <summary>Stop adding triangles beyond this many (kept triangles), and mark the scene truncated.</summary>
    public long MaxTriangles { get; init; } = 40_000_000;

    /// <summary>Triangles with less area than this (square metres) are dropped.</summary>
    public double MinTriangleArea { get; init; } = 1e-10;

    public CancellationToken Cancel { get; init; }
}

/// <summary>
/// Collects a model's tessellated geometry, in the order a Revit custom exporter reports it, into a
/// <see cref="SceneModel"/>. Revit-free, so every rule here is tested on any machine:
/// <list type="bullet">
/// <item>Transforms nest (links, family instances, nested families), kept in doubles.</item>
/// <item>The first copy of a family's geometry is stored once; later copies only add a transform,
/// and <see cref="BeginInstance"/> returns false so the exporter can tell Revit to skip them.</item>
/// <item>Nested families inside a stored definition are flattened into it.</item>
/// <item>Coordinates become metres from the scene origin as 32-bit floats.</item>
/// <item>Triangles with no area or with non-finite corners are dropped and counted.</item>
/// </list>
/// Robust to Revit either calling or not calling OnInstanceEnd for an instance it was told to skip.
/// </summary>
public sealed class SceneBuilder
{
    private enum FrameKind { Instance, Link, Skipped }

    private readonly record struct Frame(FrameKind Kind, Affine3d Transform, string? Key, bool StartsDefinition, int LinkScope);

    private sealed class Writer
    {
        public readonly GrowBuffer<BuildingVertex> Vertices = new();
        public readonly GrowBuffer<uint> Opaque = new();
        public readonly GrowBuffer<uint> Transparent = new();
        public readonly List<ElementSpan> Elements = new();

        public void Note(long element, bool transparent, long firstIndex, int count)
        {
            if (count == 0) return;
            if (Elements.Count > 0)
            {
                var last = Elements[^1];
                if (last.ElementId == element && last.Transparent == transparent && last.FirstIndex + last.IndexCount == firstIndex)
                {
                    Elements[^1] = last with { IndexCount = last.IndexCount + count };
                    return;
                }
            }
            Elements.Add(new ElementSpan(element, transparent, (int)firstIndex, count));
        }

        public SceneBatch ToBatch() => new(Vertices.ToArray(), Opaque.ToArray(), Transparent.ToArray(), Elements.ToArray());
    }

    private sealed class Definition
    {
        public Definition(string key) { Key = key; }
        public string Key { get; }
        public Writer Writer { get; } = new();
        public List<SceneInstance> Instances { get; } = new();
    }

    private readonly SceneBuilderOptions _o;
    private readonly Writer _static = new();
    private readonly Dictionary<string, Definition> _defs = new(StringComparer.Ordinal);
    private readonly List<Definition> _defOrder = new();
    private readonly List<Frame> _frames = new();
    private readonly Stack<(long Id, int Depth)> _elements = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly SceneStats _stats = new();
    private Definition? _recording;
    private SceneOrigin? _origin;
    private Rgba _material = Rgba.Default;
    private int _linkScopes;
    private bool _built;

    // Scratch for one polymesh, reused.
    private Vector3[] _pts = Array.Empty<Vector3>();
    private bool[] _ptOk = Array.Empty<bool>();
    private int[] _ptVertex = Array.Empty<int>();

    public SceneBuilder(SceneBuilderOptions? options = null)
    {
        _o = options ?? new SceneBuilderOptions();
        if (!(_o.UnitsToMetres > 0) || !double.IsFinite(_o.UnitsToMetres)) throw new ArgumentOutOfRangeException(nameof(options), "UnitsToMetres must be positive.");
        _origin = _o.Origin;
    }

    /// <summary>True once the cancellation token fires; the exporter should report it to Revit.</summary>
    public bool IsCancelled => _o.Cancel.IsCancellationRequested;

    /// <summary>Begin/end calls that did not pair up (each is repaired and counted).</summary>
    public int UnbalancedCalls { get; private set; }

    /// <summary>Whether the source reported an end for instances it was told to skip; null until one was skipped and resolved.</summary>
    public bool? EndCalledAfterSkip { get; private set; }

    private Affine3d Top => _frames.Count == 0 ? Affine3d.Identity : _frames[^1].Transform;
    private int LinkScope => _frames.Count == 0 ? 0 : _frames[^1].LinkScope;
    private long CurrentElement => _elements.Count == 0 ? -1 : _elements.Peek().Id;

    public void BeginElement(long elementId)
    {
        ThrowIfBuilt();
        DropStaleSkipped();
        _elements.Push((elementId, _frames.Count));
        _material = Rgba.Default;
        _stats.Elements++;
    }

    public void EndElement()
    {
        ThrowIfBuilt();
        DropStaleSkipped();
        if (_elements.Count == 0) { UnbalancedCalls++; return; }
        var (_, depth) = _elements.Pop();
        if (_frames.Count != depth)
        {
            UnbalancedCalls++;
            while (_frames.Count > depth) PopFrame();
        }
    }

    /// <summary>The material for the triangles that follow, until the next call or element.</summary>
    public void SetMaterial(Rgba color) => _material = color;

    /// <summary>
    /// A family instance starts. <paramref name="key"/> names its geometry (Revit's symbol geometry
    /// id); <paramref name="transform"/> places it inside whatever encloses it. Returns false when the
    /// geometry is already stored: the copy is recorded, and its contents should be skipped.
    /// </summary>
    public bool BeginInstance(string key, Affine3d transform)
    {
        ThrowIfBuilt();
        ArgumentNullException.ThrowIfNull(key);
        DropStaleSkipped();
        var world = Top.Then(transform);
        if (_recording != null || !_o.UseInstancing || !transform.IsFinite)
        {
            _frames.Add(new Frame(FrameKind.Instance, world, key, false, LinkScope));
            return true;
        }
        var scoped = LinkScope == 0 ? key : $"{LinkScope}|{key}";
        if (_defs.TryGetValue(scoped, out var def))
        {
            def.Instances.Add(new SceneInstance(CurrentElement, ToInstance(world)));
            _frames.Add(new Frame(FrameKind.Skipped, world, key, false, LinkScope));
            _stats.InstancesSkipped++;
            return false;
        }
        def = new Definition(scoped);
        _defs.Add(scoped, def);
        _defOrder.Add(def);
        def.Instances.Add(new SceneInstance(CurrentElement, ToInstance(world)));
        _recording = def;
        // Geometry inside is written in the family's own coordinates.
        _frames.Add(new Frame(FrameKind.Instance, Affine3d.Identity, key, true, LinkScope));
        return true;
    }

    public void EndInstance(string key)
    {
        ThrowIfBuilt();
        if (_frames.Count > 0 && _frames[^1].Kind == FrameKind.Skipped)
        {
            if (string.Equals(_frames[^1].Key, key, StringComparison.Ordinal))
            {
                EndCalledAfterSkip = true;
                _frames.RemoveAt(_frames.Count - 1);
                return;
            }
            DropStaleSkipped();
        }
        if (_frames.Count > 0 && _frames[^1].Kind == FrameKind.Instance) { PopFrame(); return; }
        UnbalancedCalls++;
    }

    /// <summary>A linked model starts, placed by <paramref name="transform"/>.</summary>
    public void BeginLink(Affine3d transform)
    {
        ThrowIfBuilt();
        DropStaleSkipped();
        _frames.Add(new Frame(FrameKind.Link, Top.Then(transform), null, false, ++_linkScopes));
    }

    public void EndLink()
    {
        ThrowIfBuilt();
        DropStaleSkipped();
        if (_frames.Count > 0 && _frames[^1].Kind == FrameKind.Link) { PopFrame(); return; }
        UnbalancedCalls++;
    }

    /// <summary>
    /// A tessellated face: <paramref name="points"/> x, y, z per point (source units, in the
    /// coordinates of the innermost instance or link), <paramref name="normals"/> x, y, z per normal,
    /// <paramref name="facets"/> three point indices per triangle.
    /// </summary>
    public void AddPolymesh(ReadOnlySpan<double> points, ReadOnlySpan<double> normals, NormalDistribution distribution, ReadOnlySpan<int> facets)
    {
        ThrowIfBuilt();
        DropStaleSkipped();
        if (_stats.Truncated) return;
        if (points.Length % 3 != 0 || facets.Length % 3 != 0) throw new ArgumentException("Points, normals and facets come in threes.");
        var nPts = points.Length / 3;
        var nFacets = facets.Length / 3;
        _stats.TrianglesIn += nFacets;
        if (nPts == 0 || nFacets == 0) return;

        var t = Top;
        var inDef = _recording != null;
        var s = _o.UnitsToMetres;
        EnsureScratch(nPts);
        for (var i = 0; i < nPts; i++)
        {
            var (x, y, z) = t.OfPoint(points[3 * i], points[3 * i + 1], points[3 * i + 2]);
            x *= s; y *= s; z *= s;
            var ok = double.IsFinite(x) && double.IsFinite(y) && double.IsFinite(z);
            if (ok && !inDef && _origin == null)
                _origin = new SceneOrigin(Math.Round(x), Math.Round(y), Math.Round(z));
            Vector3 p = !ok ? default : inDef ? new((float)x, (float)y, (float)z) : _origin!.Value.ToScene(x, y, z);
            _ptOk[i] = ok && float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
            _pts[i] = p;
            _ptVertex[i] = -1;
        }

        var nNormals = normals.Length / 3;
        var w = inDef ? _recording!.Writer : _static;
        var transparent = _material.IsTransparent;
        var list = transparent ? w.Transparent : w.Opaque;
        var firstIndex = list.Count;
        var color = _material.Packed;
        var minArea2 = 4 * _o.MinTriangleArea * _o.MinTriangleArea; // |cross| = 2 × area
        var kept = 0;

        for (var f = 0; f < nFacets; f++)
        {
            if (_stats.TrianglesKept >= _o.MaxTriangles) { _stats.Truncated = true; break; }
            int a = facets[3 * f], b = facets[3 * f + 1], c = facets[3 * f + 2];
            if ((uint)a >= (uint)nPts || (uint)b >= (uint)nPts || (uint)c >= (uint)nPts || !_ptOk[a] || !_ptOk[b] || !_ptOk[c])
            { _stats.TrianglesDropped++; continue; }
            var cross = Vector3.Cross(_pts[b] - _pts[a], _pts[c] - _pts[a]);
            var area2 = (double)cross.LengthSquared();
            if (!(area2 > minArea2)) { _stats.TrianglesDropped++; continue; }
            var faceNormal = cross / MathF.Sqrt((float)area2);

            uint ia, ib, ic;
            if (distribution == NormalDistribution.OnEachFacet)
            {
                var n = nNormals > f ? Normal(t, normals, f, faceNormal) : faceNormal;
                ia = Emit(w, _pts[a], n, color); ib = Emit(w, _pts[b], n, color); ic = Emit(w, _pts[c], n, color);
            }
            else
            {
                ia = Shared(w, t, a, normals, nNormals, distribution, faceNormal, color);
                ib = Shared(w, t, b, normals, nNormals, distribution, faceNormal, color);
                ic = Shared(w, t, c, normals, nNormals, distribution, faceNormal, color);
            }
            list.Add(ia); list.Add(ib); list.Add(ic);
            kept++;
            _stats.TrianglesKept++;
        }
        w.Note(CurrentElement, transparent, firstIndex, kept * 3);
    }

    /// <summary>Finishes the scene. The builder cannot be used after this.</summary>
    public SceneModel Build()
    {
        ThrowIfBuilt();
        _built = true;
        if (_elements.Count != 0 || _frames.Count(f => f.Kind != FrameKind.Skipped) != 0) UnbalancedCalls++;
        var origin = _origin ?? SceneOrigin.Zero;

        var defs = new List<SceneDefinition>();
        var bakeInto = _static;
        foreach (var d in _defOrder)
        {
            if (d.Writer.Vertices.Count == 0) continue;
            if (d.Instances.Count < Math.Max(1, _o.MinInstances))
            {
                foreach (var inst in d.Instances) Bake(d.Writer, inst, bakeInto);
                _stats.DefinitionsBaked++;
                continue;
            }
            defs.Add(new SceneDefinition(d.Key, d.Writer.ToBatch(), d.Instances.ToArray()));
        }
        var statics = _static.ToBatch();
        _stats.BuildTime = _clock.Elapsed;
        return new SceneModel(origin, statics, defs, _stats);
    }

    private static void Bake(Writer from, SceneInstance inst, Writer to)
    {
        var baseVertex = to.Vertices.Count;
        if (baseVertex + from.Vertices.Count > uint.MaxValue) throw new InvalidOperationException("The scene has too many vertices.");
        for (long i = 0; i < from.Vertices.Count; i++)
        {
            var v = from.Vertices[i];
            var p = inst.Transform.OfPoint(v.Position);
            var n = inst.Transform.OfVector(v.Normal);
            var len = n.Length();
            n = len > 0 ? n / len : Vector3.UnitZ;
            var (nx, ny) = OctNormal.Encode(n.X, n.Y, n.Z);
            to.Vertices.Add(new BuildingVertex { X = p.X, Y = p.Y, Z = p.Z, Nx = nx, Ny = ny, Rgba = v.Rgba });
        }
        Copy(from.Opaque, to.Opaque, (uint)baseVertex, false, inst.ElementId, to);
        Copy(from.Transparent, to.Transparent, (uint)baseVertex, true, inst.ElementId, to);
    }

    private static void Copy(GrowBuffer<uint> src, GrowBuffer<uint> dst, uint offset, bool transparent, long element, Writer to)
    {
        if (src.Count == 0) return;
        var first = dst.Count;
        for (long i = 0; i < src.Count; i++) dst.Add(src[i] + offset);
        // A baked copy belongs to the instance's element as a whole.
        to.Note(element, transparent, first, (int)src.Count);
    }

    private InstanceTransform ToInstance(Affine3d world)
    {
        var s = _o.UnitsToMetres;
        // Positions inside the definition are already in metres; the rotation part is unitless.
        var (tx, ty, tz) = (world.Tx * s, world.Ty * s, world.Tz * s);
        if (_origin == null) _origin = new SceneOrigin(Math.Round(tx), Math.Round(ty), Math.Round(tz));
        var o = _origin.Value;
        return new InstanceTransform
        {
            M11 = (float)world.Xx, M12 = (float)world.Yx, M13 = (float)world.Zx, M14 = (float)(tx - o.X),
            M21 = (float)world.Xy, M22 = (float)world.Yy, M23 = (float)world.Zy, M24 = (float)(ty - o.Y),
            M31 = (float)world.Xz, M32 = (float)world.Yz, M33 = (float)world.Zz, M34 = (float)(tz - o.Z),
        };
    }

    private static Vector3 Normal(Affine3d t, ReadOnlySpan<double> normals, int i, Vector3 fallback)
    {
        var (x, y, z) = t.OfVector(normals[3 * i], normals[3 * i + 1], normals[3 * i + 2]);
        var len = Math.Sqrt(x * x + y * y + z * z);
        if (!(len > 0) || !double.IsFinite(len)) return fallback;
        return new Vector3((float)(x / len), (float)(y / len), (float)(z / len));
    }

    private uint Shared(Writer w, Affine3d t, int point, ReadOnlySpan<double> normals, int nNormals, NormalDistribution d, Vector3 faceNormal, uint color)
    {
        if (_ptVertex[point] >= 0) return (uint)_ptVertex[point];
        Vector3 n = d switch
        {
            NormalDistribution.AtEachPoint when nNormals > point => Normal(t, normals, point, faceNormal),
            NormalDistribution.OnePerFace when nNormals > 0 => Normal(t, normals, 0, faceNormal),
            _ => faceNormal,
        };
        var idx = Emit(w, _pts[point], n, color);
        _ptVertex[point] = (int)idx;
        return idx;
    }

    private static uint Emit(Writer w, Vector3 p, Vector3 n, uint color)
    {
        if (w.Vertices.Count >= int.MaxValue) throw new InvalidOperationException("The scene has too many vertices.");
        var (nx, ny) = OctNormal.Encode(n.X, n.Y, n.Z);
        var idx = (uint)w.Vertices.Count;
        w.Vertices.Add(new BuildingVertex { X = p.X, Y = p.Y, Z = p.Z, Nx = nx, Ny = ny, Rgba = color });
        return idx;
    }

    private void EnsureScratch(int n)
    {
        if (_pts.Length >= n) return;
        var size = Math.Max(n, _pts.Length * 2);
        _pts = new Vector3[size];
        _ptOk = new bool[size];
        _ptVertex = new int[size];
    }

    private void PopFrame()
    {
        var f = _frames[^1];
        _frames.RemoveAt(_frames.Count - 1);
        if (f.StartsDefinition) _recording = null;
    }

    /// <summary>
    /// A skipped instance's children never arrive. So any call other than its own end, while it is
    /// on top, means the source does not report ends for skipped instances: drop it.
    /// </summary>
    private void DropStaleSkipped()
    {
        while (_frames.Count > 0 && _frames[^1].Kind == FrameKind.Skipped)
        {
            _frames.RemoveAt(_frames.Count - 1);
            EndCalledAfterSkip ??= false;
        }
    }

    private void ThrowIfBuilt()
    {
        if (_built) throw new InvalidOperationException("The scene was already built.");
    }
}

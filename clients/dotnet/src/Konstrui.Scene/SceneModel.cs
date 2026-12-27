using System.Numerics;

namespace Konstrui.Scene;

/// <summary>
/// The building, ready to upload: geometry that appears once is in one shared batch in scene
/// coordinates; family geometry that repeats is kept once per family type (a <see cref="SceneDefinition"/>)
/// with one transform per placed copy. Coordinates are metres from <see cref="Origin"/>.
/// </summary>
public sealed class SceneModel
{
    internal SceneModel(SceneOrigin origin, SceneBatch statics, IReadOnlyList<SceneDefinition> definitions, SceneStats stats)
    {
        Origin = origin;
        Static = statics;
        Definitions = definitions;
        Stats = stats;
        Bounds = ComputeBounds();
    }

    /// <summary>The point, in metres in the source model's coordinates, that scene coordinate (0, 0, 0) stands for.</summary>
    public SceneOrigin Origin { get; }

    /// <summary>Geometry drawn once.</summary>
    public SceneBatch Static { get; }

    /// <summary>Repeated family geometry, each with its placed copies.</summary>
    public IReadOnlyList<SceneDefinition> Definitions { get; }

    public SceneStats Stats { get; }

    /// <summary>Box around everything drawn, scene coordinates (metres from the origin).</summary>
    public SceneBounds Bounds { get; }

    /// <summary>Triangles on screen when everything is drawn (copies counted each time).</summary>
    public long DrawnTriangles => Static.TriangleCount + Definitions.Sum(d => (long)d.Batch.TriangleCount * d.Instances.Length);

    /// <summary>Bytes the model takes on the graphics card: vertices, indices and copy transforms.</summary>
    public long GpuBytes =>
        Static.GpuBytes + InstanceTransform.SizeInBytes /* the identity copy the static batch draws with */ +
        Definitions.Sum(d => d.Batch.GpuBytes + (long)d.Instances.Length * InstanceTransform.SizeInBytes);

    public static SceneModel Empty(SceneOrigin origin) =>
        new(origin, SceneBatch.Empty, Array.Empty<SceneDefinition>(), new SceneStats());

    private SceneBounds ComputeBounds()
    {
        var b = SceneBounds.Empty;
        foreach (var v in Static.Vertices) b = b.With(v.Position);
        foreach (var d in Definitions)
        {
            if (d.Instances.Length == 0 || d.Batch.Vertices.Length == 0) continue;
            var local = SceneBounds.Empty;
            foreach (var v in d.Batch.Vertices) local = local.With(v.Position);
            // Transform the 8 corners of the local box: exact for the box, cheap for many copies.
            foreach (var t in d.Instances)
                foreach (var c in local.Corners()) b = b.With(t.Transform.OfPoint(c));
        }
        return b;
    }
}

/// <summary>Scene origin in metres, in the source model's coordinates.</summary>
public readonly record struct SceneOrigin(double X, double Y, double Z)
{
    public static SceneOrigin Zero => new(0, 0, 0);

    /// <summary>A point in source metres, as scene coordinates.</summary>
    public Vector3 ToScene(double x, double y, double z) => new((float)(x - X), (float)(y - Y), (float)(z - Z));
}

/// <summary>Vertices with two index lists: solid triangles and see-through ones (drawn after, blended).</summary>
public sealed class SceneBatch
{
    public SceneBatch(BuildingVertex[] vertices, uint[] opaque, uint[] transparent, ElementSpan[] elements)
    {
        Vertices = vertices;
        Opaque = opaque;
        Transparent = transparent;
        Elements = elements;
    }

    public static SceneBatch Empty { get; } = new(Array.Empty<BuildingVertex>(), Array.Empty<uint>(), Array.Empty<uint>(), Array.Empty<ElementSpan>());

    public BuildingVertex[] Vertices { get; }
    public uint[] Opaque { get; }
    public uint[] Transparent { get; }

    /// <summary>Which Revit element each run of triangles came from (for picking and highlighting later).</summary>
    public ElementSpan[] Elements { get; }

    public int TriangleCount => (Opaque.Length + Transparent.Length) / 3;
    public long GpuBytes => (long)Vertices.Length * BuildingVertex.SizeInBytes + 4L * (Opaque.Length + Transparent.Length);
}

/// <summary>A run of triangles in one of a batch's index lists that belongs to one Revit element.</summary>
public readonly record struct ElementSpan(long ElementId, bool Transparent, int FirstIndex, int IndexCount);

/// <summary>Repeated family geometry, stored once, and where each copy sits.</summary>
public sealed class SceneDefinition
{
    public SceneDefinition(string key, SceneBatch batch, SceneInstance[] instances)
    {
        Key = key;
        Batch = batch;
        Instances = instances;
    }

    /// <summary>The exporter's key for the geometry (Revit's symbol geometry id).</summary>
    public string Key { get; }

    /// <summary>The geometry in family coordinates (metres).</summary>
    public SceneBatch Batch { get; }

    public SceneInstance[] Instances { get; }
}

/// <summary>One placed copy of a definition.</summary>
public readonly record struct SceneInstance(long ElementId, InstanceTransform Transform);

/// <summary>Counts from building the scene, for the status line and the tests.</summary>
public sealed class SceneStats
{
    public int Elements { get; internal set; }
    public long TrianglesIn { get; internal set; }
    public long TrianglesKept { get; internal set; }
    /// <summary>Triangles dropped because they had no area or a corner was not a finite number.</summary>
    public long TrianglesDropped { get; internal set; }
    /// <summary>Copies of repeated geometry that Revit was told to skip, because it was already exported.</summary>
    public int InstancesSkipped { get; internal set; }
    /// <summary>Definitions used once, baked into the static batch.</summary>
    public int DefinitionsBaked { get; internal set; }
    /// <summary>True when the model hit <see cref="SceneBuilderOptions.MaxTriangles"/> and the rest was left out.</summary>
    public bool Truncated { get; internal set; }
    public TimeSpan BuildTime { get; internal set; }
}

/// <summary>An axis-aligned box.</summary>
public readonly record struct SceneBounds(Vector3 Min, Vector3 Max)
{
    public static SceneBounds Empty => new(new Vector3(float.MaxValue), new Vector3(float.MinValue));

    public bool IsEmpty => Min.X > Max.X;

    public SceneBounds With(Vector3 p) => new(Vector3.Min(Min, p), Vector3.Max(Max, p));

    public SceneBounds With(SceneBounds o) => o.IsEmpty ? this : IsEmpty ? o : new(Vector3.Min(Min, o.Min), Vector3.Max(Max, o.Max));

    public Vector3 Center => IsEmpty ? Vector3.Zero : (Min + Max) * 0.5f;

    /// <summary>Half the box diagonal; 0 when empty.</summary>
    public float Radius => IsEmpty ? 0 : (Max - Min).Length() * 0.5f;

    public IEnumerable<Vector3> Corners()
    {
        for (var i = 0; i < 8; i++)
            yield return new Vector3((i & 1) == 0 ? Min.X : Max.X, (i & 2) == 0 ? Min.Y : Max.Y, (i & 4) == 0 ? Min.Z : Max.Z);
    }
}

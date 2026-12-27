using System.Diagnostics;
using Konstrui.Display;
using Konstrui.Display.Gpu;

namespace Konstrui.Revit.DisplayBench;

/// <summary>
/// What the display draws: a mesh, an optional movement field (a deflected shape or a mode shape),
/// colours per node, and how the frames are sent to the graphics card. A scene never changes once
/// made; showing something else means making a new scene.
/// </summary>
internal sealed class Scene
{
    /// <summary>Revit's internal length unit is the foot; Konstrui models are in metres.</summary>
    public const float FeetPerMetre = 1f / 0.3048f;

    private static int _nextVersion;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public Scene(DisplayMesh mesh, NodalField? shape, float scale, bool animate, FillMode mode, string title, int preuploadFrames = 24,
        long preuploadBudgetBytes = 768L << 20)
    {
        Mesh = mesh;
        Shape = shape;
        Scale = shape == null ? 0 : scale;
        Animate = animate && shape != null;
        Mode = mode;
        Title = title;
        PreuploadFrames = preuploadFrames;
        PreuploadBudgetBytes = preuploadBudgetBytes;
        Version = Interlocked.Increment(ref _nextVersion);

        // Colour every node by how far the shape moves it, in 12 bands from zero to the largest movement.
        Map = new ColorMap(0, shape?.MaxMagnitude() ?? 1, 12);
        Bands = new byte[mesh.NodeCount];
        if (shape != null)
        {
            var v = shape.Values;
            for (var i = 0; i < mesh.NodeCount; i++)
                Bands[i] = (byte)Map.BandOf(MathF.Sqrt(v[3 * i] * v[3 * i] + v[3 * i + 1] * v[3 * i + 1] + v[3 * i + 2] * v[3 * i + 2]));
        }
        else
        {
            Array.Fill(Bands, (byte)(Map.Bands / 2));
        }
        _bounds = FindBounds();
    }

    private readonly (float, float, float, float, float, float) _bounds;

    public DisplayMesh Mesh { get; }
    public NodalField? Shape { get; }

    /// <summary>Metres of drawn movement per unit of the shape at full swing.</summary>
    public float Scale { get; }
    public bool Animate { get; }
    public FillMode Mode { get; }
    public string Title { get; }
    public int PreuploadFrames { get; }

    /// <summary>Most memory the pre-made frames may take together.</summary>
    public long PreuploadBudgetBytes { get; }
    public int Version { get; }
    public ColorMap Map { get; }

    /// <summary>Colour band of each node.</summary>
    public byte[] Bands { get; }

    public ModeAnimation Animation { get; } = new(2.0);

    /// <summary>Seconds since the scene was made: the animation clock.</summary>
    public double Elapsed => _clock.Elapsed.TotalSeconds;

    /// <summary>How far along the shape to draw now, from −1 to 1 (1 when not animating).</summary>
    public float Factor() => Animate ? Animation.Factor(Elapsed) : 1f;

    /// <summary>Lean modes treat a part as moving whole when its nodes move alike to this share of the largest movement.</summary>
    public const float RigidTolerance = 1e-3f;

    private CompactLayout? _compact;

    /// <summary>
    /// The compact layout of this scene, worked out on first use and kept, so buffers that Revit
    /// drops (when the graphics state changes) are rebuilt without working it out again.
    /// </summary>
    public CompactLayout Compact()
    {
        if (_compact != null) return _compact;
        var field = Shape?.Values ?? Array.Empty<float>();
        var tol = Shape == null ? 0 : RigidTolerance * Shape.MaxMagnitude();
        return _compact = CompactLayout.Build(Mesh, Bands, Map.Bands, field, tol);
    }

    /// <summary>Line colour for edges and members.</summary>
    public static readonly Rgb LineColor = new(40, 40, 40);

    /// <summary>
    /// Bounds in feet, including the largest movement in any direction. Found once: Revit asks on
    /// every draw, and looking at every node each time is slow on meshes with millions of them.
    /// </summary>
    public (float MinX, float MinY, float MinZ, float MaxX, float MaxY, float MaxZ) BoundsFeet() => _bounds;

    private (float, float, float, float, float, float) FindBounds()
    {
        var b = Mesh.Bounds();
        var pad = Shape == null ? 0 : Scale * Shape.MaxMagnitude();
        var f = FeetPerMetre;
        return ((b.MinX - pad) * f, (b.MinY - pad) * f, (b.MinZ - pad) * f, (b.MaxX + pad) * f, (b.MaxY + pad) * f, (b.MaxZ + pad) * f);
    }
}

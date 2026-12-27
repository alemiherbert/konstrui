using Konstrui.Display;

namespace Konstrui.Scene;

/// <summary>
/// Builds an analysis line model (members and panel outlines) from loose line segments, as Revit's
/// analytical model gives them: ends closer than <see cref="Tolerance"/> become one node, curves
/// come in as several segments, zero-length segments are dropped.
/// </summary>
public sealed class LineModelBuilder
{
    private readonly DisplayMeshBuilder _mesh = new();
    private readonly Dictionary<(long, long, long), List<(int Id, double X, double Y, double Z)>> _grid = new();
    private readonly HashSet<long> _segments = new();
    private int _nextNode = 1;
    private int _nextMember = 1;

    public LineModelBuilder(double tolerance = 0.001)
    {
        if (!(tolerance > 0)) throw new ArgumentOutOfRangeException(nameof(tolerance));
        Tolerance = tolerance;
    }

    /// <summary>Metres within which two ends are the same node.</summary>
    public double Tolerance { get; }

    public int NodeCount => _nextNode - 1;
    public int SegmentCount => _nextMember - 1;
    public int Dropped { get; private set; }

    /// <summary>Segments not added because the same two nodes were already joined.</summary>
    public int Duplicates { get; private set; }

    /// <summary>A straight segment between two points, metres. Returns false when dropped.</summary>
    public bool AddSegment(double x1, double y1, double z1, double x2, double y2, double z2)
    {
        if (!double.IsFinite(x1 + y1 + z1 + x2 + y2 + z2)) { Dropped++; return false; }
        double dx = x2 - x1, dy = y2 - y1, dz = z2 - z1;
        if (dx * dx + dy * dy + dz * dz <= Tolerance * Tolerance) { Dropped++; return false; } // shorter than the merge tolerance
        int a = Node(x1, y1, z1), b = Node(x2, y2, z2);
        if (a == b) { Dropped++; return false; }
        if (!_segments.Add(a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a)) { Duplicates++; return false; } // e.g. an edge two panels share
        _mesh.AddMember(_nextMember++, a, b);
        return true;
    }

    /// <summary>A polyline through <paramref name="xyz"/> (3 numbers per point), as tessellated curves give.</summary>
    public void AddPolyline(ReadOnlySpan<double> xyz)
    {
        for (var i = 3; i + 2 < xyz.Length; i += 3)
            AddSegment(xyz[i - 3], xyz[i - 2], xyz[i - 1], xyz[i], xyz[i + 1], xyz[i + 2]);
    }

    public DisplayMesh Build() => _mesh.Build();

    private int Node(double x, double y, double z)
    {
        var cell = (Cell(x), Cell(y), Cell(z));
        // Look in the 27 neighbouring cells: a point near a cell edge can match one in the next cell.
        for (var dx = -1; dx <= 1; dx++)
            for (var dy = -1; dy <= 1; dy++)
                for (var dz = -1; dz <= 1; dz++)
                    if (_grid.TryGetValue((cell.Item1 + dx, cell.Item2 + dy, cell.Item3 + dz), out var list))
                        foreach (var p in list)
                        {
                            double ex = p.X - x, ey = p.Y - y, ez = p.Z - z;
                            if (ex * ex + ey * ey + ez * ez <= Tolerance * Tolerance) return p.Id;
                        }
        var id = _nextNode++;
        _mesh.AddNode(id, x, y, z);
        if (!_grid.TryGetValue(cell, out var l)) _grid[cell] = l = new List<(int, double, double, double)>(1);
        l.Add((id, x, y, z));
        return id;
    }

    private long Cell(double v) => (long)Math.Floor(v / Tolerance);
}

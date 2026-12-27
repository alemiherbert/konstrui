using System.Text;
using System.Text.Json;

namespace Konstrui.Display;

/// <summary>
/// A generated slab-and-column building for tests and the Revit speed test: square bays, storeys
/// of equal height, every slab meshed into square 4-node quads, columns at the bay corners, fixed
/// at the base. The same model can be drawn (<see cref="Mesh"/>) and analysed (<see cref="EngineModelJson"/>).
/// </summary>
public sealed class SyntheticBuilding
{
    public SyntheticBuilding(int baysX, int baysY, int storeys, int divisionsPerBay, double bay = 6.0, double storeyHeight = 3.5)
    {
        if (baysX < 1 || baysY < 1 || storeys < 1 || divisionsPerBay < 1) throw new ArgumentOutOfRangeException(nameof(baysX), "All counts must be at least 1.");
        BaysX = baysX; BaysY = baysY; Storeys = storeys; Divisions = divisionsPerBay; Bay = bay; StoreyHeight = storeyHeight;
        Mesh = BuildMesh();
    }

    public int BaysX { get; }
    public int BaysY { get; }
    public int Storeys { get; }
    public int Divisions { get; }
    public double Bay { get; }
    public double StoreyHeight { get; }
    public double Height => Storeys * StoreyHeight;

    public DisplayMesh Mesh { get; }

    private int Gx => BaysX * Divisions + 1;
    private int Gy => BaysY * Divisions + 1;

    private int NodeId(int i, int j, int k) => k * Gx * Gy + j * Gx + i + 1;

    private bool HasNode(int i, int j, int k) => k > 0 || (i % Divisions == 0 && j % Divisions == 0);

    private IEnumerable<(int Id, int A, int B, int C, int D)> Quads()
    {
        var q = 1;
        for (var k = 1; k <= Storeys; k++)
            for (var j = 0; j < Gy - 1; j++)
                for (var i = 0; i < Gx - 1; i++)
                    yield return (q++, NodeId(i, j, k), NodeId(i + 1, j, k), NodeId(i + 1, j + 1, k), NodeId(i, j + 1, k));
    }

    private IEnumerable<(int Id, int I, int J)> Columns()
    {
        var e = 1;
        for (var k = 1; k <= Storeys; k++)
            for (var j = 0; j < Gy; j += Divisions)
                for (var i = 0; i < Gx; i += Divisions)
                    yield return (e++, NodeId(i, j, k - 1), NodeId(i, j, k));
    }

    private IEnumerable<(int Id, double X, double Y, double Z)> Nodes()
    {
        var d = Bay / Divisions;
        for (var k = 0; k <= Storeys; k++)
            for (var j = 0; j < Gy; j++)
                for (var i = 0; i < Gx; i++)
                    if (HasNode(i, j, k)) yield return (NodeId(i, j, k), i * d, j * d, k * StoreyHeight);
    }

    private DisplayMesh BuildMesh()
    {
        var b = new DisplayMeshBuilder();
        foreach (var n in Nodes()) b.AddNode(n.Id, n.X, n.Y, n.Z);
        foreach (var c in Columns()) b.AddMember(c.Id, c.I, c.J);
        foreach (var q in Quads()) b.AddQuad(q.Id, q.A, q.B, q.C, q.D);
        return b.Build();
    }

    /// <summary>
    /// A first-sway-mode-like movement for animation without running the engine: every node moves
    /// in x by sin(πz / 2H), so the top moves 1 m and the base stays put.
    /// </summary>
    public NodalField SwayShape()
    {
        var p = Mesh.Positions;
        var v = new float[p.Length];
        for (var i = 0; i < p.Length; i += 3) v[i] = (float)Math.Sin(Math.PI * p[i + 2] / (2 * Height));
        return new NodalField(v);
    }

    /// <summary>
    /// The sway of <see cref="SwayShape"/> plus every slab sagging between its columns (up to 0.2 m
    /// at mid-bay), so no floor moves as a rigid plate: the hard case for the display, where every
    /// vertex changes every frame.
    /// </summary>
    public NodalField SwayAndSagShape()
    {
        var p = Mesh.Positions;
        var v = SwayShape().Values.ToArray();
        for (var i = 0; i < p.Length; i += 3)
        {
            if (p[i + 2] <= 0) continue; // the base does not sag
            var sx = Math.Sin(Math.PI * (p[i] % Bay) / Bay);
            var sy = Math.Sin(Math.PI * (p[i + 1] % Bay) / Bay);
            v[i + 2] = (float)(-0.2 * Math.Abs(sx * sy));
        }
        return new NodalField(v);
    }

    /// <summary>
    /// The model in the engine's JSON form: concrete (E 30,000 MPa, ν 0.2), 200 mm slabs, 400 mm
    /// square columns, a 5 kN/m² pressure on every slab quad when <paramref name="withSlabLoad"/>.
    /// </summary>
    public string EngineModelJson(bool withSlabLoad = true)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteStartObject("nodes");
            foreach (var n in Nodes())
            {
                w.WriteStartObject(n.Id.ToString());
                w.WriteNumber("id", n.Id); w.WriteNumber("x", n.X); w.WriteNumber("y", n.Y); w.WriteNumber("z", n.Z);
                w.WriteEndObject();
            }
            w.WriteEndObject();
            w.WriteStartObject("materials");
            w.WriteStartObject("1"); w.WriteNumber("id", 1); w.WriteNumber("e", 30_000.0); w.WriteNumber("nu", 0.2); w.WriteEndObject();
            w.WriteEndObject();
            w.WriteStartObject("sections");
            w.WriteStartObject("1"); w.WriteNumber("id", 1); w.WriteNumber("a", 0.16); w.WriteNumber("iy", 0.0021333);
            w.WriteNumber("iz", 0.0021333); w.WriteNumber("j", 0.0036); w.WriteEndObject();
            w.WriteEndObject();
            w.WriteStartObject("elements");
            foreach (var c in Columns())
            {
                w.WriteStartObject(c.Id.ToString());
                w.WriteNumber("id", c.Id); w.WriteString("type", "frame"); w.WriteNumber("nodeI", c.I); w.WriteNumber("nodeJ", c.J);
                w.WriteNumber("materialId", 1); w.WriteNumber("sectionId", 1);
                w.WriteEndObject();
            }
            w.WriteEndObject();
            w.WriteStartObject("supports");
            var s = 1;
            for (var j = 0; j < Gy; j += Divisions)
                for (var i = 0; i < Gx; i += Divisions)
                {
                    w.WriteStartObject(s.ToString());
                    w.WriteNumber("nodeId", NodeId(i, j, 0));
                    foreach (var dof in new[] { "rx", "ry", "rz", "rrx", "rry", "rrz" }) w.WriteBoolean(dof, true);
                    w.WriteEndObject();
                    s++;
                }
            w.WriteEndObject();
            w.WriteStartArray("loads");
            if (withSlabLoad)
                foreach (var q in Quads())
                {
                    w.WriteStartObject(); w.WriteString("type", "quadPressure");
                    w.WriteStartObject("data"); w.WriteNumber("elementId", q.Id); w.WriteNumber("pressure", -5.0); w.WriteEndObject();
                    w.WriteEndObject();
                }
            w.WriteEndArray();
            w.WriteStartObject("quads");
            foreach (var q in Quads())
            {
                w.WriteStartObject(q.Id.ToString());
                w.WriteNumber("id", q.Id);
                w.WriteStartArray("nodes"); w.WriteNumberValue(q.A); w.WriteNumberValue(q.B); w.WriteNumberValue(q.C); w.WriteNumberValue(q.D); w.WriteEndArray();
                w.WriteNumber("materialId", 1); w.WriteNumber("thickness", 0.2);
                w.WriteEndObject();
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>
    /// A 4 × 4-bay building with about <paramref name="triangles"/> shell triangles: picks the
    /// slab division and storey count (1 to 80 storeys) that come closest.
    /// </summary>
    public static SyntheticBuilding WithAboutTriangles(int triangles)
    {
        if (triangles < 1) throw new ArgumentOutOfRangeException(nameof(triangles));
        (int D, int S, long Err) best = (1, 1, long.MaxValue);
        for (var d = 1; d <= 60; d++)
        {
            long perStorey = 2L * (4 * d) * (4 * d);
            var s = (int)Math.Clamp(Math.Round((double)triangles / perStorey), 1, 80);
            var err = Math.Abs(perStorey * s - triangles);
            // Prefer realistic buildings: at least 3 storeys when the size allows.
            if (s < 3 && perStorey * 3 <= triangles * 1.5) continue;
            if (err < best.Err) best = (d, s, err);
        }
        return new SyntheticBuilding(4, 4, best.S, best.D);
    }
}

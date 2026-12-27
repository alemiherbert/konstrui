using System.Text.Json;

namespace Konstrui.Display.Tests;

public class MeshTests
{
    private static DisplayMeshBuilder Square(double z = 0)
    {
        var b = new DisplayMeshBuilder();
        b.AddNode(1, 0, 0, z).AddNode(2, 1, 0, z).AddNode(3, 1, 1, z).AddNode(4, 0, 1, z);
        return b;
    }

    [Fact]
    public void Quad_becomes_two_triangles_and_four_edges()
    {
        var m = Square().AddQuad(7, 1, 2, 3, 4).Build();
        Assert.Equal(2, m.TriangleCount);
        Assert.Equal(4, m.EdgeCount);
        Assert.All(m.TriangleElement, k => Assert.Equal((ShellFamily.Quad, 7), DisplayMesh.FromElementKey(k)));
    }

    [Fact]
    public void Quad_splits_along_the_shorter_diagonal()
    {
        // Diagonal 2-4 is shorter than 1-3 here, so both triangles must hold nodes 2 and 4.
        var b = new DisplayMeshBuilder();
        b.AddNode(1, 0, 0, 0).AddNode(2, 2, 0, 0).AddNode(3, 3, 1, 0).AddNode(4, 1, 1, 0);
        var m = b.AddQuad(1, 1, 2, 3, 4).Build();
        for (var t = 0; t < 2; t++)
        {
            var tri = m.Triangles.Skip(3 * t).Take(3).ToArray();
            Assert.Contains(m.IndexOf(2), tri);
            Assert.Contains(m.IndexOf(4), tri);
        }
    }

    [Fact]
    public void Triangles_keep_the_quad_winding()
    {
        var m = Square().AddQuad(1, 1, 2, 3, 4).Build();
        var n = new float[m.Positions.Length];
        Normals.Compute(m.Positions, m.Triangles, n);
        for (var i = 0; i < m.NodeCount; i++) Assert.Equal(1f, n[3 * i + 2], 5); // counter-clockwise in plan = +z
    }

    [Fact]
    public void Shared_edges_are_listed_once()
    {
        var b = Square();
        b.AddNode(5, 2, 0, 0).AddNode(6, 2, 1, 0);
        var m = b.AddQuad(1, 1, 2, 3, 4).AddQuad(2, 2, 5, 6, 3).Build();
        Assert.Equal(7, m.EdgeCount);
        var set = new HashSet<(int, int)>();
        for (var e = 0; e < m.Edges.Length; e += 2)
        {
            Assert.True(m.Edges[e] < m.Edges[e + 1]);
            Assert.True(set.Add((m.Edges[e], m.Edges[e + 1])));
        }
    }

    [Fact]
    public void Quad9_becomes_eight_triangles_and_eight_boundary_edges()
    {
        var b = new DisplayMeshBuilder();
        double[,] xy = { { 0, 0 }, { 2, 0 }, { 2, 2 }, { 0, 2 }, { 1, 0 }, { 2, 1 }, { 1, 2 }, { 0, 1 }, { 1, 1 } };
        for (var i = 0; i < 9; i++) b.AddNode(i + 1, xy[i, 0], xy[i, 1], 0);
        var m = b.AddQuad9(3, new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }).Build();
        Assert.Equal(8, m.TriangleCount);
        Assert.Equal(8, m.EdgeCount);
        var n = new float[m.Positions.Length];
        Normals.Compute(m.Positions, m.Triangles, n);
        for (var i = 0; i < 9; i++) Assert.Equal(1f, n[3 * i + 2], 5);
        // The sub-triangles cover the 2 x 2 square exactly.
        Assert.Equal(4.0, Area(m), 5);
    }

    [Fact]
    public void Plates_and_members_are_kept()
    {
        var b = Square();
        var m = b.AddPlate(1, 1, 2, 3).AddMember(5, 1, 4).Build();
        Assert.Equal(1, m.TriangleCount);
        Assert.Equal(3, m.EdgeCount);
        Assert.Equal(new[] { m.IndexOf(1), m.IndexOf(4) }, m.Members);
        Assert.Equal((ShellFamily.Plate, 1), DisplayMesh.FromElementKey(m.TriangleElement[0]));
    }

    [Fact]
    public void Bad_input_is_refused()
    {
        Assert.Throws<ArgumentException>(() => Square().AddNode(1, 5, 5, 5));
        var ex = Assert.Throws<ArgumentException>(() => Square().AddQuad(9, 1, 2, 3, 99));
        Assert.Contains("99", ex.Message);
        Assert.Throws<ArgumentException>(() => Square().AddQuad9(1, new[] { 1, 2, 3, 4 }));
    }

    [Fact]
    public void Element_key_round_trips()
    {
        foreach (var f in Enum.GetValues<ShellFamily>())
            foreach (var id in new[] { 1, 2, 1000, 0x0FFFFFFF })
                Assert.Equal((f, id), DisplayMesh.FromElementKey(DisplayMesh.ElementKey(f, id)));
    }

    [Fact]
    public void Bounds_and_size()
    {
        var m = new SyntheticBuilding(2, 1, 3, 2).Mesh;
        var bb = m.Bounds();
        Assert.Equal((0f, 0f, 0f, 12f, 6f, 10.5f), bb);
        Assert.Equal(MathF.Sqrt(144 + 36 + 10.5f * 10.5f), m.Size(), 4);
    }

    [Fact]
    public void FromEngineModel_reads_every_shell_family_in_id_order()
    {
        var json = """
        {
          "nodes": {
            "3": {"id":3,"x":1,"y":1,"z":0}, "1": {"id":1,"x":0,"y":0,"z":0},
            "2": {"id":2,"x":1,"y":0,"z":0}, "4": {"id":4,"x":0,"y":1,"z":0},
            "5": {"id":5,"x":0,"y":0,"z":3}
          },
          "elements": {"1": {"id":1,"type":"frame","nodeI":1,"nodeJ":5,"materialId":1,"sectionId":1}},
          "quads": {"1": {"id":1,"nodes":[1,2,3,4],"materialId":1,"thickness":0.2}},
          "curvedShells": {"2": {"id":2,"nodes":[1,2,3,4]}},
          "plates": {"1": {"id":1,"nodes":[1,2,3],"materialId":1,"thickness":0.2}},
          "solidShells": {"1": {"id":1,"nodes":[1,2,3,4,1,2,3,4]}},
          "curvedBeams": [{}, {}]
        }
        """;
        using var doc = JsonDocument.Parse(json);
        var m = DisplayMeshBuilder.FromEngineModel(doc.RootElement);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, m.NodeIds);
        Assert.Equal(5, m.TriangleCount);
        Assert.Equal(1, m.MemberCount);
        Assert.Equal(new[] { "curvedBeams: 2", "solidShells: 1" }, m.NotDrawn);
        Assert.Contains(m.TriangleElement, k => DisplayMesh.FromElementKey(k) == (ShellFamily.CurvedShell, 2));
    }

    [Fact]
    public void FromEngineModel_matches_the_synthetic_mesh()
    {
        var sb = new SyntheticBuilding(2, 3, 2, 3);
        using var doc = JsonDocument.Parse(sb.EngineModelJson());
        var m = DisplayMeshBuilder.FromEngineModel(doc.RootElement);
        Assert.Equal(sb.Mesh.NodeIds, m.NodeIds);
        Assert.Equal(sb.Mesh.Positions, m.Positions);
        Assert.Equal(sb.Mesh.Triangles, m.Triangles);
        Assert.Equal(sb.Mesh.Edges.Length, m.Edges.Length);
        Assert.Equal(sb.Mesh.Members, m.Members);
    }

    internal static double Area(DisplayMesh m)
    {
        double a = 0;
        var p = m.Positions;
        for (var t = 0; t < m.Triangles.Length; t += 3)
        {
            int i = 3 * m.Triangles[t], j = 3 * m.Triangles[t + 1], k = 3 * m.Triangles[t + 2];
            double ux = p[j] - p[i], uy = p[j + 1] - p[i + 1], uz = p[j + 2] - p[i + 2];
            double vx = p[k] - p[i], vy = p[k + 1] - p[i + 1], vz = p[k + 2] - p[i + 2];
            double cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
            a += 0.5 * Math.Sqrt(cx * cx + cy * cy + cz * cz);
        }
        return a;
    }
}

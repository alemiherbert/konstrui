using System.Text.Json;

namespace Konstrui.Display.Tests;

public class FieldTests
{
    private static DisplayMesh Line3()
    {
        var b = new DisplayMeshBuilder();
        b.AddNode(10, 0, 0, 0).AddNode(20, 1, 0, 0).AddNode(30, 2, 0, 0);
        return b.Build();
    }

    [Fact]
    public void A_colour_scale_can_have_colours_of_its_own()
    {
        var map = new ColorMap(0, 3, new Rgb(1, 1, 1), new Rgb(2, 2, 2), new Rgb(3, 3, 3));
        Assert.Equal(3, map.Bands);
        Assert.Equal(new Rgb(1, 1, 1), map.ColorOf(0.5));
        Assert.Equal(new Rgb(3, 3, 3), map.ColorOf(99));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ColorMap(0, 1, new Rgb(1, 1, 1)));
    }

    [Fact]
    public void Faces_can_be_added_without_lines_round_them()
    {
        var mesh = new DisplayMeshBuilder().AddNode(1, 0, 0, 0).AddNode(2, 1, 0, 0).AddNode(3, 1, 1, 0).AddNode(4, 0, 1, 0).AddFace(7, 1, 2, 3, 4).Build();
        Assert.Equal((2, 0), (mesh.TriangleCount, mesh.EdgeCount));
        Assert.All(mesh.TriangleElement, e => Assert.Equal((ShellFamily.Quad, 7), DisplayMesh.FromElementKey(e)));
    }

    [Fact]
    public void Displacements_map_by_node_id_and_missing_nodes_stay_zero()
    {
        var m = Line3();
        using var doc = JsonDocument.Parse("""
            [ {"nodeId":30,"ux":1,"uy":2,"uz":3,"rx":9,"ry":9,"rz":9},
              {"nodeId":10,"ux":-1,"uy":0,"uz":0.5,"rx":0,"ry":0,"rz":0},
              {"nodeId":99,"ux":7,"uy":7,"uz":7,"rx":0,"ry":0,"rz":0} ]
            """);
        var f = NodalField.FromDisplacements(doc.RootElement, m);
        Assert.Equal(new float[] { -1, 0, 0.5f, 0, 0, 0, 1, 2, 3 }, f.Values);
        Assert.Equal(MathF.Sqrt(14), f.MaxMagnitude(), 5);
    }

    [Fact]
    public void Modes_are_read_in_order()
    {
        var m = Line3();
        using var doc = JsonDocument.Parse("""
            {"modes":[
              {"frequency":2.0,"period":0.5,"omega":12.566,"displacements":[{"nodeId":20,"ux":1,"uy":0,"uz":0,"rx":0,"ry":0,"rz":0}]},
              {"frequency":4.0,"period":0.25,"omega":25.13,"displacements":[{"nodeId":30,"ux":0,"uy":1,"uz":0,"rx":0,"ry":0,"rz":0}]}
            ]}
            """);
        var modes = EngineResults.Modes(doc.RootElement, m);
        Assert.Equal(2, modes.Count);
        Assert.Equal((1, 0.5, 2.0), (modes[0].Number, modes[0].Period, modes[0].Frequency));
        Assert.Equal(1f, modes[0].Shape.Values[3]);
        Assert.Equal(1f, modes[1].Shape.Values[7]);
    }

    [Fact]
    public void Field_must_have_three_values_per_node() =>
        Assert.Throws<ArgumentException>(() => new NodalField(new float[4]));

    [Fact]
    public void Deformation_adds_the_scaled_field()
    {
        var basePos = new float[] { 0, 0, 0, 1, 2, 3 };
        var field = new float[] { 1, 0, 0, 0, 0, -1 };
        var dest = new float[6];
        Deformation.Apply(basePos, field, 2.5f, dest);
        Assert.Equal(new float[] { 2.5f, 0, 0, 1, 2, 0.5f }, dest);
        Deformation.Apply(basePos, field, 0f, dest);
        Assert.Equal(basePos, dest);
        Assert.Throws<ArgumentException>(() => Deformation.Apply(basePos, new float[3], 1f, dest));
        Assert.Throws<ArgumentException>(() => Deformation.Apply(basePos, field, 1f, new float[3]));
    }

    [Fact]
    public void Suggested_scale_makes_the_peak_a_fraction_of_the_model_size()
    {
        var sb = new SyntheticBuilding(3, 3, 5, 2);
        var f = sb.SwayShape();
        var s = Deformation.SuggestScale(sb.Mesh, f, 0.05f);
        Assert.Equal(0.05f * sb.Mesh.Size(), s * f.MaxMagnitude(), 3);
        // A zero field cannot be scaled; 1 keeps the shape as it is.
        Assert.Equal(1f, Deformation.SuggestScale(sb.Mesh, new NodalField(new float[sb.Mesh.NodeCount * 3])));
    }

    [Fact]
    public void Sway_shape_is_zero_at_the_base_and_one_at_the_top()
    {
        var sb = new SyntheticBuilding(2, 2, 4, 3);
        var p = sb.Mesh.Positions;
        var v = sb.SwayShape().Values;
        for (var i = 0; i < sb.Mesh.NodeCount; i++)
        {
            if (p[3 * i + 2] == 0) Assert.Equal(0f, v[3 * i], 6);
            if (Math.Abs(p[3 * i + 2] - sb.Height) < 1e-4) Assert.Equal(1f, v[3 * i], 5);
            Assert.Equal(0f, v[3 * i + 1]);
            Assert.Equal(0f, v[3 * i + 2]);
        }
    }

    [Fact]
    public void Mode_animation_runs_one_sine_cycle_per_period()
    {
        var a = new ModeAnimation(2.0);
        Assert.Equal(0f, a.Factor(0), 6);
        Assert.Equal(1f, a.Factor(0.5), 6);
        Assert.Equal(0f, a.Factor(1.0), 5);
        Assert.Equal(-1f, a.Factor(1.5), 6);
        Assert.Equal(a.Factor(0.3), a.Factor(4.3), 5);
        Assert.Equal(0, a.FrameIndex(0, 24));
        Assert.Equal(6, a.FrameIndex(0.5, 24));
        Assert.Equal(23, a.FrameIndex(1.9999, 24));
        Assert.Equal(0, a.FrameIndex(2.0, 24));
        Assert.Equal(1f, ModeAnimation.FrameFactor(6, 24), 6);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ModeAnimation(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ModeAnimation(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => a.FrameIndex(0, 0));
    }

    [Fact]
    public void Frame_index_and_factor_agree()
    {
        var a = new ModeAnimation(1.5);
        const int frames = 30;
        for (var t = 0.0; t < 6; t += 0.01)
        {
            var i = a.FrameIndex(t, frames);
            Assert.InRange(i, 0, frames - 1);
            // The pre-made frame is within one frame step of the exact phase.
            Assert.True(Math.Abs(ModeAnimation.FrameFactor(i, frames) - a.Factor(t)) <= 2 * Math.PI / frames + 1e-5);
        }
    }

    [Fact]
    public void Normals_point_out_of_a_closed_box()
    {
        var b = new DisplayMeshBuilder();
        var id = 1;
        for (var z = 0; z <= 1; z++) for (var y = 0; y <= 1; y++) for (var x = 0; x <= 1; x++) b.AddNode(id++, x, y, z);
        // Nodes: 1(000) 2(100) 3(010) 4(110) 5(001) 6(101) 7(011) 8(111); faces wound outward.
        b.AddQuad(1, 1, 3, 4, 2).AddQuad(2, 5, 6, 8, 7).AddQuad(3, 1, 2, 6, 5)
         .AddQuad(4, 3, 7, 8, 4).AddQuad(5, 1, 5, 7, 3).AddQuad(6, 2, 4, 8, 6);
        var m = b.Build();
        var n = new float[m.Positions.Length];
        Normals.Compute(m.Positions, m.Triangles, n);
        for (var i = 0; i < m.NodeCount; i++)
        {
            float cx = m.Positions[3 * i] - 0.5f, cy = m.Positions[3 * i + 1] - 0.5f, cz = m.Positions[3 * i + 2] - 0.5f;
            Assert.True(n[3 * i] * cx + n[3 * i + 1] * cy + n[3 * i + 2] * cz > 0);
            Assert.Equal(1f, MathF.Sqrt(n[3 * i] * n[3 * i] + n[3 * i + 1] * n[3 * i + 1] + n[3 * i + 2] * n[3 * i + 2]), 5);
        }
    }

    [Fact]
    public void Normals_of_unused_nodes_are_zero()
    {
        var p = new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0, 5, 5, 5 };
        var n = Enumerable.Repeat(9f, 12).ToArray();
        Normals.Compute(p, new[] { 0, 1, 2 }, n);
        Assert.Equal(new float[] { 0, 0, 0 }, n[9..12]);
        Assert.Throws<ArgumentException>(() => Normals.Compute(p, new[] { 0, 1, 2 }, new float[6]));
    }

    [Fact]
    public void Color_map_bands_and_ends()
    {
        var c = new ColorMap(-10, 10, 10);
        Assert.Equal(new Rgb(0, 0, 255), c.BandColor(0));
        Assert.Equal(new Rgb(255, 0, 0), c.BandColor(9));
        Assert.Equal(0, c.BandOf(-10));
        Assert.Equal(0, c.BandOf(-1e9));
        Assert.Equal(9, c.BandOf(10));
        Assert.Equal(9, c.BandOf(1e9));
        Assert.Equal(5, c.BandOf(0));
        Assert.Equal(4, c.BandOf(-0.001));
        Assert.Equal(0, c.BandOf(double.NaN));
        var e = c.BandEdges();
        Assert.Equal(11, e.Length);
        Assert.Equal(-10, e[0]);
        Assert.Equal(10, e[10]);
        // Each value falls in the band whose edges hold it.
        for (var v = -10.0; v < 10; v += 0.37)
        {
            var band = c.BandOf(v);
            Assert.InRange(v, e[band] - 1e-9, e[band + 1] + 1e-9);
        }
    }

    [Fact]
    public void Color_map_handles_reversed_and_flat_ranges()
    {
        var r = new ColorMap(5, -5, 4);
        Assert.Equal((-5.0, 5.0), (r.Min, r.Max));
        var flat = new ColorMap(3, 3, 8);
        Assert.Equal(4, flat.BandOf(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ColorMap(0, 1, 1));
        Assert.Throws<ArgumentException>(() => new ColorMap(0, double.PositiveInfinity));
    }

    [Fact]
    public void Color_ramp_changes_smoothly()
    {
        var c = new ColorMap(0, 1, 64);
        for (var i = 1; i < 64; i++)
        {
            Rgb a = c.BandColor(i - 1), b = c.BandColor(i);
            Assert.True(Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) <= 40);
        }
    }

    [Fact]
    public void Nodal_averaging_takes_the_mean_of_corner_values()
    {
        var m = Line3();
        var avg = NodalAveraging.Average(m, new[] { 10, 20, 20, 10 }, new[] { 1.0, 2.0, 4.0, double.NaN });
        Assert.Equal(1.0, avg[0]);
        Assert.Equal(3.0, avg[1]);
        Assert.True(double.IsNaN(avg[2]));
        Assert.Throws<ArgumentException>(() => NodalAveraging.Average(m, new[] { 99 }, new[] { 1.0 }));
        Assert.Throws<ArgumentException>(() => NodalAveraging.Average(m, new[] { 10 }, Array.Empty<double>()));
    }
}

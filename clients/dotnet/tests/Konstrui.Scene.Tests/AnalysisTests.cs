using System.Numerics;
using Konstrui.Display;
using Konstrui.Scene;

namespace Konstrui.Scene.Tests;

public class AnalysisTests
{
    [Fact]
    public void Values_colour_the_model_and_do_not_move_it()
    {
        var mesh = new DisplayMeshBuilder().AddNode(1, 0, 0, 0).AddNode(2, 5, 0, 0).AddMember(1, 1, 2).Build();
        var layer = AnalysisLayer.Build(mesh, SceneOrigin.Zero, new[] { new ShapeSetInput("Use", ShapeKind.Values, new[] { new NodalField(new[] { 0.4f, 0, 0, 1.2f, 0, 0 }) }) });
        var player = new ResultPlayer(layer, 0);
        Assert.False(player.IsAnimated);
        Assert.Equal(1.2f, layer.Sets[0].MaxMagnitude);
        var c = new FrameConstants();
        c.SetShape(player.At(0.7));
        for (uint i = 0; i < 2; i++) Assert.Equal(layer.Vertices[i].Position, ShaderMirror.Position(layer, i, c)); // stays where it is
        Assert.Equal(1.2f, ShaderMirror.Movement(layer, 1, c).Length()); // what the shader colours by
    }

    private static NodalField Field(int n, Func<int, Vector3> f)
    {
        var v = new float[3 * n];
        for (var i = 0; i < n; i++) { var x = f(i); v[3 * i] = x.X; v[3 * i + 1] = x.Y; v[3 * i + 2] = x.Z; }
        return new NodalField(v);
    }

    [Fact]
    public void Packs_vertices_lines_and_shapes_in_order()
    {
        var b = new SyntheticBuilding(2, 1, 2, 2);
        var m = b.Mesh;
        var sway = b.SwayShape();
        var sag = b.SwayAndSagShape();
        var layer = AnalysisLayer.Build(m, new SceneOrigin(1, 2, 3), new[]
        {
            new ShapeSetInput("Deflection", ShapeKind.Static, new[] { sag }),
            new ShapeSetInput("Modes", ShapeKind.Mode, new[] { sway, sag }),
        });
        Assert.Equal(m.NodeCount, layer.NodeCount);
        Assert.Equal(m.Triangles.Length, layer.Triangles.Length);
        Assert.Equal(m.Edges.Length + m.Members.Length, layer.Lines.Length);
        Assert.Equal(3, layer.ShapeCount);
        Assert.Equal(0, layer.Sets[0].FirstShape);
        Assert.Equal(1, layer.Sets[1].FirstShape);
        Assert.Equal(2, layer.Sets[1].ShapeCount);
        // Vertex i is node i, moved by the origin.
        for (var i = 0; i < m.NodeCount; i += 7)
        {
            Assert.Equal((uint)i, layer.Vertices[i].Node);
            Assert.Equal(m.Positions[3 * i] - 1, layer.Vertices[i].X, 5);
            Assert.Equal(m.Positions[3 * i + 2] - 3, layer.Vertices[i].Z, 5);
        }
        // Shape 2 (second mode) starts at ShapeOffset(2) and is the sag field.
        var off = layer.ShapeOffset(2);
        Assert.Equal(sag.Values, layer.Shapes.AsSpan((int)off, 3 * m.NodeCount).ToArray());
        Assert.Equal(sag.MaxMagnitude(), layer.Sets[0].MaxMagnitude);
        Assert.True(layer.Sets[0].SuggestedScale > 0);
    }

    [Fact]
    public void Shader_mirror_matches_the_display_library_deformation()
    {
        var b = new SyntheticBuilding(3, 2, 4, 3);
        var m = b.Mesh;
        var sag = b.SwayAndSagShape();
        var layer = AnalysisLayer.Build(m, SceneOrigin.Zero, new[] { new ShapeSetInput("s", ShapeKind.Static, new[] { sag }) });
        var player = new ResultPlayer(layer, 0) { Scale = 37.5f };
        var c = new FrameConstants();
        c.SetShape(player.At(0));
        var expected = new float[m.Positions.Length];
        Deformation.Apply(m.Positions, sag.Values, 37.5f, expected);
        for (uint i = 0; i < layer.NodeCount; i++)
        {
            var p = ShaderMirror.Position(layer, i, c);
            Assert.Equal(expected[3 * i], p.X, 4);
            Assert.Equal(expected[3 * i + 1], p.Y, 4);
            Assert.Equal(expected[3 * i + 2], p.Z, 4);
        }
    }

    [Fact]
    public void Time_history_blends_between_neighbouring_frames()
    {
        var m = new DisplayMeshBuilder().AddNode(1, 0, 0, 0).AddNode(2, 1, 0, 0).AddMember(1, 1, 2).Build();
        var frames = Enumerable.Range(0, 11).Select(k => Field(2, i => new Vector3(k, 0, i))).ToArray();
        var layer = AnalysisLayer.Build(m, SceneOrigin.Zero, new[] { new ShapeSetInput("th", ShapeKind.TimeHistory, frames, TimeStep: 0.1) });
        var player = new ResultPlayer(layer, 0) { Scale = 1 };
        var c = new FrameConstants();
        c.SetShape(player.At(0.35)); // between frame 3 and 4, halfway
        var mv = ShaderMirror.Movement(layer, 0, c);
        Assert.Equal(3.5f, mv.X, 4);
        // Loops: after the last frame (1.0 s) it starts again.
        c.SetShape(player.At(1.05));
        Assert.Equal(0.5f, ShaderMirror.Movement(layer, 0, c).X, 3);
        c.SetShape(player.At(-0.05));
        Assert.Equal(9.5f, ShaderMirror.Movement(layer, 0, c).X, 3);
    }

    [Fact]
    public void Time_history_is_thinned_to_fit_and_keeps_the_last_frame()
    {
        var m = new DisplayMeshBuilder().AddNode(1, 0, 0, 0).AddNode(2, 1, 0, 0).AddMember(1, 1, 2).Build();
        var frames = Enumerable.Range(0, 101).Select(k => Field(2, _ => new Vector3(k, 0, 0))).ToArray();
        // Room for 40 frames of 2 nodes (24 B each), plus one static shape.
        var budget = 41L * 24;
        var layer = AnalysisLayer.Build(m, SceneOrigin.Zero, new[]
        {
            new ShapeSetInput("dead", ShapeKind.Static, new[] { frames[5] }),
            new ShapeSetInput("th", ShapeKind.TimeHistory, frames, TimeStep: 0.01),
        }, budget);
        var th = layer.Sets[1];
        Assert.True(th.ShapeCount <= 40);
        Assert.True(th.Stride > 1);
        Assert.Equal(0.01 * th.Stride, th.FrameTime, 10);
        Assert.Single(layer.Notes);
        // Last kept frame is frame 100.
        Assert.Equal(100f, layer.Shapes[layer.ShapeOffset(th.FirstShape + th.ShapeCount - 1)]);
        Assert.Equal(1, layer.Sets[0].ShapeCount); // static never thinned
    }

    [Fact]
    public void Too_little_memory_is_reported_not_hidden()
    {
        var m = new DisplayMeshBuilder().AddNode(1, 0, 0, 0).AddNode(2, 1, 0, 0).AddMember(1, 1, 2).Build();
        var f = Field(2, _ => Vector3.One);
        Assert.Throws<InsufficientGraphicsMemoryException>(() =>
            AnalysisLayer.Build(m, SceneOrigin.Zero, new[] { new ShapeSetInput("m", ShapeKind.Mode, new[] { f, f, f }) }, shapeBudgetBytes: 48));
        Assert.Throws<InsufficientGraphicsMemoryException>(() =>
            AnalysisLayer.Build(m, SceneOrigin.Zero, new[] { new ShapeSetInput("th", ShapeKind.TimeHistory, new[] { f, f, f }) }, shapeBudgetBytes: 24));
    }

    [Fact]
    public void A_field_of_the_wrong_size_is_refused()
    {
        var m = new DisplayMeshBuilder().AddNode(1, 0, 0, 0).AddNode(2, 1, 0, 0).AddMember(1, 1, 2).Build();
        Assert.Throws<ArgumentException>(() =>
            AnalysisLayer.Build(m, SceneOrigin.Zero, new[] { new ShapeSetInput("x", ShapeKind.Static, new[] { new NodalField(new float[9]) }) }));
    }

    [Fact]
    public void Engine_offset_places_the_analytical_model_on_the_building()
    {
        var m = new DisplayMeshBuilder().AddNode(1, 0, 0, 0).AddNode(2, 1, 0, 0).AddMember(1, 1, 2).Build();
        var layer = AnalysisLayer.Build(m, new SceneOrigin(100, 0, 0), engineToSource: (100.5, 2, 3));
        Assert.Equal(new Vector3(0.5f, 2, 3), layer.Vertices[0].Position);
    }

    [Fact]
    public void Mode_animation_swings_both_ways_and_static_holds()
    {
        var b = new SyntheticBuilding(1, 1, 1, 1);
        var layer = AnalysisLayer.Build(b.Mesh, SceneOrigin.Zero, new[]
        {
            new ShapeSetInput("s", ShapeKind.Static, new[] { b.SwayShape() }),
            new ShapeSetInput("m", ShapeKind.Mode, new[] { b.SwayShape() }, Period: 0.8),
        });
        var stat = new ResultPlayer(layer, 0) { Scale = 2 };
        Assert.False(stat.IsAnimated);
        Assert.Equal(2f, stat.At(123.4).Factor);
        stat.AnimateStatic = true;
        Assert.True(stat.IsAnimated);
        Assert.Equal(0f, stat.At(0).Factor, 5);
        Assert.Equal(2f, stat.At(1).Factor, 5);

        var mode = new ResultPlayer(layer, 1) { Scale = 3 };
        Assert.True(mode.IsAnimated);
        Assert.Equal(3f, mode.At(0.5).Factor, 4);
        Assert.Equal(-3f, mode.At(1.5).Factor, 4);
        Assert.Equal(layer.ShapeOffset(1), mode.At(0).OffsetA);
        Assert.Equal(ShapeFrame.None, mode.At(double.NaN));
    }

    [Fact]
    public void Colour_band_rule_matches_the_revit_colour_map_away_from_edges()
    {
        var map = new ColorMap(-2.5, 7.5, 12);
        var rng = new Random(3);
        for (var i = 0; i < 100_000; i++)
        {
            var v = rng.NextDouble() * 20 - 7;
            var t = (v - map.Min) / (map.Max - map.Min) * map.Bands;
            if (Math.Abs(t - Math.Round(t)) < 1e-4) continue; // float and double differ right at an edge
            Assert.Equal(map.BandOf(v), (int)ShaderMirror.BandOf((float)v, (float)map.Min, (float)map.Max, (uint)map.Bands));
        }
        Assert.Equal(0u, ShaderMirror.BandOf(float.NaN, 0, 1, 12));
        Assert.Equal(6u, ShaderMirror.BandOf(5, 1, 1, 12));
        Assert.Equal(11u, ShaderMirror.BandOf(float.PositiveInfinity, 0, 1, 12));
        Assert.Equal(0u, ShaderMirror.BandOf(float.NegativeInfinity, 0, 1, 12));
    }

    [Fact]
    public void Instance_position_matches_the_transform()
    {
        var t = new InstanceTransform { M11 = 0, M12 = -1, M21 = 1, M22 = 0, M33 = 1, M14 = 5, M24 = 6, M34 = 7 };
        var v = new BuildingVertex { X = 1, Y = 0, Z = 0 };
        Assert.Equal(t.OfPoint(v.Position), ShaderMirror.InstancePosition(v, t));
    }
}

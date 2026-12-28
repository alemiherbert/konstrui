using Konstrui.Display;
using Konstrui.Scene;
using static Konstrui.Analysis.Tests.Buildings;

namespace Konstrui.Analysis.Tests;

/// <summary>Analysed members drawn as solid shapes.</summary>
public class DrawingTests
{
    [Fact]
    public void Members_are_drawn_with_their_real_sizes()
    {
        var s = FrameStructure.Build(Buildings.Of(new[] { Column("A", 0, 0, 0, 4), Column("B", 6, 0, 0, 4), Beam("b", new(0, 0, 4), new(6, 0, 4), 1) }));
        var mesh = FrameDrawing.Members(s, out var memberOf);
        Assert.Equal(mesh.NodeCount, memberOf.Length);
        var beam = Enumerable.Range(0, mesh.NodeCount).Where(i => memberOf[i] == 2).ToArray();
        float At(int i, int axis) => mesh.Positions[3 * i + axis];
        Assert.Equal(0.4534, beam.Max(i => At(i, 2)) - beam.Min(i => At(i, 2)), 4); // deep
        Assert.Equal(0.1899, beam.Max(i => At(i, 1)) - beam.Min(i => At(i, 1)), 4); // wide
        var column = Enumerable.Range(0, mesh.NodeCount).Where(i => memberOf[i] == 0).ToArray();
        Assert.Equal(0.2667, column.Max(i => At(i, 1)) - column.Min(i => At(i, 1)), 4); // its web runs along y
        Assert.Equal(0.2588, column.Max(i => At(i, 0)) - column.Min(i => At(i, 0)), 4);
        Assert.True(mesh.TriangleCount > 0);
        Assert.Equal(0, mesh.EdgeCount); // shaded faces, without a line round each
        Assert.Equal(0, mesh.MemberCount);
    }

    [Fact]
    public void A_frame_that_turns_as_a_whole_keeps_its_members_shape()
    {
        // Every corner must move as the solid body does: movement plus turn times distance.
        var s = FrameStructure.Build(FiveStorey());
        Point3 turn = new(0.001, -0.002, 0.0015), shift = new(0.01, 0.02, -0.005);
        var moves = s.Nodes.SelectMany(n => { var m = shift + turn.Cross(n); return new[] { m.X, m.Y, m.Z, turn.X, turn.Y, turn.Z }; }).ToArray();
        var mesh = FrameDrawing.Members(s, out _);
        var field = FrameDrawing.Moves(s, moves);
        Assert.Equal(mesh.NodeCount, field.NodeCount);
        for (var i = 0; i < mesh.NodeCount; i++)
        {
            var want = shift + turn.Cross(new(mesh.Positions[3 * i], mesh.Positions[3 * i + 1], mesh.Positions[3 * i + 2]));
            Assert.True((want - new Point3(field.Values[3 * i], field.Values[3 * i + 1], field.Values[3 * i + 2])).Length < 1e-5, $"corner {i}");
        }
    }

    [Fact]
    public void Colours_step_with_each_tenth_and_turn_red_past_the_limit()
    {
        var c = FrameDrawing.UseColours;
        Rgb Of(double? use) => c.ColorOf(FrameDrawing.Shade(use));
        Assert.NotEqual(Of(0.05), Of(0.15));
        Assert.Equal(Of(0.91), Of(1.0)); // all used up is still within it
        Assert.NotEqual(Of(1.0), Of(1.001));
        Assert.Equal(Of(1.001), Of(7));
        Assert.True(Of(1.2) is { R: > 180, G: < 80, B: < 80 });
        var grey = Of(null);
        Assert.True(grey.R == grey.G && grey.G == grey.B);
        Assert.NotEqual(grey, Of(0));
    }

    [EngineFact]
    public async Task Results_are_drawn_one_by_one_with_how_hard_members_work_first()
    {
        var input = FiveStorey() with { Cases = UsualLoadsTests.Template };
        input = UsualLoadsTests.With(input, UsualLoads.For(FrameStructure.Build(input), new()));
        var r = await FrameAnalysis.RunAsync(input, TestEngine.Path!);
        var d = FrameDrawing.Of(r);
        Assert.Equal(d.Sets.Count, d.Names.Count);
        Assert.Equal(ShapeKind.Values, d.Sets[0].Kind);
        Assert.Contains(d.Names, n => n.Contains("LL1"));
        Assert.Contains(d.Names, n => n.Contains("1.00 s"));
        Assert.All(d.Sets, x => Assert.Equal(d.Mesh.NodeCount, x.Frames.Single().NodeCount));
        var layer = AnalysisLayer.Build(d.Mesh, SceneOrigin.Zero, d.Sets); // as the window does
        Assert.Equal(d.Sets.Count, layer.Sets.Count);
        FrameDrawing.Members(r.Structure, out var memberOf);
        var hardest = r.Hardest!;
        var corner = Array.IndexOf(memberOf, hardest.Member);
        Assert.Equal(FrameDrawing.Shade(hardest.Use), d.Sets[0].Frames[0].Values[3 * corner], 5);
    }
}

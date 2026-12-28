using System.Numerics;
using Konstrui.Display;
using Konstrui.Scene;

namespace Konstrui.Scene.Tests;

/// <summary>What Revit's side sends to the 3D window's program must come out the same, and a broken stream must end in an exception.</summary>
public class ViewerWireTests
{
    private static ViewerModel Model(int copies = 40, SyntheticBuilding? building = null)
    {
        var b = new SceneBuilder(new SceneBuilderOptions { UnitsToMetres = 0.3048 });
        for (var i = 0; i < 5; i++)
        {
            b.BeginElement(100 + i);
            b.SetMaterial(i % 2 == 0 ? new Rgba(10, 20, 30) : new Rgba(120, 180, 220, 90)); // solid and glass
            b.Add(Meshes.Box());
            b.EndElement();
        }
        for (var i = 0; i < copies; i++)
        {
            b.BeginElement(1000 + i);
            if (b.BeginInstance("chair", new Affine3d(1, 0, 0, 0, 1, 0, 0, 0, 1, 3 * i, i, 0))) { b.SetMaterial(new Rgba(200, 100, 50)); b.Add(Meshes.Box()); }
            b.EndInstance("chair");
            b.EndElement();
        }
        return new ViewerModel("{3D} – Étage 1 ⌂", TimeSpan.FromSeconds(1.5), "2 members, 1 panel", b.Build(), (building ?? new SyntheticBuilding(3, 2, 4, 3)).Mesh, new ViewerView(0.644, 0.3536, true, 0.454057)) { File = "Snowdon.rvt", Around = new SceneBounds(new Vector3(-9, -8, -1), new Vector3(9.5f, 8, 7)), Views = new[] { new NamedView("Elevations", "Süd", 0, 0), new NamedView("Floor Plans", "Level 1", 0.3, Math.PI / 2) } };
    }

    private static FrameInput Frame() => new(
        new[]
        {
            new FrameMember(435058, "C-B4-1", MemberRole.Column, 0, 0, new(22.5, 6, 0), new(22.5, 6, 7.8), new(0, 1, 0)),
            new FrameMember(435059, "Träger", MemberRole.Beam, 1, 1, new(0, 0, 4.2), new(7.5, 0, 4.2), new(0, 0, 1), Directions.TurnY | Directions.TurnZ, Directions.TurnY, 501),
        },
        new[] { new FrameSection("254x254x107UC", SectionShape.I, 0.2667, 0.2588, 0.0128, 0.0205, 0.0127), new FrameSection("PFC", SectionShape.Other, 0, 0, 0, 0, 0, 0.004, 2e-5, 3e-6, 1e-7) },
        new[] { new FrameMaterial("S355", true, 210000, 0.3, 7850, 355), new FrameMaterial("C30", false, 33000, 0.2, 2500, 0) },
        new[] { new FrameFloor(7, "Level 2", new[] { new Point3[] { new(0, 0, 4.2), new(30, 0, 4.2), new(30, 18, 4.2) }, new Point3[] { new(1, 1, 4.2), new(2, 1, 4.2), new(2, 2, 4.2) } }, 3.5, new(0, 1, 0)) },
        new[] { new FrameSupport(new(22.5, 6, 0), Directions.Pinned) },
        new[] { "2 curved members" })
    {
        Cases = new[] { new FrameCase(11, "DL1", LoadNature.Dead), new FrameCase(12, "WIND1", LoadNature.Wind) },
        Loads = new[]
        {
            new FrameLoad(21, 0, LoadKind.Area, new[] { new Point3[] { new(0, 0, 4.2), new(30, 0, 4.2), new(30, 18, 4.2) } }, new Point3[] { new(0, 0, -0.9) }, Array.Empty<Point3>(), true, 7),
            new FrameLoad(22, 1, LoadKind.Line, new[] { new Point3[] { new(0, 0, 4.2), new(0, 6, 4.2) } }, new Point3[] { new(4.68, 0, 0), new(2, 0, 0) }, new Point3[] { default, new(0, 1, 0) }),
        },
        Problems = new[] { "a spring" },
        Combinations = new[] { new FrameCombination(31, "ULS 1", LimitState.Ultimate, new CasePart[] { new(0, 1.25), new(1, -1.5) }) },
    };

    private static byte[] Bytes(ViewerModel m)
    {
        using var s = new MemoryStream();
        ViewerWire.WriteModel(s, m);
        return s.ToArray();
    }

    private static void Same(SceneBatch a, SceneBatch b)
    {
        Assert.Equal(a.Vertices, b.Vertices);
        Assert.Equal(a.Opaque, b.Opaque);
        Assert.Equal(a.Transparent, b.Transparent);
        Assert.Equal(a.Elements, b.Elements);
    }

    private static void Same(ViewerModel a, ViewerModel b)
    {
        Assert.Equal((a.Title, a.Took, a.Notes, a.View, a.File), (b.Title, b.Took, b.Notes, b.View, b.File));
        Assert.Equal(a.Views, b.Views);
        Assert.Equal(a.Around, b.Around);
        Assert.Equal(a.Scene.Origin, b.Scene.Origin);
        Assert.Equal(a.Scene.Bounds, b.Scene.Bounds);
        Assert.Equal(a.Scene.DrawnTriangles, b.Scene.DrawnTriangles);
        Assert.Equal(a.Scene.GpuBytes, b.Scene.GpuBytes);
        Assert.Equal((a.Scene.Stats.Elements, a.Scene.Stats.TrianglesIn, a.Scene.Stats.TrianglesKept, a.Scene.Stats.InstancesSkipped, a.Scene.Stats.Truncated, a.Scene.Stats.BuildTime),
            (b.Scene.Stats.Elements, b.Scene.Stats.TrianglesIn, b.Scene.Stats.TrianglesKept, b.Scene.Stats.InstancesSkipped, b.Scene.Stats.Truncated, b.Scene.Stats.BuildTime));
        Same(a.Scene.Static, b.Scene.Static);
        Assert.Equal(a.Scene.Definitions.Count, b.Scene.Definitions.Count);
        foreach (var (x, y) in a.Scene.Definitions.Zip(b.Scene.Definitions))
        {
            Assert.Equal(x.Key, y.Key);
            Assert.Equal(x.Instances, y.Instances);
            Same(x.Batch, y.Batch);
        }
        Assert.Equal(a.Analytical.NodeIds, b.Analytical.NodeIds);
        Assert.Equal(a.Analytical.Positions, b.Analytical.Positions);
        Assert.Equal(a.Analytical.Triangles, b.Analytical.Triangles);
        Assert.Equal(a.Analytical.Edges, b.Analytical.Edges);
        Assert.Equal(a.Analytical.Members, b.Analytical.Members);
        Assert.Equal(a.Analytical.TriangleElement, b.Analytical.TriangleElement);
        Assert.Equal(a.Analytical.NotDrawn, b.Analytical.NotDrawn);
        Assert.Equal(a.Analytical.IndexOf(a.Analytical.NodeIds[^1]), b.Analytical.IndexOf(a.Analytical.NodeIds[^1]));
    }

    [Fact]
    public void A_model_comes_out_as_it_went_in()
    {
        var m = Model();
        Assert.NotEmpty(m.Scene.Definitions);
        Assert.NotEmpty(m.Scene.Static.Transparent);
        using var s = new MemoryStream(Bytes(m));
        Same(m, ViewerWire.ReadModel(s));
        Assert.Equal(s.Length, s.Position); // nothing left over: the next message starts here
    }

    private static byte[] Bytes(FrameInput f)
    {
        using var s = new MemoryStream();
        ViewerWire.WriteFrame(s, f);
        return s.ToArray();
    }

    [Fact]
    public void A_frame_comes_out_as_it_went_in()
    {
        var a = Frame();
        using var s = new Dribble(Bytes(a));
        var b = ViewerWire.ReadFrame(s);
        Assert.Equal(s.Length, s.Position);
        Assert.Equal(a.Members, b.Members);
        Assert.Equal(a.Sections, b.Sections);
        Assert.Equal(a.Materials, b.Materials);
        Assert.Equal(a.Supports, b.Supports);
        Assert.Equal(a.Notes, b.Notes);
        Assert.Equal(a.Problems, b.Problems);
        Assert.Equal(a.Floors.Select(f => (f.Element, f.Name, f.Weight, f.Span)), b.Floors.Select(f => (f.Element, f.Name, f.Weight, f.Span)));
        Assert.Equal(a.Floors.SelectMany(f => f.Loops), b.Floors.SelectMany(f => f.Loops));
        Assert.Equal(a.Cases, b.Cases);
        Assert.Equal(a.Loads.Select(l => (l.Element, l.Case, l.Kind, l.Projected, l.Host)), b.Loads.Select(l => (l.Element, l.Case, l.Kind, l.Projected, l.Host)));
        Assert.Equal(a.Loads.SelectMany(l => l.Where.SelectMany(w => w).Concat(l.Force).Concat(l.Moment)), b.Loads.SelectMany(l => l.Where.SelectMany(w => w).Concat(l.Force).Concat(l.Moment)));
        Assert.Equal(a.Combinations.Select(c => (c.Element, c.Name, c.State)), b.Combinations.Select(c => (c.Element, c.Name, c.State)));
        Assert.Equal(a.Combinations.SelectMany(c => c.Parts), b.Combinations.SelectMany(c => c.Parts));
        Assert.Empty(ViewerWire.ReadFrame(new MemoryStream(Bytes(FrameInput.Empty))).Members);
    }

    [Fact]
    public void A_broken_frame_is_an_error_and_never_half_a_frame()
    {
        var all = Bytes(Frame());
        for (var cut = 0; cut < all.Length; cut++) Assert.Throws<EndOfStreamException>(() => ViewerWire.ReadFrame(new MemoryStream(all, 0, cut)));
        var r = new Random(5);
        for (var i = 0; i < 2000; i++)
        {
            var bad = (byte[])all.Clone();
            for (var k = 0; k < 3; k++) bad[r.Next(bad.Length)] = (byte)r.Next(256);
            try
            {
                // What can be read must hang together: every number in it names something that is there.
                var f = ViewerWire.ReadFrame(new MemoryStream(bad));
                Assert.All(f.Members, m => Assert.True(m.Section < f.Sections.Count && m.Material < f.Materials.Count));
                Assert.All(f.Loads, l => Assert.True(l.Case < f.Cases.Count));
            }
            catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or OverflowException or ArgumentException) { }
        }
    }

    [Fact]
    public void An_empty_model_too()
    {
        var m = new ViewerModel("", TimeSpan.Zero, "", SceneModel.Empty(SceneOrigin.Zero), new DisplayMeshBuilder().Build());
        using var s = new MemoryStream(Bytes(m));
        var back = ViewerWire.ReadModel(s);
        Assert.Equal(0, back.Scene.DrawnTriangles);
        Assert.Equal(0, back.Analytical.NodeCount);
    }

    [Fact]
    public void Arrays_longer_than_one_write_arrive_whole_through_a_pipe_that_gives_a_little_at_a_time()
    {
        // 500,000 triangles: 1.5 million indices, over the million elements written at once.
        var m = Model(2, SyntheticBuilding.WithAboutTriangles(500_000));
        using var s = new Dribble(Bytes(m));
        Same(m, ViewerWire.ReadModel(s));
    }

    [Fact]
    public void A_stream_that_stops_early_is_an_error_wherever_it_stops()
    {
        var all = Bytes(Model(3));
        var r = new Random(7);
        foreach (var cut in Enumerable.Range(0, 40).Concat(Enumerable.Range(0, 200).Select(_ => r.Next(all.Length))).Append(all.Length - 1))
            Assert.Throws<EndOfStreamException>(() => ViewerWire.ReadModel(new MemoryStream(all, 0, cut)));
    }

    [Fact]
    public void Bad_lengths_are_refused_without_claiming_memory()
    {
        var all = Bytes(Model(3));
        var r = new Random(11);
        var before = GC.GetTotalAllocatedBytes(true);
        for (var i = 0; i < 300; i++)
        {
            var bad = (byte[])all.Clone();
            for (var k = 0; k < 4; k++) bad[r.Next(bad.Length)] = (byte)r.Next(256);
            // It may still be a readable model (a changed coordinate); anything else is one of these.
            try { ViewerWire.ReadModel(new MemoryStream(bad)); }
            catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or OverflowException or ArgumentException) { }
        }
        Assert.True(GC.GetTotalAllocatedBytes(true) - before < 300L * (all.Length * 8 + (70 << 20)), "wrong lengths claimed too much memory");
        Assert.Throws<InvalidDataException>(() => ViewerWire.ReadText(new MemoryStream(BitConverter.GetBytes(long.MaxValue))));
        Assert.Throws<InvalidDataException>(() => ViewerWire.ReadText(new MemoryStream(BitConverter.GetBytes(-1L))));
    }

    [Fact]
    public void The_look_survives_a_command_line()
    {
        var look = new ViewerLook(30, 34, 40, true);
        Assert.Equal(look, ViewerLook.Parse(look.ToArgument()));
        foreach (var odd in new[] { null, "", "1,2,3", "300,0,0,dark", "a,b,c,light", "1,2,3,light,5" }) Assert.Equal(ViewerLook.Default, ViewerLook.Parse(odd));
    }

    /// <summary>Hands out at most a few thousand bytes per read, as a pipe may.</summary>
    private sealed class Dribble : MemoryStream
    {
        public Dribble(byte[] b) : base(b) { }
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, 5003)]);
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 5003));
    }
}

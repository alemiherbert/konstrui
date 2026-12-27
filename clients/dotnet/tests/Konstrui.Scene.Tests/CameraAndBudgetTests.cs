using System.Numerics;
using Konstrui.Scene;

namespace Konstrui.Scene.Tests;

public class CameraTests
{
    private static Vector4 Clip(Matrix4x4 vp, Vector3 p) => Vector4.Transform(new Vector4(p, 1), vp);

    [Fact]
    public void Reversed_depth_is_one_at_near_and_falls_toward_zero()
    {
        var proj = OrbitCamera.ReversedInfinitePerspective(MathF.PI / 4, 1.5f, 0.1f);
        float Depth(float z) { var c = Vector4.Transform(new Vector4(0, 0, -z, 1), proj); return c.Z / c.W; }
        Assert.Equal(1f, Depth(0.1f), 5);
        var last = 2f;
        foreach (var z in new[] { 0.1f, 1, 10, 1e3f, 1e6f })
        {
            var d = Depth(z);
            Assert.True(d < last && d > 0, $"depth {d} at {z}");
            last = d;
        }
    }

    [Fact]
    public void Fit_puts_the_whole_box_on_screen()
    {
        var bounds = new SceneBounds(new Vector3(-30, -10, 0), new Vector3(30, 10, 60));
        foreach (var aspect in new[] { 0.5f, 1f, 2.5f })
            foreach (var yaw in new[] { 0f, 1f, 2.5f })
            {
                var cam = new OrbitCamera { Yaw = yaw, Pitch = 0.4f };
                cam.Fit(bounds, aspect);
                var vp = cam.ViewProjection(aspect);
                foreach (var corner in bounds.Corners())
                {
                    var c = Clip(vp, corner);
                    Assert.True(c.W > 0);
                    Assert.InRange(c.X / c.W, -1f, 1f);
                    Assert.InRange(c.Y / c.W, -1f, 1f);
                    Assert.InRange(c.Z / c.W, 0f, 1f);
                }
            }
    }

    [Fact]
    public void Zoom_keeps_the_point_under_the_cursor_still()
    {
        var cam = new OrbitCamera { Target = new Vector3(5, 5, 5), Distance = 50, Yaw = 0.3f, Pitch = 0.5f };
        const float aspect = 1.6f;
        var under = cam.PointAtTargetDepth(0.4f, -0.3f, aspect);
        var before = Clip(cam.ViewProjection(aspect), under);
        cam.Zoom(3, 0.4f, -0.3f, aspect);
        var after = Clip(cam.ViewProjection(aspect), under);
        Assert.True(cam.Distance < 50);
        Assert.Equal(before.X / before.W, after.X / after.W, 3);
        Assert.Equal(before.Y / before.W, after.Y / after.W, 3);
        cam.Zoom(float.NaN);
        Assert.True(float.IsFinite(cam.Distance));
    }

    [Fact]
    public void Pitch_and_distance_stay_in_range()
    {
        var cam = new OrbitCamera();
        cam.Orbit(0, 1e6f);
        Assert.Equal(OrbitCamera.MaxPitch, cam.Pitch, 5);
        cam.Orbit(0, -1e7f);
        Assert.Equal(-OrbitCamera.MaxPitch, cam.Pitch, 5);
        cam.Distance = 1e12f;
        Assert.Equal(OrbitCamera.MaxDistance, cam.Distance);
        cam.Distance = 0;
        Assert.Equal(OrbitCamera.MinDistance, cam.Distance);
        Assert.True(float.IsFinite(cam.View.M11));
    }

    [Fact]
    public void Pan_moves_the_scene_with_the_mouse()
    {
        var cam = new OrbitCamera { Distance = 20 };
        const float h = 800;
        var p = cam.Target;
        var before = Clip(cam.ViewProjection(1), p);
        cam.Pan(100, 0, h);
        var after = Clip(cam.ViewProjection(1), p);
        // Dragging right by 100 px moves the point right by 100 px (2/800 NDC per pixel).
        Assert.Equal(before.X / before.W + 100 * 2 / h, after.X / after.W, 3);
    }
}

public class AdapterAndBudgetTests
{
    private static AdapterInfo A(string name, uint vendor, long mb, bool soft = false) => new(name, vendor, mb << 20, 8L << 30, soft, name.GetHashCode());

    [Fact]
    public void Picks_the_dedicated_card_on_a_laptop()
    {
        var list = new[] { A("NVIDIA RTX A2000", AdapterChoice.Nvidia, 4096), A("Intel UHD", AdapterChoice.Intel, 128), A("Microsoft Basic Render Driver", AdapterChoice.Microsoft, 0, true) };
        Assert.Equal("NVIDIA RTX A2000", AdapterChoice.Pick(list)!.Description);
    }

    [Fact]
    public void Corrects_an_order_that_puts_integrated_graphics_first()
    {
        var list = new[] { A("Intel UHD", AdapterChoice.Intel, 0), A("AMD Radeon", AdapterChoice.Amd, 8192) };
        Assert.Equal("AMD Radeon", AdapterChoice.Pick(list)!.Description);
    }

    [Fact]
    public void A_named_adapter_wins_and_software_is_the_last_resort()
    {
        var list = new[] { A("NVIDIA", AdapterChoice.Nvidia, 4096), A("Intel UHD", AdapterChoice.Intel, 128) };
        Assert.Equal("Intel UHD", AdapterChoice.Pick(list, "intel")!.Description);
        Assert.Equal("NVIDIA", AdapterChoice.Pick(list, "nothing like it")!.Description);
        var soft = new[] { A("Microsoft Basic Render Driver", AdapterChoice.Microsoft, 0, true) };
        Assert.True(AdapterChoice.Pick(soft)!.IsSoftware);
        Assert.Null(AdapterChoice.Pick(Array.Empty<AdapterInfo>()));
        Assert.Contains("software", AdapterChoice.Describe(soft[0]));
        Assert.Contains("4,096 MB", AdapterChoice.Describe(list[0]).Replace('\u00a0', ','));
    }

    [Fact]
    public void Other_cards_are_tried_before_software()
    {
        var nv = A("NVIDIA", AdapterChoice.Nvidia, 4096);
        var intel = A("Intel UHD", AdapterChoice.Intel, 128);
        var virt = A("Virtual display", AdapterChoice.Microsoft, 0);
        var soft = A("Microsoft Basic Render Driver", AdapterChoice.Microsoft, 0, true);
        var list = new[] { nv, intel, virt, soft };
        Assert.Equal(new[] { nv, intel, virt }, AdapterChoice.InOrder(list));
        Assert.Equal(new[] { intel, nv, virt }, AdapterChoice.InOrder(list, "intel"));
        Assert.Equal(new[] { intel, virt }, AdapterChoice.InOrder(list, null, new HashSet<string> { "NVIDIA" }));
        // The user's card failed: do not insist on it.
        Assert.Equal(new[] { nv, virt }, AdapterChoice.InOrder(list, "intel", new HashSet<string> { "Intel UHD" }));
        Assert.Empty(AdapterChoice.InOrder(list, null, new HashSet<string> { "NVIDIA", "Intel UHD", "Virtual display" }));
        Assert.Empty(AdapterChoice.InOrder(list, "Basic Render"));
        Assert.Empty(AdapterChoice.InOrder(new[] { soft }));
        Assert.Empty(AdapterChoice.InOrder(Array.Empty<AdapterInfo>()));
    }

    [Fact]
    public void Integrated_graphics_may_use_the_computers_memory()
    {
        Assert.True(AdapterChoice.SharesMemory(A("Intel UHD", AdapterChoice.Intel, 128), unifiedMemory: false));
        Assert.True(AdapterChoice.SharesMemory(A("AMD Radeon Graphics", AdapterChoice.Amd, 2048), unifiedMemory: true));
        Assert.False(AdapterChoice.SharesMemory(A("NVIDIA", AdapterChoice.Nvidia, 4096), unifiedMemory: false));
        Assert.Contains("shares", AdapterChoice.Describe(A("Intel UHD", AdapterChoice.Intel, 128), sharesMemory: true));

        Assert.Equal(2L << 30, GpuBudget.ForSharedMemory(128L << 20, 8L << 30));   // 16 GB fitted
        Assert.Equal(4L << 30, GpuBudget.ForSharedMemory(128L << 20, 64L << 30));  // never more than 4 GB
        Assert.Equal(256L << 20, GpuBudget.ForSharedMemory(0, 0));
        Assert.Equal((2L << 30) / 10 * 6, GpuBudget.ForSharedMemory(2L << 30, 2L << 30));
    }

    [Fact]
    public void Only_the_software_renderer_rests_between_frames()
    {
        Assert.Equal(0, GpuBudget.RestAfterFrame(false, 500));
        Assert.Equal(40, GpuBudget.RestAfterFrame(true, 40));
        Assert.Equal(1, GpuBudget.RestAfterFrame(true, 0.2));
        Assert.Equal(100, GpuBudget.RestAfterFrame(true, 560));
        Assert.Equal(0, GpuBudget.RestAfterFrame(true, 0));
    }

    [Fact]
    public void Budget_keeps_room_for_revit()
    {
        Assert.Equal(256L << 20, GpuBudget.ForDedicatedMemory(0));
        Assert.Equal(256L << 20, GpuBudget.ForDedicatedMemory(128L << 20));
        Assert.Equal((8L << 30) / 10 * 6, GpuBudget.ForDedicatedMemory(8L << 30));
        Assert.Equal(12L << 30, GpuBudget.ForDedicatedMemory(48L << 30));
    }

    [Theory]
    [InlineData(10, 10, 1)]
    [InlineData(101, 40, 3)]
    [InlineData(1000, 2, 999)]
    [InlineData(2, 2, 1)]
    public void Frame_stride_is_the_smallest_that_fits(long frames, long room, int expected)
    {
        var s = GpuBudget.FrameStride(frames, room);
        Assert.Equal(expected, s);
        long Kept(int st) => (frames - 1) / st + 1 + ((frames - 1) % st != 0 ? 1 : 0);
        Assert.True(Kept(s) <= room);
        if (s > 1) Assert.True(Kept(s - 1) > room);
    }

    [Fact]
    public void Total_counts_scene_analysis_and_targets()
    {
        var b = new SceneBuilder();
        b.BeginElement(1);
        b.Add(Meshes.Box());
        b.EndElement();
        var s = b.Build();
        var t = GpuBudget.Total(s, null, 100, 100, 4);
        Assert.Equal(s.GpuBytes + 100L * 100 * 8 * 4 + 2L * 100 * 100 * 4, t);
    }
}

public class LineModelBuilderTests
{
    [Fact]
    public void Ends_within_a_millimetre_become_one_node()
    {
        var l = new LineModelBuilder();
        l.AddSegment(0, 0, 0, 5, 0, 0);
        l.AddSegment(5.0004, 0.0003, 0, 5, 5, 0);   // starts 0.5 mm from the first one's end
        l.AddSegment(0.0009999, 0, 0, 0, 0, 3);    // across a grid cell boundary from (0,0,0)
        var m = l.Build();
        Assert.Equal(4, l.NodeCount);
        Assert.Equal(3, m.MemberCount);
    }

    [Fact]
    public void Drops_bad_short_and_repeated_segments()
    {
        var l = new LineModelBuilder();
        Assert.True(l.AddSegment(0, 0, 0, 1, 0, 0));
        Assert.False(l.AddSegment(1, 0, 0, 0, 0, 0));          // same two nodes, reversed
        Assert.False(l.AddSegment(0, 0, 0, 0.0005, 0, 0));     // shorter than the tolerance
        Assert.False(l.AddSegment(double.NaN, 0, 0, 1, 1, 1));
        Assert.Equal(2, l.Dropped);
        Assert.Equal(1, l.Duplicates);
        Assert.Equal(2, l.NodeCount); // no orphan nodes
        Assert.Throws<ArgumentOutOfRangeException>(() => new LineModelBuilder(0));
    }

    [Fact]
    public void Polylines_join_point_to_point()
    {
        var l = new LineModelBuilder();
        l.AddPolyline(new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0, 0, 0, 0 }); // a closed square
        Assert.Equal(4, l.NodeCount);
        Assert.Equal(4, l.SegmentCount);
    }

    /// <summary>Read from a 3D view of Revit 2025 after a click on its cube: four walls and two much longer levels, in feet.</summary>
    [Theory]
    [InlineData(0, 90)]
    [InlineData(45, 35.264)]
    public void Fitted_all_round_the_view_is_as_big_as_Revits(float yaw, float pitch)
    {
        var levels = new SceneBounds(new Vector3(-48.855f, -41.145f, -1.968f), new Vector3(50.185f, 41.520f, 14.987f));
        var walls = new SceneBounds(new Vector3(-0.328f, -0.328f, 0), new Vector3(40.328f, 25.328f, 13.123f));
        var cam = new OrbitCamera { Yaw = yaw * MathF.PI / 180, Pitch = pitch * MathF.PI / 180, Parallel = true };
        cam.FitAllRound(walls.With(levels), 1710f / 1180);
        Assert.Equal(65.73f, cam.Distance * MathF.Tan(cam.FieldOfView / 2), 0.1f); // half the view's height
        // Revit's eye looked straight through the middle of all of it.
        var eye = new Vector3(-43.626f, -44.104f, 50.801f);
        Assert.True(Vector3.Cross(cam.Target - eye, new Vector3(0.57735f, 0.57735f, -0.57735f)).Length() < 0.02f);
    }

    [Theory]
    [InlineData(true, 1.5f)]
    [InlineData(true, 0.6f)]
    [InlineData(false, 1.5f)]
    [InlineData(false, 0.6f)]
    public void Fitted_all_round_everything_shows_from_every_side_at_one_size(bool parallel, float aspect)
    {
        var box = new SceneBounds(new Vector3(-30, 5, 0), new Vector3(10, 17, 8));
        var distances = new List<float>();
        for (var yaw = 0; yaw < 360; yaw += 30)
            for (var pitch = -90; pitch <= 90; pitch += 30)
            {
                var cam = new OrbitCamera { Yaw = yaw * MathF.PI / 180, Pitch = pitch * MathF.PI / 180, Parallel = parallel };
                cam.FitAllRound(box, aspect);
                distances.Add(cam.Distance);
                foreach (var c in box.Corners())
                {
                    var q = Vector4.Transform(new Vector4(c, 1), cam.ViewProjection(aspect));
                    Assert.True(q.W > 0 && MathF.Abs(q.X) <= q.W * 1.0001f && MathF.Abs(q.Y) <= q.W * 1.0001f, $"{c} is outside from {yaw}, {pitch}");
                }
            }
        Assert.Equal(distances.Min(), distances.Max(), 0.001f);
    }
}

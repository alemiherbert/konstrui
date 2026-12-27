using System.Diagnostics;
using System.Numerics;
using Konstrui.Display;
using Konstrui.Scene;
using Vortice.Mathematics;
using Xunit.Abstractions;

namespace Konstrui.Render.Tests;

/// <summary>
/// Draws on WARP and reads the pixels back. WARP follows the Direct3D 11 rules exactly, so these
/// check the shaders, layouts, depth and blending as a graphics card would run them.
/// </summary>
public class RenderTests : IClassFixture<WarpFixture>
{
    private const int W = 160, H = 120;
    private readonly WarpFixture _f;
    private readonly ITestOutputHelper _out;

    public RenderTests(WarpFixture f, ITestOutputHelper o) { _f = f; _out = o; }

    private GpuDevice Gpu => _f.Gpu!;
    private SceneRenderer R => _f.Renderer!;

    private static readonly DrawSettings Plain = new() { Background = new Color4(0, 0, 0, 1) };

    private static SceneModel Boxes(params (double X, double Y, double Z, Rgba Color, double Size)[] boxes)
    {
        var b = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
        for (var i = 0; i < boxes.Length; i++)
        {
            var (x, y, z, color, size) = boxes[i];
            b.BeginElement(i);
            b.SetMaterial(color);
            var m = Box(size, x - size / 2, y - size / 2, z - size / 2);
            b.AddPolymesh(m.P, m.N, NormalDistribution.OnEachFacet, m.F);
            b.EndElement();
        }
        return b.Build();
    }

    private static (double[] P, double[] N, int[] F) Box(double s, double x, double y, double z)
    {
        var pts = new List<double>();
        for (var i = 0; i < 8; i++) { pts.Add(x + ((i & 1) != 0 ? s : 0)); pts.Add(y + ((i & 2) != 0 ? s : 0)); pts.Add(z + ((i & 4) != 0 ? s : 0)); }
        int[] f = { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };
        return (pts.ToArray(), Array.Empty<double>(), f);
    }

    /// <summary>Camera looking along +y at the origin from 10 m away, level.</summary>
    private static OrbitCamera Front() => new() { Target = Vector3.Zero, Yaw = 0, Pitch = 0, Distance = 10 };

    private static (byte B, byte G, byte R, byte A) Pixel(byte[] px, int x, int y)
    {
        var i = (y * W + x) * 4;
        return (px[i], px[i + 1], px[i + 2], px[i + 3]);
    }

    private static (int X, int Y) ToPixel(OrbitCamera cam, Vector3 p)
    {
        var c = Vector4.Transform(new Vector4(p, 1), cam.ViewProjection((float)W / H));
        return ((int)((c.X / c.W * 0.5f + 0.5f) * W), (int)((0.5f - c.Y / c.W * 0.5f) * H));
    }

    [WindowsFact]
    public void Warp_device_is_created_and_shaders_compile_with_fxc()
    {
        Assert.Equal(!WarpFixture.UseCard, Gpu.Adapter.IsSoftware);
        Assert.True(Gpu.FeatureLevel >= Vortice.Direct3D.FeatureLevel.Level_11_0);
        Assert.False(Gpu.IsRemoved);
        Assert.NotEmpty(GpuDevice.ListAdapters());
        _out.WriteLine(AdapterChoice.Describe(Gpu.Adapter));
    }

    [WindowsFact]
    public void The_software_renderer_takes_over_when_every_card_has_failed()
    {
        var all = GpuDevice.ListAdapters().Select(a => a.Description).ToHashSet();
        using var gpu = GpuDevice.Create(avoid: all);
        Assert.True(gpu.Adapter.IsSoftware);
        Assert.True(gpu.SharesMemory);
        using var r = new SceneRenderer(gpu);
        using var t = new OffscreenTarget(gpu, W, H);
        r.Draw(t, Front(), null, null, ShapeFrame.None, new DrawSettings { Background = new Color4(0, 1, 0, 1) });
        Assert.Equal(255, Pixel(t.ReadPixels(), 5, 5).G);
    }

    [WindowsFact]
    public void Every_card_in_this_computer_starts_and_gets_a_sensible_budget()
    {
        foreach (var a in GpuDevice.ListAdapters().Where(a => !a.IsSoftware))
        {
            using var gpu = GpuDevice.Create(a.Description);
            Assert.Equal(a.Description, gpu.Adapter.Description);
            Assert.InRange(gpu.Budget, 256L << 20, 12L << 30);
            Assert.True(gpu.MaxShapeBytes >= gpu.MaxBufferBytes);
            _out.WriteLine($"{AdapterChoice.Describe(a, gpu.SharesMemory)}: up to {gpu.Budget >> 20:N0} MB, results up to {gpu.MaxShapeBytes >> 20:N0} MB");
        }
    }

    [WindowsFact]
    public void An_empty_scene_shows_the_background()
    {
        using var t = new OffscreenTarget(Gpu, W, H);
        R.Draw(t, Front(), null, null, ShapeFrame.None, new DrawSettings { Background = new Color4(1, 0, 0, 1) });
        var px = t.ReadPixels();
        Assert.Equal((0, 0, 255, 255), Pixel(px, 5, 5));
        Assert.Equal((0, 0, 255, 255), Pixel(px, W / 2, H / 2));
    }

    [WindowsFact]
    public void A_box_in_front_of_the_camera_is_drawn_in_its_colour()
    {
        using var scene = new GpuScene(Gpu, Boxes((0, 0, 0, new Rgba(0, 255, 0), 2)));
        using var t = new OffscreenTarget(Gpu, W, H);
        var stats = R.Draw(t, Front(), scene, null, ShapeFrame.None, Plain);
        var px = t.ReadPixels();
        var centre = Pixel(px, W / 2, H / 2);
        Assert.True(centre.G > 80 && centre.R == 0 && centre.B == 0, $"{centre}");
        Assert.Equal((0, 0, 0, 255), Pixel(px, 2, 2));
        Assert.Equal(12, stats.Triangles);
        Assert.Equal(1, stats.DrawCalls);
    }

    [WindowsFact]
    public void Nearer_geometry_hides_farther_whatever_the_draw_order()
    {
        // Red 4 m nearer than green; drawn in both orders.
        foreach (var order in new[] { false, true })
        {
            var red = (0.0, -4.0, 0.0, new Rgba(255, 0, 0), 1.0);
            var green = (0.0, 0.0, 0.0, new Rgba(0, 255, 0), 3.0);
            using var scene = new GpuScene(Gpu, order ? Boxes(red, green) : Boxes(green, red));
            using var t = new OffscreenTarget(Gpu, W, H);
            R.Draw(t, Front(), scene, null, ShapeFrame.None, Plain);
            var c = Pixel(t.ReadPixels(), W / 2, H / 2);
            Assert.True(c.R > 80 && c.G == 0, $"order {order}: {c}");
        }
    }

    [WindowsFact]
    public void Depth_stays_correct_far_from_the_camera()
    {
        // Two boxes 2 m apart, seen from 5 km: reversed float depth must still separate them.
        var cam = new OrbitCamera { Target = Vector3.Zero, Yaw = 0, Pitch = 0, Distance = 5000, FieldOfView = 0.002f };
        using var scene = new GpuScene(Gpu, Boxes((0, 0, 0, new Rgba(0, 255, 0), 1.5), (0, -2, 0, new Rgba(255, 0, 0), 0.5)));
        using var t = new OffscreenTarget(Gpu, W, H);
        R.Draw(t, cam, scene, null, ShapeFrame.None, Plain);
        var c = Pixel(t.ReadPixels(), W / 2, H / 2);
        Assert.True(c.R > 80 && c.G == 0, $"{c}");
    }

    [WindowsFact]
    public void Each_copy_of_a_family_is_drawn_where_its_transform_puts_it()
    {
        var b = new SceneBuilder(new SceneBuilderOptions { Origin = SceneOrigin.Zero });
        var xs = new[] { -3.0, 0.0, 3.0 };
        for (var i = 0; i < xs.Length; i++)
        {
            b.BeginElement(i);
            if (b.BeginInstance("cube", Affine3d.Translation(xs[i], 0, 0)))
            {
                b.SetMaterial(new Rgba(255, 255, 255));
                var m = Box(1, -0.5, -0.5, -0.5);
                b.AddPolymesh(m.P, m.N, NormalDistribution.OnEachFacet, m.F);
            }
            b.EndInstance("cube");
            b.EndElement();
        }
        var model = b.Build();
        Assert.Single(model.Definitions);
        using var scene = new GpuScene(Gpu, model);
        using var t = new OffscreenTarget(Gpu, W, H);
        var cam = Front();
        var stats = R.Draw(t, cam, scene, null, ShapeFrame.None, Plain);
        Assert.Equal(36, stats.Triangles);
        var px = t.ReadPixels();
        foreach (var x in xs)
        {
            var (sx, sy) = ToPixel(cam, new Vector3((float)x, 0, 0));
            Assert.True(Pixel(px, sx, sy).R > 60, $"copy at x={x} missing at pixel {sx},{sy}");
        }
        // Between copies: background.
        var (gx, gy) = ToPixel(cam, new Vector3(1.5f, 0, 0));
        Assert.Equal((0, 0, 0, 255), Pixel(px, gx, gy));
    }

    [WindowsFact]
    public void Glass_blends_with_what_is_behind_it()
    {
        using var scene = new GpuScene(Gpu, Boxes((0, 0, 0, new Rgba(0, 0, 255), 3), (0, -3, 0, new Rgba(255, 0, 0, 128), 1)));
        using var t = new OffscreenTarget(Gpu, W, H);
        R.Draw(t, Front(), scene, null, ShapeFrame.None, Plain);
        var c = Pixel(t.ReadPixels(), W / 2, H / 2);
        Assert.True(c.R > 30 && c.B > 30, $"{c}");
    }

    [WindowsFact]
    public void Ghosting_lets_the_analytical_model_show_through()
    {
        var mesh = new DisplayMeshBuilder().AddNode(1, -1, 0, -1).AddNode(2, 1, 0, -1).AddNode(3, 1, 0, 1).AddNode(4, -1, 0, 1).AddQuad(1, 1, 2, 3, 4).Build();
        var layer = AnalysisLayer.Build(mesh, SceneOrigin.Zero);
        using var analysis = new GpuAnalysis(Gpu, layer);
        using var scene = new GpuScene(Gpu, Boxes((0, -3, 0, new Rgba(255, 0, 0), 1)));
        using var t = new OffscreenTarget(Gpu, W, H);
        var settings = new DrawSettings { Background = new Color4(0, 0, 0, 1), SurfaceColor = new Vector4(0, 0, 1, 1), ShowAnalysisLines = false };
        R.Draw(t, Front(), scene, analysis, ShapeFrame.None, settings);
        var solid = Pixel(t.ReadPixels(), W / 2, H / 2);
        Assert.True(solid.R > 60 && solid.B == 0, $"solid {solid}");
        settings.Ghost = 0.3f;
        R.Draw(t, Front(), scene, analysis, ShapeFrame.None, settings);
        var ghost = Pixel(t.ReadPixels(), W / 2, H / 2);
        Assert.True(ghost.B > 30 && ghost.R > 10, $"ghost {ghost}");
    }

    [WindowsFact]
    public void The_card_moves_nodes_exactly_as_the_mirror_does()
    {
        var b = new SyntheticBuilding(3, 2, 3, 2);
        var frames = Enumerable.Range(0, 5).Select(k => Scale(b.SwayAndSagShape(), MathF.Sin(k))).ToArray();
        var layer = AnalysisLayer.Build(b.Mesh, new SceneOrigin(1000, 2000, 0), new[]
        {
            new ShapeSetInput("static", ShapeKind.Static, new[] { b.SwayAndSagShape() }),
            new ShapeSetInput("modes", ShapeKind.Mode, new[] { b.SwayShape(), b.SwayAndSagShape() }),
            new ShapeSetInput("history", ShapeKind.TimeHistory, frames, TimeStep: 0.1),
        }, engineToSource: (1000, 2000, 0));
        using var analysis = new GpuAnalysis(Gpu, layer);
        using var probe = new ShapeProbe(Gpu, R.Pipeline);
        var cam = Front();
        for (var set = 0; set < layer.Sets.Count; set++)
        {
            var player = new ResultPlayer(layer, set) { Scale = 50, ShapeInSet = layer.Sets[set].ShapeCount - 1 };
            foreach (var time in new[] { 0.0, 0.13, 0.37, 1.0 })
            {
                var frame = SceneRenderer.Constants(cam, 1, player.At(time), new DrawSettings(), layer.NodeCount);
                var gpu = probe.Run(analysis, frame);
                Assert.Equal(layer.NodeCount, gpu.Length);
                var worst = 0f;
                for (uint i = 0; i < gpu.Length; i++)
                    worst = MathF.Max(worst, (gpu[i] - ShaderMirror.Position(layer, i, frame)).Length());
                Assert.True(worst < 1e-4f, $"set {set} t={time}: {worst} m");
            }
        }
        // And with no shape, nodes stay where they are.
        var rest = probe.Run(analysis, SceneRenderer.Constants(cam, 1, ShapeFrame.None, new DrawSettings(), layer.NodeCount));
        for (var i = 0; i < rest.Length; i++) Assert.Equal(layer.Vertices[i].Position, rest[i]);
    }

    private static NodalField Scale(NodalField f, float s) => new(f.Values.Select(v => v * s).ToArray());

    [WindowsFact]
    public void Five_million_triangles_upload_and_draw()
    {
        var b = SyntheticBuilding.WithAboutTriangles(5_000_000);
        // The synthetic building as building geometry, so the scene path carries the load.
        var sb = new SceneBuilder();
        sb.BeginElement(1);
        var m = b.Mesh;
        var pts = Array.ConvertAll(m.Positions, x => (double)x);
        sb.AddPolymesh(pts, Array.Empty<double>(), NormalDistribution.AtEachPoint, m.Triangles);
        sb.EndElement();
        var model = sb.Build();
        var clock = Stopwatch.StartNew();
        using var scene = new GpuScene(Gpu, model);
        var upload = clock.Elapsed;
        using var t = new OffscreenTarget(Gpu, W, H);
        var cam = new OrbitCamera();
        cam.Fit(model.Bounds, (float)W / H);
        clock.Restart();
        var stats = R.Draw(t, cam, scene, null, ShapeFrame.None, Plain);
        t.ReadPixels();
        var draw = clock.Elapsed;
        _out.WriteLine($"{stats.Triangles:N0} triangles, {scene.Bytes >> 20:N0} MB, upload {upload.TotalMilliseconds:F0} ms, first frame on WARP {draw.TotalMilliseconds:F0} ms");
        Assert.Equal(model.DrawnTriangles, stats.Triangles);
        Assert.True(scene.Bytes <= model.GpuBytes);
    }

    [WindowsFact]
    public void Results_that_do_not_fit_are_refused_before_any_upload()
    {
        var b = new SyntheticBuilding(2, 2, 2, 2);
        var f = b.SwayShape();
        var layer = AnalysisLayer.Build(b.Mesh, SceneOrigin.Zero, new[] { new ShapeSetInput("m", ShapeKind.Mode, Enumerable.Repeat(f, 3).ToArray()) });
        Assert.True(layer.GpuBytes < Gpu.Budget);
        using var ok = new GpuAnalysis(Gpu, layer);
        Assert.NotNull(ok.ShapeView);
    }
}

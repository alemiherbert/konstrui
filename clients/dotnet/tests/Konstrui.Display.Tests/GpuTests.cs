using Konstrui.Display.Gpu;

namespace Konstrui.Display.Tests;

public class GpuTests
{
    private static uint F(float v) => BitConverter.SingleToUInt32Bits(v);

    /// <summary>A probe vertex as a host might write it: position, optional normal, then colour, in a given byte order.</summary>
    private static uint[] Probe(bool normal, int r, int g, int b, int a, bool alphaInverted, bool colorFirst = false)
    {
        var (px, py, pz) = VertexLayout.ProbePosition;
        var (nx, ny, nz) = VertexLayout.ProbeNormal;
        var c = VertexLayout.ProbeColor;
        var fourth = alphaInverted ? (uint)(255 - c.Transparency) : c.Transparency;
        var color = ((uint)c.R << r) | ((uint)c.G << g) | ((uint)c.B << b) | (fourth << a);
        var w = new List<uint>();
        if (colorFirst) w.Add(color);
        w.AddRange(new[] { F(px), F(py), F(pz) });
        if (normal) w.AddRange(new[] { F(nx), F(ny), F(nz) });
        if (!colorFirst) w.Add(color);
        return w.ToArray();
    }

    [Theory]
    [InlineData(false, 0, 8, 16, 24, true)]   // RGBA bytes, alpha
    [InlineData(false, 16, 8, 0, 24, true)]   // BGRA (Direct3D ARGB word)
    [InlineData(true, 0, 8, 16, 24, false)]   // RGB + transparency
    [InlineData(true, 24, 16, 8, 0, true)]    // ABGR
    public void Layout_is_detected_and_packs_like_the_host(bool normal, int r, int g, int b, int a, bool inv)
    {
        var words = Probe(normal, r, g, b, a, inv);
        var l = VertexLayout.Detect(words, normal);
        Assert.NotNull(l);
        Assert.Equal(normal ? 7 : 4, l!.WordsPerVertex);
        Assert.Equal(0, l.PositionWord);
        Assert.Equal(normal ? 3 : -1, l.NormalWord);
        Assert.Equal(normal ? 6 : 3, l.ColorWord);
        var c = VertexLayout.ProbeColor;
        Assert.Equal(words[l.ColorWord], l.Pack(c.R, c.G, c.B, c.Transparency));
        // Opaque packs to full alpha (inverted) or zero transparency.
        var opaque = l.Pack(new Rgb(1, 2, 3));
        Assert.Equal(inv ? 255u : 0u, (opaque >> l.AlphaShift) & 0xFF);
    }

    [Fact]
    public void Colour_before_position_is_found_too()
    {
        var l = VertexLayout.Detect(Probe(false, 0, 8, 16, 24, true, colorFirst: true), false);
        Assert.NotNull(l);
        Assert.Equal((0, 1), (l!.ColorWord, l.PositionWord));
    }

    [Fact]
    public void Unexplained_probes_are_refused()
    {
        var good = Probe(false, 0, 8, 16, 24, true);
        Assert.Null(VertexLayout.Detect(good.Append(0u).ToArray(), false));       // extra word
        Assert.Null(VertexLayout.Detect(good[..3], false));                        // no colour
        var badPos = (uint[])good.Clone(); badPos[1] = F(9f);
        Assert.Null(VertexLayout.Detect(badPos, false));
        var badAlpha = (uint[])good.Clone(); badAlpha[3] = (badAlpha[3] & 0x00FFFFFF) | (77u << 24);
        Assert.Null(VertexLayout.Detect(badAlpha, false));
        var badColor = (uint[])good.Clone(); badColor[3] = 0;
        Assert.Null(VertexLayout.Detect(badColor, false));
        Assert.Null(VertexLayout.Detect(good, withNormal: true));                  // normal expected but missing
        Assert.Null(VertexLayout.Detect(Probe(true, 0, 8, 16, 24, true), false));  // normal present but not expected
    }

    [Fact]
    public void Raw_writer_puts_each_vertex_where_the_layout_says()
    {
        var l = VertexLayout.Detect(Probe(true, 16, 8, 0, 24, true), true)!;
        var positions = new float[] { 0, 0, 0, 1, 2, 3, 4, 5, 6 };
        var normals = new float[] { 0, 0, 1, 0, 1, 0, 1, 0, 0 };
        var colors = new[] { 10u, 20u, 30u };
        var chunk = new[] { 2, 0 };
        var dest = new uint[chunk.Length * l.WordsPerVertex];
        RawVertexWriter.Write(dest, l, chunk, positions, 2f, (100f, 0f, -1f), normals, colors);
        float At(int v, int w) => BitConverter.UInt32BitsToSingle(dest[v * 7 + w]);
        Assert.Equal((108f, 10f, 11f), (At(0, 0), At(0, 1), At(0, 2)));
        Assert.Equal((1f, 0f, 0f), (At(0, 3), At(0, 4), At(0, 5)));
        Assert.Equal(30u, dest[6]);
        Assert.Equal((100f, 0f, -1f), (At(1, 0), At(1, 1), At(1, 2)));
        Assert.Equal(10u, dest[13]);
    }

    [Fact]
    public void Raw_writer_matches_the_mesh_for_a_whole_building()
    {
        var sb = new SyntheticBuilding(3, 2, 3, 4);
        var m = sb.Mesh;
        var l = VertexLayout.Detect(Probe(false, 0, 8, 16, 24, true), false)!;
        var chunks = MeshChunker.Split(m.Triangles, 3, m.NodeCount, 500);
        var black = new[] { l.Pack(new Rgb(0, 0, 0)) };
        foreach (var c in chunks)
        {
            var dest = new uint[c.VertexCount * 4];
            RawVertexWriter.Write(dest, l, c.GlobalVertex, m.Positions, 1f, (0, 0, 0), ReadOnlySpan<float>.Empty, black);
            for (var v = 0; v < c.VertexCount; v++)
                for (var k = 0; k < 3; k++)
                    Assert.Equal(m.Positions[3 * c.GlobalVertex[v] + k], BitConverter.UInt32BitsToSingle(dest[4 * v + k]));
            Assert.All(Enumerable.Range(0, c.VertexCount), v => Assert.Equal(black[0], dest[4 * v + 3]));
        }
    }

    [Fact]
    public void Raw_writer_refuses_short_buffers_and_missing_data()
    {
        var l = VertexLayout.Detect(Probe(true, 0, 8, 16, 24, true), true)!;
        var pos = new float[6];
        Assert.Throws<ArgumentException>(() => RawVertexWriter.Write(new uint[7], l, new[] { 0, 1 }, pos, 1, (0, 0, 0), new float[6], new[] { 1u }));
        Assert.Throws<ArgumentException>(() => RawVertexWriter.Write(new uint[14], l, new[] { 0, 1 }, pos, 1, (0, 0, 0), ReadOnlySpan<float>.Empty, new[] { 1u }));
        Assert.Throws<ArgumentException>(() => RawVertexWriter.Write(new uint[14], l, new[] { 0, 1 }, pos, 1, (0, 0, 0), new float[6], ReadOnlySpan<uint>.Empty));
    }

    [Fact]
    public void Index_writer_keeps_16_bit_indices()
    {
        var dest = new ushort[4];
        RawVertexWriter.WriteIndices(dest, new[] { 0, 65_535, 7 });
        Assert.Equal(new ushort[] { 0, 65_535, 7, 0 }, dest);
        Assert.Throws<ArgumentException>(() => RawVertexWriter.WriteIndices(dest, new[] { 65_536 }));
        Assert.Throws<ArgumentException>(() => RawVertexWriter.WriteIndices(new ushort[1], new[] { 1, 2 }));
    }

    [Fact]
    public unsafe void Raw_memory_views_work_over_pinned_memory()
    {
        var words = new uint[8];
        fixed (uint* p = words)
        {
            var span = RawVertexWriter.Words((IntPtr)p, 8);
            span[5] = 42;
            var shorts = RawVertexWriter.Shorts((IntPtr)p, 16);
            shorts[0] = 7;
        }
        Assert.Equal(42u, words[5]);
        Assert.Equal(7u, words[0] & 0xFFFF);
        Assert.Throws<ArgumentException>(() => RawVertexWriter.Words(IntPtr.Zero, 1).Length);
    }

    [Fact]
    public void Timing_summary_percentiles()
    {
        var s = TimingSummary.Of(new[] { 5.0, 1, 2, 3, 4, double.NaN, double.PositiveInfinity });
        Assert.Equal(5, s.Count);
        Assert.Equal(3, s.Median);
        Assert.Equal(4.8, s.P95, 10);
        Assert.Equal(5, s.Max);
        Assert.Equal(3, s.Mean);
        Assert.Equal(1000.0 / 3, s.PerSecond, 10);
        Assert.Equal(0, TimingSummary.Of(Array.Empty<double>()).Count);
        Assert.True(double.IsNaN(TimingSummary.Empty.PerSecond));
        Assert.Equal(7, TimingSummary.Of(new[] { 7.0 }).P95);
    }

    [Fact]
    public void Bench_plan_covers_every_size_and_mode()
    {
        var p = new BenchPlan();
        var cases = p.Cases();
        // Every size in every mode, the two lean modes twice (once per shape), except the two
        // per-vertex stream modes at 5 million triangles.
        Assert.Equal(BenchPlan.DefaultSizes.Length * (Enum.GetValues<FillMode>().Length + 2) - 2, cases.Count);
        Assert.Equal(new[] { FillMode.Static, FillMode.RawRefill, FillMode.RawRefillShaded, FillMode.Preuploaded,
                FillMode.RawRefillParallel, FillMode.RefillLean, FillMode.RefillLean, FillMode.PreuploadedLean, FillMode.PreuploadedLean },
            cases.Where(c => c.TargetTriangles == 5_000_000).Select(c => c.Mode));
        Assert.Equal(11, cases.Count(c => c.TargetTriangles == 500_000));
        Assert.Equal(cases.Count, cases.Distinct().Count());
        Assert.Equal(new BenchCase(2_000, FillMode.Static), cases[0]);
        Assert.True(BenchPlan.RefillsEveryFrame(FillMode.RawRefillShaded));
        Assert.False(BenchPlan.RefillsEveryFrame(FillMode.Preuploaded));
        Assert.True(BenchPlan.Shaded(FillMode.StreamRefillShaded));
        Assert.True(BenchPlan.Raw(FillMode.Preuploaded));
        Assert.True(BenchPlan.Raw(FillMode.Static));
        Assert.False(BenchPlan.Raw(FillMode.StreamRefill));
        Assert.True(BenchPlan.RefillsEveryFrame(FillMode.RefillLean));
        Assert.True(BenchPlan.Preuploads(FillMode.PreuploadedLean));
        Assert.False(BenchPlan.Preuploads(FillMode.RefillLean));
        Assert.True(BenchPlan.FillsInParallel(FillMode.RawRefillParallel));
        Assert.False(BenchPlan.FillsInParallel(FillMode.RawRefill));
        Assert.False(BenchPlan.Shaded(FillMode.PreuploadedLean));
        Assert.False(BenchPlan.Raw(FillMode.StreamRefillShaded));
    }

    [Fact]
    public void Live_fps_counts_screen_updates_not_draws()
    {
        var f = new LiveFps(1000);
        // A new scene's first update (which builds the buffers) only starts the clock.
        f.Draw(1, 900, 800, "View3D");
        Assert.Null(f.ScreenUpdate(1, 5_000));
        LiveFpsSample? s = null;
        for (var i = 1; i <= 20; i++)
        {
            Assert.Null(s);
            f.Draw(1, 4, 3, "View3D");
            f.Draw(1, 2, 1, "View3D");
            s = f.ScreenUpdate(1, 5_000 + i * 50);
        }
        Assert.NotNull(s);
        Assert.Equal(20, s!.ScreenFps, 6);
        Assert.Equal(40, s.DrawsPerSecond, 6);
        Assert.Equal(3, s.DrawMs, 6);
        Assert.Equal(2, s.FillMs, 6);
        Assert.Equal("14:05:09    20.0 fps    5,068,800 triangles  RawRefill           draw     3.0 ms  fill     2.0 ms  View3D",
            s.Line(new DateTime(2026, 12, 27, 14, 5, 9), 5_068_800, FillMode.RawRefill));

        // Updates slower than the window each give their own line; a new scene starts again.
        f.Draw(1, 1, 0, "View3D");
        Assert.Equal(0.5, f.ScreenUpdate(1, 8_000)!.ScreenFps, 6);
        f.Draw(2, 1, 0, "View3D");
        Assert.Null(f.ScreenUpdate(1, 20_000)); // a late refresh of the old scene
        Assert.Null(f.ScreenUpdate(2, 20_000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiveFps(0));
    }

    [Fact]
    public void Live_fps_ignores_refreshes_that_drew_nothing()
    {
        // Seen in Revit at 5 million triangles: thousands of refreshes a second returned without
        // drawing while Revit's drawing thread was busy, and were logged as 2812.6 fps.
        var f = new LiveFps(1000);
        for (var t = 0; t < 58_000; t += 10) Assert.Null(f.ScreenUpdate(7, t)); // the mesh is still loading
        f.Draw(7, 58_449, 392, "View3D");
        Assert.Null(f.ScreenUpdate(7, 58_500)); // the first drawn update starts the clock
        for (var i = 1; i <= 2_800; i++) Assert.Null(f.ScreenUpdate(7, 58_500 + i * 0.35));
        f.Draw(7, 80, 79, "View3D");
        var s = f.ScreenUpdate(7, 59_500)!;
        Assert.Equal(1, s.ScreenFps, 6);
        Assert.Equal(80, s.DrawMs, 6); // the load is not averaged in
    }

    [Fact]
    public void Preupload_frames_fit_the_budget()
    {
        var p = new BenchPlan { PreuploadBudgetBytes = 100L << 20, PreuploadFramesPerCycle = 24 };
        Assert.Equal(24, p.PreuploadFrames(10_000, 4));             // 160 kB per frame
        Assert.Equal(6, p.PreuploadFrames(1_000_000, 4));           // 16 MB per frame -> 6 fit in 100 MB
        Assert.Equal(0, p.PreuploadFrames(10_000_000, 4));          // 160 MB per frame
        Assert.Equal(0, p.PreuploadFrames(0, 4));
    }

    [Fact]
    public void Case_recorder_summarises_and_writes_csv()
    {
        var r = new CaseRecorder(new BenchCase(20_000, FillMode.RawRefill)) { Triangles = 19_200, Nodes = 9_000, Chunks = 1, UploadMs = 3.5 };
        for (var i = 0; i < 11; i++) r.Frame(i * 20.0, 4.0, 1.0, i % 2 == 0 ? "View3D" : "ViewPlan");
        Assert.True(double.IsNaN(r.ScreenFps));
        for (var i = 0; i < 5; i++) r.Refresh(0.5, 100 + i * 40.0); // 5 updates, 40 ms apart, while draws were 20 ms apart
        Assert.Equal(25, r.ScreenFps, 6);
        r.Notes.Add("has \"quotes\"");
        Assert.Equal(11, r.Frames);
        Assert.Equal(10, r.Intervals.Count);
        Assert.Equal(50, r.Interval.PerSecond, 6);
        var row = r.CsvRow();
        Assert.StartsWith("20000,RawRefill,Sway,19200,9000,1,11,25,50,20,20,4,4,1,1,0.5,3.5,0,,", row);
        Assert.EndsWith(",\"View3D ViewPlan\",\"has \"\"quotes\"\"\"", row);
        Assert.Equal(CaseRecorder.CsvHeader.Split(',').Length, row.Split(',').Length);
    }
}

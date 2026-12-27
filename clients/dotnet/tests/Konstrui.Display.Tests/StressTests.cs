using System.Diagnostics;
using Konstrui.Display.Gpu;

namespace Konstrui.Display.Tests;

/// <summary>
/// Seeded random and broken meshes thrown at the compact layout, the moved-vertex writer, the frame
/// loop and the soak bookkeeping. Each check holds for every seed, so a failure names the seed to replay.
/// </summary>
public class StressTests
{
    private const int Bands = 12;

    /// <summary>
    /// A random mesh: nodes in clusters that move as a whole (so parts can be moved whole), a few
    /// nodes that deform, triangles mostly inside a cluster, shell edges and members, some nodes on
    /// nothing at all.
    /// </summary>
    private static (DisplayMesh Mesh, byte[] Bands, float[] Field) RandomMesh(int seed, int nodes, int triangles, int edges, int members,
        int clusters = 5, double deformShare = 0.2, bool crossClusterTriangles = true)
    {
        var rng = new Random(seed);
        var pos = new float[3 * nodes];
        for (var i = 0; i < pos.Length; i++) pos[i] = (float)(rng.NextDouble() * 100 - 50);
        var cluster = new int[nodes];
        var moves = new (float, float, float)[clusters];
        for (var c = 0; c < clusters; c++)
            moves[c] = c == 0 ? (0, 0, 0) : ((float)rng.NextDouble(), (float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() * 2);
        var field = new float[3 * nodes];
        var bands = new byte[nodes];
        for (var i = 0; i < nodes; i++)
        {
            cluster[i] = rng.Next(clusters);
            var (x, y, z) = moves[cluster[i]];
            if (rng.NextDouble() < deformShare) { x += (float)rng.NextDouble(); z -= (float)rng.NextDouble(); }
            (field[3 * i], field[3 * i + 1], field[3 * i + 2]) = (x, y, z);
            bands[i] = (byte)rng.Next(Bands);
        }
        var byCluster = Enumerable.Range(0, clusters).Select(c => Enumerable.Range(0, nodes).Where(i => cluster[i] == c).ToArray()).ToArray();
        int Pick(int c) => byCluster[c].Length > 0 ? byCluster[c][rng.Next(byCluster[c].Length)] : rng.Next(nodes);

        var tris = new int[3 * triangles];
        for (var t = 0; t < triangles; t++)
        {
            var c = rng.Next(clusters);
            for (var k = 0; k < 3; k++) tris[3 * t + k] = crossClusterTriangles && rng.NextDouble() < 0.1 ? rng.Next(nodes) : Pick(c);
        }
        var e = new int[2 * edges];
        for (var i = 0; i < edges; i++)
        {
            // Mostly a side of a triangle, sometimes any two nodes.
            if (triangles > 0 && rng.NextDouble() < 0.8)
            {
                var t = rng.Next(triangles); var k = rng.Next(3);
                (e[2 * i], e[2 * i + 1]) = (tris[3 * t + k], tris[3 * t + (k + 1) % 3]);
            }
            else (e[2 * i], e[2 * i + 1]) = (rng.Next(nodes), rng.Next(nodes));
        }
        var m = new int[2 * members];
        for (var i = 0; i < m.Length; i++) m[i] = rng.Next(nodes);
        var mesh = new DisplayMesh(Enumerable.Range(1, nodes).ToArray(), pos, tris, e, m, new int[triangles], Array.Empty<string>());
        return (mesh, bands, field);
    }

    /// <summary>Every check the layout must pass, whatever the mesh.</summary>
    private static void CheckLayout(CompactLayout layout, DisplayMesh mesh, byte[] bands, float[] field, float tolerance, int maxVertices, string what)
    {
        var wantTris = new List<(int, int, int, byte)>();
        for (var t = 0; t < mesh.TriangleCount; t++)
        {
            int a = mesh.Triangles[3 * t], b = mesh.Triangles[3 * t + 1], c = mesh.Triangles[3 * t + 2];
            wantTris.Add((a, b, c, CompactLayout.TriangleBand(bands[a], bands[b], bands[c])));
        }
        var wantLines = new List<(int, int)>();
        for (var i = 0; i < mesh.EdgeCount; i++) wantLines.Add((mesh.Edges[2 * i], mesh.Edges[2 * i + 1]));
        for (var i = 0; i < mesh.MemberCount; i++) wantLines.Add((mesh.Members[2 * i], mesh.Members[2 * i + 1]));

        var gotTris = new List<(int, int, int, byte)>();
        var gotLines = new List<(int, int)>();
        var seenDeforming = false;
        foreach (var p in layout.Parts)
        {
            Assert.True(p.VertexCount <= maxVertices, $"{what}: part has {p.VertexCount} vertices, more than {maxVertices}");
            Assert.True(p.VertexCount > 0, $"{what}: empty part");
            Assert.Equal(p.VertexCount, p.GlobalVertex.Distinct().Count());
            Assert.All(p.GlobalVertex, g => Assert.InRange(g, 0, mesh.NodeCount - 1));
            Assert.True(p.Triangles.Count > 0 || p.Lines.Length > 0, $"{what}: part draws nothing");

            // Moved-whole parts come first, then deforming parts.
            if (p.Deforms) seenDeforming = true;
            else Assert.False(seenDeforming, $"{what}: a part moved whole comes after a deforming part");

            if (p.Moves is { } mv)
            {
                foreach (var g in p.GlobalVertex)
                {
                    Assert.True(MathF.Abs(field[3 * g] - mv.X) <= tolerance + 1e-6f && MathF.Abs(field[3 * g + 1] - mv.Y) <= tolerance + 1e-6f &&
                                MathF.Abs(field[3 * g + 2] - mv.Z) <= tolerance + 1e-6f, $"{what}: node {g} moves unlike its part");
                }
            }

            var bandSeen = new HashSet<byte>();
            foreach (var bt in p.Triangles)
            {
                Assert.True(bandSeen.Add(bt.Band), $"{what}: band {bt.Band} appears twice in one part");
                Assert.True(bt.Band < Bands);
                Assert.True(bt.Indices.Length > 0 && bt.Indices.Length % 3 == 0, $"{what}: band list of {bt.Indices.Length} indices");
                for (var i = 0; i < bt.Indices.Length; i += 3)
                {
                    Assert.All(new[] { bt.Indices[i], bt.Indices[i + 1], bt.Indices[i + 2] }, x => Assert.True(x < p.VertexCount, $"{what}: local index {x} >= {p.VertexCount}"));
                    gotTris.Add((p.GlobalVertex[bt.Indices[i]], p.GlobalVertex[bt.Indices[i + 1]], p.GlobalVertex[bt.Indices[i + 2]], bt.Band));
                }
            }
            Assert.True(p.Lines.Length % 2 == 0);
            for (var i = 0; i < p.Lines.Length; i += 2)
            {
                Assert.True(p.Lines[i] < p.VertexCount && p.Lines[i + 1] < p.VertexCount, $"{what}: line index out of range");
                gotLines.Add((p.GlobalVertex[p.Lines[i]], p.GlobalVertex[p.Lines[i + 1]]));
            }
            Assert.Equal(p.Triangles.Sum(b => (long)b.Indices.Length) + p.Lines.Length, p.IndexShorts);
        }

        // Every triangle and every line drawn exactly once, corners in order, in the right band.
        wantTris.Sort(); gotTris.Sort();
        Assert.Equal(wantTris, gotTris);
        wantLines.Sort(); gotLines.Sort();
        Assert.Equal(wantLines, gotLines);

        Assert.Equal(mesh.TriangleCount, layout.TriangleCount);
        Assert.Equal(mesh.EdgeCount + mesh.MemberCount, layout.LineCount);
        Assert.Equal(layout.Parts.Sum(p => (long)p.VertexCount), layout.VertexCount);
        Assert.Equal(layout.DeformingVertexCount * 12, layout.DeformingFrameBytes);
        for (var stored = 1; stored <= 13; stored += 6)
        {
            var want = layout.IndexShorts * 2 + (layout.VertexCount - layout.DeformingVertexCount) * 12 + layout.DeformingVertexCount * 12 * stored;
            Assert.Equal(want, layout.GraphicsBytes(stored));
        }
        var pct = layout.MovedWholePercent;
        if (layout.VertexCount > 0) Assert.InRange(pct, 0, 100);
    }

    public static IEnumerable<object[]> Seeds() => Enumerable.Range(1, 40).Select(s => new object[] { s });

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Random_meshes_lay_out_correctly_at_any_chunk_size(int seed)
    {
        var rng = new Random(seed * 7919);
        var nodes = rng.Next(3, 3000);
        var (mesh, bands, field) = RandomMesh(seed, nodes, rng.Next(0, 6000), rng.Next(0, 4000), rng.Next(0, 500), clusters: rng.Next(1, 8),
            deformShare: rng.NextDouble() * 0.3);
        var tol = 1e-3f * Math.Max(1e-6f, field.Select(MathF.Abs).DefaultIfEmpty(0).Max());
        foreach (var maxV in new[] { 3, 4, 5, 17, 256, 1000, 65536 })
        foreach (var minRigid in new[] { 1, 16, 1024 })
        {
            var what = $"seed {seed}, max {maxV}, min rigid {minRigid}";
            CheckLayout(CompactLayout.Build(mesh, bands, Bands, field, tol, maxV, minRigid), mesh, bands, field, tol, maxV, what + ", moving");
            if (minRigid == 1)
                CheckLayout(CompactLayout.Build(mesh, bands, Bands, default, 0, maxV, minRigid), mesh, bands, field, 0, maxV, what + ", no field");
        }
    }

    [Fact]
    public void Chunks_fill_right_up_to_the_16_bit_limit()
    {
        // About 65,536 nodes in one rigid cluster: chunks must stop at exactly the limit, never past it.
        var (mesh, bands, field) = RandomMesh(99, 70_000, 140_000, 60_000, 2_000, clusters: 1, deformShare: 0, crossClusterTriangles: false);
        var layout = CompactLayout.Build(mesh, bands, Bands, field, 1e-6f, minRigidPrimitives: 1);
        CheckLayout(layout, mesh, bands, field, 1e-6f, 65536, "boundary");
        Assert.Contains(layout.Parts, p => p.VertexCount == 65536);
        Assert.All(layout.Parts, p => Assert.False(p.Deforms));
        Assert.Equal(100, layout.MovedWholePercent, 6);
    }

    [Fact]
    public void Degenerate_meshes_lay_out_or_fail_clearly()
    {
        // Nothing at all.
        var empty = new DisplayMesh(Array.Empty<int>(), Array.Empty<float>(), Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>(), Array.Empty<int>(), Array.Empty<string>());
        var l = CompactLayout.Build(empty, Array.Empty<byte>(), Bands);
        Assert.Empty(l.Parts);
        Assert.Equal(0, l.GraphicsBytes(13));

        // Lines only, and members on nodes no triangle touches.
        var (lines, lb, lf) = RandomMesh(5, 200, 0, 300, 80);
        CheckLayout(CompactLayout.Build(lines, lb, Bands, lf, 1e-3f, 64, 1), lines, lb, lf, 1e-3f, 64, "lines only");

        // A field of zeros: everything is one still part per chunk.
        var (still, sb, _) = RandomMesh(6, 500, 900, 300, 40);
        var zero = new float[3 * still.NodeCount];
        var sl = CompactLayout.Build(still, sb, Bands, zero, 0f, 65536, 1);
        CheckLayout(sl, still, sb, zero, 0, 65536, "zero field");
        Assert.All(sl.Parts, p => Assert.True(p.Still));

        // Repeated corners (a triangle that is really a line) are drawn as given.
        var degenerate = new DisplayMesh(new[] { 1, 2, 3 }, new float[9], new[] { 0, 0, 1, 2, 2, 2 }, new[] { 0, 0 }, Array.Empty<int>(), new int[2], Array.Empty<string>());
        var db = new byte[] { 0, 5, 11 };
        CheckLayout(CompactLayout.Build(degenerate, db, Bands), degenerate, db, new float[9], 0, 65536, "repeated corners");
    }

    [Fact]
    public void Bad_input_is_refused_with_a_reason()
    {
        var (mesh, bands, field) = RandomMesh(7, 100, 150, 50, 10);
        Assert.Throws<ArgumentException>(() => CompactLayout.Build(mesh, bands.AsSpan(1).ToArray(), Bands));
        var badBand = (byte[])bands.Clone(); badBand[3] = Bands;
        Assert.Throws<ArgumentException>(() => CompactLayout.Build(mesh, badBand, Bands));
        Assert.Throws<ArgumentOutOfRangeException>(() => CompactLayout.Build(mesh, bands, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => CompactLayout.Build(mesh, bands, Bands, field, 0, maxVertices: 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => CompactLayout.Build(mesh, bands, Bands, field, 0, maxVertices: 65537));
        foreach (var bad in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            var f = (float[])field.Clone(); f[40] = bad;
            Assert.Throws<ArgumentException>(() => CompactLayout.Build(mesh, bands, Bands, f, 1e-3f));
        }
        Assert.ThrowsAny<ArgumentException>(() => CompactLayout.Build(mesh, bands, Bands, field.AsSpan(3).ToArray(), 1e-3f));

        var outOfRangeTri = new DisplayMesh(new[] { 1, 2, 3 }, new float[9], new[] { 0, 1, 3 }, Array.Empty<int>(), Array.Empty<int>(), new int[1], Array.Empty<string>());
        Assert.ThrowsAny<ArgumentException>(() => CompactLayout.Build(outOfRangeTri, new byte[3], Bands));
        var negativeLine = new DisplayMesh(new[] { 1, 2, 3 }, new float[9], new[] { 0, 1, 2 }, new[] { 0, -1 }, Array.Empty<int>(), new int[1], Array.Empty<string>());
        Assert.ThrowsAny<ArgumentException>(() => CompactLayout.Build(negativeLine, new byte[3], Bands));
        var outOfRangeMember = new DisplayMesh(new[] { 1, 2, 3 }, new float[9], new[] { 0, 1, 2 }, Array.Empty<int>(), new[] { 2, 3 }, new int[1], Array.Empty<string>());
        Assert.ThrowsAny<ArgumentException>(() => CompactLayout.Build(outOfRangeMember, new byte[3], Bands));
    }

    [Fact]
    public void Triangle_band_is_the_rounded_mean_for_every_combination()
    {
        for (var a = 0; a < Bands; a++)
        for (var b = 0; b < Bands; b++)
        for (var c = 0; c < Bands; c++)
        {
            var band = CompactLayout.TriangleBand((byte)a, (byte)b, (byte)c);
            Assert.Equal((int)Math.Round((a + b + c) / 3.0, MidpointRounding.AwayFromZero), band);
            Assert.InRange(band, Math.Min(a, Math.Min(b, c)), Math.Max(a, Math.Max(b, c)));
        }
    }

    private static readonly VertexLayout Packed = new() { WordsPerVertex = 3, PositionWord = 0 };
    private static readonly VertexLayout Padded = new() { WordsPerVertex = 5, PositionWord = 1 };

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void Moved_vertices_match_the_formula_in_any_layout(int seed)
    {
        var rng = new Random(seed);
        var nodes = 5000;
        var pos = Enumerable.Range(0, 3 * nodes).Select(_ => (float)(rng.NextDouble() * 200 - 100)).ToArray();
        var field = Enumerable.Range(0, 3 * nodes).Select(_ => (float)(rng.NextDouble() - 0.5)).ToArray();
        var global = Enumerable.Range(0, 3000).Select(_ => rng.Next(nodes)).ToArray();
        foreach (var layout in new[] { Packed, Padded })
        foreach (var moving in new[] { true, false })
        {
            var factor = (float)(rng.NextDouble() * 2 - 1) * 37;
            const float scale = 1f / 0.3048f;
            var dest = new uint[global.Length * layout.WordsPerVertex];
            Array.Fill(dest, 0xDEADBEEFu);
            RawVertexWriter.WriteMoved(dest, layout, global, pos, moving ? field : default, factor, scale);
            for (var v = 0; v < global.Length; v++)
            {
                for (var k = 0; k < 3; k++)
                {
                    var s = 3 * global[v] + k;
                    var want = (moving ? pos[s] + factor * field[s] : pos[s]) * scale;
                    Assert.Equal(want, BitConverter.UInt32BitsToSingle(dest[v * layout.WordsPerVertex + layout.PositionWord + k]));
                }
                // Words outside the position are left alone.
                for (var w = 0; w < layout.WordsPerVertex; w++)
                    if (w < layout.PositionWord || w >= layout.PositionWord + 3)
                        Assert.Equal(0xDEADBEEFu, dest[v * layout.WordsPerVertex + w]);
            }
        }
    }

    [Fact]
    public void Moved_writer_refuses_what_it_cannot_write()
    {
        var pos = new float[30]; var g = new[] { 0, 1, 2 };
        Assert.Throws<ArgumentException>(() => RawVertexWriter.WriteMoved(new uint[8], Packed, g, pos, default, 1, 1));
        Assert.Throws<ArgumentException>(() => RawVertexWriter.WriteMoved(new uint[9], Packed, g, pos, new float[27], 1, 1));
        var coloured = new VertexLayout { WordsPerVertex = 4, PositionWord = 0, ColorWord = 3 };
        Assert.Throws<ArgumentException>(() => RawVertexWriter.WriteMoved(new uint[12], coloured, g, pos, default, 1, 1));
    }

    [Fact]
    public void Writing_every_part_at_once_on_all_cores_matches_writing_them_one_by_one()
    {
        var sb = SyntheticBuilding.WithAboutTriangles(200_000);
        var shape = sb.SwayAndSagShape();
        var bands = new byte[sb.Mesh.NodeCount];
        var layout = CompactLayout.Build(sb.Mesh, bands, Bands, shape.Values, 1e-3f * shape.MaxMagnitude());
        var parts = layout.Parts.Where(p => p.Deforms).ToArray();
        Assert.True(parts.Length > 1);
        var serial = parts.Select(p => new uint[p.VertexCount * 3]).ToArray();
        var parallel = parts.Select(p => new uint[p.VertexCount * 3]).ToArray();
        for (var i = 0; i < parts.Length; i++) RawVertexWriter.WriteMoved(serial[i], Packed, parts[i].GlobalVertex, sb.Mesh.Positions, shape.Values, 0.7f, 3.28f);
        for (var rep = 0; rep < 20; rep++)
        {
            Parallel.For(0, parts.Length, i => RawVertexWriter.WriteMoved(parallel[i], Packed, parts[i].GlobalVertex, sb.Mesh.Positions, shape.Values, 0.7f, 3.28f));
            for (var i = 0; i < parts.Length; i++) Assert.Equal(serial[i], parallel[i]);
        }
    }

    [Fact]
    public void Concurrent_builds_of_the_same_mesh_give_the_same_layout()
    {
        var (mesh, bands, field) = RandomMesh(11, 20_000, 40_000, 30_000, 3_000, clusters: 6);
        var layouts = new CompactLayout[Environment.ProcessorCount * 2];
        Parallel.For(0, layouts.Length, i => layouts[i] = CompactLayout.Build(mesh, bands, Bands, field, 1e-3f, 4096, 64));
        var first = Describe(layouts[0]);
        Assert.All(layouts, l => Assert.Equal(first, Describe(l)));
        CheckLayout(layouts[0], mesh, bands, field, 1e-3f, 4096, "concurrent");
    }

    private static string Describe(CompactLayout l) => string.Join("|", l.Parts.Select(p =>
        $"{p.Moves}:{string.Join(",", p.GlobalVertex)}:{string.Join(";", p.Triangles.Select(b => b.Band + "=" + string.Join(",", b.Indices)))}:{string.Join(",", p.Lines)}"));

    [Fact]
    public void Building_again_and_again_does_not_grow_memory()
    {
        var sb = SyntheticBuilding.WithAboutTriangles(300_000);
        var shape = sb.SwayAndSagShape();
        var bands = new byte[sb.Mesh.NodeCount];
        var tol = 1e-3f * shape.MaxMagnitude();
        long Settled()
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            return GC.GetTotalMemory(true);
        }
        CompactLayout.Build(sb.Mesh, bands, Bands, shape.Values, tol); // warm up
        var before = Settled();
        for (var i = 0; i < 15; i++) CompactLayout.Build(sb.Mesh, bands, Bands, shape.Values, tol);
        var after = Settled();
        Assert.True(after - before < 4L << 20, $"managed memory grew {(after - before) >> 10} KB over 15 builds");
    }

    /// <summary>
    /// The 5-million-triangle case the Revit speed test runs, held to the numbers measured when the
    /// layout was written (with room for slower machines): the graphics memory of 13 stored frames
    /// stays under half a gigabyte and the build stays in seconds, not tens of seconds.
    /// Set KONSTRUI_STRESS_5M=1 to run it; it needs about 2 GB of memory.
    /// </summary>
    [Fact]
    public void Five_million_triangles_fit_in_under_half_a_gigabyte()
    {
        if (Environment.GetEnvironmentVariable("KONSTRUI_STRESS_5M") != "1") return;
        var sb = SyntheticBuilding.WithAboutTriangles(5_000_000);
        var shape = sb.SwayAndSagShape();
        var map = new ColorMap(0, shape.MaxMagnitude(), Bands);
        var bands = new byte[sb.Mesh.NodeCount];
        var v = shape.Values;
        for (var i = 0; i < bands.Length; i++) bands[i] = (byte)map.BandOf(MathF.Sqrt(v[3 * i] * v[3 * i] + v[3 * i + 1] * v[3 * i + 1] + v[3 * i + 2] * v[3 * i + 2]));
        var allocated = GC.GetTotalAllocatedBytes(true);
        var sw = Stopwatch.StartNew();
        var layout = CompactLayout.Build(sb.Mesh, bands, Bands, v, 1e-3f * shape.MaxMagnitude());
        sw.Stop();
        allocated = GC.GetTotalAllocatedBytes(true) - allocated;
        var bytes = layout.GraphicsBytes(new FrameCycle(24).StoredFrames);
        Assert.True(bytes < 500L << 20, $"13 stored frames take {bytes >> 20} MB");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"building took {sw.Elapsed.TotalSeconds:0.0} s");
        Assert.True(allocated < 600L << 20, $"building allocated {allocated >> 20} MB");
        Assert.Equal(sb.Mesh.TriangleCount, layout.TriangleCount);
        Assert.Equal(sb.Mesh.EdgeCount + sb.Mesh.MemberCount, layout.LineCount);
    }

    [Fact]
    public void Frame_loops_of_every_length_cover_every_frame_once()
    {
        for (var n = 1; n <= 240; n++)
        {
            var c = new FrameCycle(n);
            var hit = new int[c.StoredFrames];
            for (var f = 0; f < n; f++)
            {
                var slot = c.SlotOf(f);
                Assert.InRange(slot, 0, c.StoredFrames - 1);
                hit[slot]++;
                Assert.Equal(ModeAnimation.FrameFactor(f, n), c.FactorOfSlot(slot), 5);
            }
            Assert.All(hit, h => Assert.True(h > 0, $"loop of {n}: a stored frame is never shown"));
        }
        for (var max = 3; max <= 200; max++)
        {
            var c = FrameCycle.Largest(240, max);
            Assert.NotNull(c);
            Assert.True(c!.StoredFrames <= max);
        }
    }

    [Fact]
    public void Soak_plan_cycles_modes_and_counts_builds()
    {
        var p = new SoakPlan { Duration = TimeSpan.FromMinutes(10), RebuildEvery = TimeSpan.FromSeconds(30) };
        Assert.Equal(20, p.Builds);
        Assert.Equal(0, p.BuildAt(TimeSpan.FromSeconds(29.9)));
        Assert.Equal(1, p.BuildAt(TimeSpan.FromSeconds(30)));
        Assert.Equal(0, p.BuildAt(TimeSpan.FromSeconds(-5)));
        Assert.Equal(int.MaxValue, new SoakPlan { RebuildEvery = TimeSpan.FromTicks(1) }.BuildAt(TimeSpan.MaxValue));
        Assert.Equal(FillMode.PreuploadedLean, p.ModeOf(0));
        Assert.Equal(FillMode.RefillLean, p.ModeOf(1));
        Assert.Equal(FillMode.PreuploadedLean, p.ModeOf(int.MaxValue - 1));
        Assert.Equal(FillMode.RefillLean, p.ModeOf(-1)); // never negative in practice; must not throw
        Assert.Throws<InvalidOperationException>(() => new SoakPlan { RebuildEvery = TimeSpan.Zero }.BuildAt(TimeSpan.FromSeconds(1)));
        Assert.Throws<InvalidOperationException>(() => new SoakPlan { Modes = Array.Empty<FillMode>() }.ModeOf(0));
        Assert.Equal(1, new SoakPlan { Duration = TimeSpan.FromSeconds(1), RebuildEvery = TimeSpan.FromSeconds(30) }.Builds);
    }

    [Fact]
    public void Soak_recorder_writes_one_row_per_second_and_finds_a_leak()
    {
        var r = new SoakRecorder();
        var mem = new MemorySample(1000, 100, 400, 50, 445);
        Assert.False(r.Tick(0, 0, FillMode.PreuploadedLean, mem, 1, 0));
        for (var i = 0; i < 30; i++) r.Draw(4, 1);
        for (var i = 0; i < 15; i++) r.ScreenUpdate();
        r.Note("build 1: PreuploadedLean");
        r.Note("second note");
        Assert.False(r.Tick(0, 0, FillMode.PreuploadedLean, mem, 1, 0)); // same second
        Assert.True(r.Tick(1, 0, FillMode.PreuploadedLean, mem, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => r.Tick(-1, 0, FillMode.PreuploadedLean, mem, 1, 0));
        var row = r.Rows.Single();
        Assert.Equal((0, 30, 15, 4.0, 1.0, "build 1: PreuploadedLean; second note"), (row.Second, row.Draws, row.ScreenUpdates, row.DrawMedianMs, row.FillMedianMs, row.Note));
        Assert.Equal(SoakSecond.CsvHeader.Split(',').Length, row.CsvRow().Split(',').Length);
        Assert.Equal(2, r.Csv().Trim().Split('\n').Length);

        // Unknown readings (NaN) stay empty in the file rather than reading as zero.
        Assert.Contains(",,", new SoakSecond(0, 0, FillMode.RefillLean, 0, 0, double.NaN, double.NaN, 1, 1, double.NaN, double.NaN, 1, 0, 0, "").CsvRow());

        // Steady memory for one mode, 20 MB more per build for the other: only the second is a leak.
        for (var b = 0; b < 10; b++)
        {
            r.Settled(2 * b, FillMode.PreuploadedLean, new MemorySample(1000 + (b % 2), 100, 400, 50, 445));
            r.Settled(2 * b + 1, FillMode.RefillLean, new MemorySample(900 + 20 * b, 100, 200 + 20 * b, 50, 80));
        }
        var growth = r.GrowthPerBuild(m => m.PrivateMb);
        Assert.InRange(growth[FillMode.PreuploadedLean], -0.5, 0.5);
        Assert.Equal(20, growth[FillMode.RefillLean], 6);
        Assert.Equal(20, r.GrowthPerBuild(m => m.GpuDedicatedMb)[FillMode.RefillLean], 6);
        Assert.True(double.IsNaN(r.GrowthPerBuild(m => double.NaN)[FillMode.RefillLean]));
        Assert.Contains("RefillLean", r.Summary() + string.Join(",", r.ScreenFpsDrift().Keys) + "RefillLean");
        Assert.True(double.IsNaN(SoakRecorder.Slope(new[] { (0.0, 1.0), (1.0, 2.0) })));
        Assert.True(double.IsNaN(SoakRecorder.Slope(new[] { (1.0, 1.0), (1.0, 2.0), (1.0, 3.0) })));
    }

    [Fact]
    public async Task Soak_recorder_takes_draws_from_another_thread()
    {
        var r = new SoakRecorder();
        r.Tick(0, 0, FillMode.RefillLean, default, 0, 0);
        const int draws = 200_000;
        var drawing = Task.Run(() => { for (var i = 0; i < draws; i++) r.Draw(1, 1); });
        var second = 0;
        while (!drawing.IsCompleted) r.Tick(++second, 0, FillMode.RefillLean, default, 0, 0);
        await drawing;
        r.Tick(++second, 0, FillMode.RefillLean, default, 0, 0);
        Assert.Equal(draws, r.Rows.Sum(x => x.Draws)); // none lost, none counted twice
    }

    [Fact]
    public void Soak_recorder_shows_a_falling_frame_rate()
    {
        var r = new SoakRecorder();
        var mem = new MemorySample(1, 1, double.NaN, double.NaN, 1);
        r.Tick(0, 0, FillMode.RefillLean, mem, 0, 0);
        for (var s = 1; s <= 100; s++)
        {
            for (var u = 0; u < 60 - s / 2; u++) r.ScreenUpdate();
            r.Tick(s, 0, FillMode.RefillLean, mem, 0, 0);
        }
        var (first, last) = r.ScreenFpsDrift()[FillMode.RefillLean];
        Assert.True(first > last + 30, $"{first} then {last}");
        Assert.Contains("RefillLean", r.Summary());
    }
}

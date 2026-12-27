using Konstrui.Display.Gpu;

namespace Konstrui.Display.Tests;

public class LeanTests
{
    [Fact]
    public void A_24_frame_loop_stores_13_frames_and_every_frame_shows_its_own_shape()
    {
        var c = new FrameCycle(24);
        Assert.Equal(13, c.StoredFrames);
        for (var i = 0; i < 24; i++)
            Assert.Equal(ModeAnimation.FrameFactor(i, 24), c.FactorOfSlot(c.SlotOf(i)), 5);
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(8)]
    [InlineData(23)] [InlineData(24)] [InlineData(60)] [InlineData(120)]
    public void Stored_frames_are_distinct_and_cover_the_loop(int n)
    {
        var c = new FrameCycle(n);
        var factors = Enumerable.Range(0, c.StoredFrames).Select(c.FactorOfSlot).ToArray();
        for (var a = 0; a < factors.Length; a++)
            for (var b = a + 1; b < factors.Length; b++)
                Assert.True(MathF.Abs(factors[a] - factors[b]) > 1e-6f, $"slots {a} and {b} store the same shape");
        for (var i = 0; i < n; i++)
            Assert.Equal(ModeAnimation.FrameFactor(i, n), c.FactorOfSlot(c.SlotOf(i)), 5);
        // Even loops halve (plus the two ends); odd loops cannot. Both frames of a 2-frame loop are at rest.
        Assert.Equal(n == 2 ? 1 : n % 2 == 0 ? n / 2 + 1 : n, c.StoredFrames);
    }

    [Fact]
    public void Largest_cycle_fits_the_stored_frame_limit()
    {
        Assert.Equal(24, FrameCycle.Largest(24, 13)!.FramesPerCycle);
        var c = FrameCycle.Largest(24, 6)!;
        Assert.True(c.StoredFrames <= 6);
        Assert.Equal(10, c.FramesPerCycle); // 10 frames store 6
        Assert.Equal(6, FrameCycle.Largest(24, 3)!.FramesPerCycle); // 6 frames store 3
        Assert.Equal(3, new FrameCycle(4).StoredFrames);              // the shortest loop that moves
        Assert.Null(FrameCycle.Largest(24, 2));
    }

    private static float[] Field(int nodes, Func<int, (float, float, float)> f)
    {
        var v = new float[3 * nodes];
        for (var i = 0; i < nodes; i++) (v[3 * i], v[3 * i + 1], v[3 * i + 2]) = f(i);
        return v;
    }

    [Fact]
    public void Rigid_static_and_deforming_triangles_are_grouped()
    {
        // Nodes 0-3 move by (1,0,0), 4-5 stay put, 6 moves by (0,2,0).
        var field = Field(7, i => i < 4 ? (1, 0, 0) : i < 6 ? (0, 0, 0) : (0, 2, 0));
        var tris = new[] { 0, 1, 2, /**/ 4, 5, 4, /**/ 1, 2, 6, /**/ 1, 2, 3 };
        var g = MotionSplit.Split(tris, 3, 7, field, 1e-3f, minRigidPrimitives: 1);
        Assert.Equal(3, g.Count);
        Assert.True(g[0].Rigid); Assert.Equal((1f, 0f, 0f), g[0].Translation); Assert.False(g[0].Static);
        Assert.Equal(new[] { 0, 1, 2, 1, 2, 3 }, Globals(g[0]));
        Assert.True(g[1].Static); Assert.Equal(new[] { 4, 5, 4 }, Globals(g[1]));
        Assert.False(g[2].Rigid); Assert.Equal(new[] { 1, 2, 6 }, Globals(g[2]));
    }

    private static int[] Globals(MotionGroup g) =>
        g.Chunks.SelectMany(c => c.LocalIndices.Select(l => c.GlobalVertex[l])).ToArray();

    [Fact]
    public void Every_primitive_lands_in_exactly_one_group_in_its_order()
    {
        var rnd = new Random(7);
        const int nodes = 5000;
        // Five plates, each moving rigidly, plus noise nodes that deform.
        var field = Field(nodes, i => i % 50 == 0 ? ((float)rnd.NextDouble(), 0, 0) : (i / 1000, 0.5f, 0));
        var tris = new int[3 * 20000];
        for (var i = 0; i < tris.Length; i++) tris[i] = rnd.Next(nodes);
        var groups = MotionSplit.Split(tris, 3, nodes, field, 1e-4f, maxVertices: 600, minRigidPrimitives: 1);
        var all = groups.SelectMany(Globals).ToList();
        Assert.Equal(tris.Length, all.Count);
        Assert.Equal(tris.Order(), all.Order());
        foreach (var g in groups)
        {
            Assert.All(g.Chunks, c => Assert.True(c.VertexCount <= 600));
            if (!g.Rigid) continue;
            foreach (var n in Globals(g))
            {
                Assert.InRange(field[3 * n] - g.Translation.X, -0.5e-4f - 1e-6f, 0.5e-4f + 1e-6f);
                Assert.InRange(field[3 * n + 1] - g.Translation.Y, -0.5e-4f - 1e-6f, 0.5e-4f + 1e-6f);
            }
        }
    }

    [Fact]
    public void Zero_tolerance_needs_exact_equality_and_treats_negative_zero_as_zero()
    {
        var field = new float[] { 0, 0, 0, -0f, 0, -0f, 1e-7f, 0, 0 };
        var g = MotionSplit.Split(new[] { 0, 1, 0, 1 }, 2, 3, field, 0, minRigidPrimitives: 1);
        Assert.Single(g);
        Assert.True(g[0].Static);
        var g2 = MotionSplit.Split(new[] { 0, 2 }, 2, 3, field, 0, minRigidPrimitives: 1);
        Assert.False(Assert.Single(g2).Rigid);
    }

    [Fact]
    public void Split_rejects_bad_input()
    {
        Assert.Throws<ArgumentException>(() => MotionSplit.Split(new[] { 0, 1, 2 }, 3, 3, new float[6], 0));
        Assert.Throws<ArgumentException>(() => MotionSplit.Split(new[] { 0, 1, 5 }, 3, 3, new float[9], 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => MotionSplit.Split(new[] { 0, 1, 2 }, 3, 3, new float[9], float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => MotionSplit.Split(new[] { 0, 1, 2 }, 3, 3, new float[9], 0, minRigidPrimitives: 0));
    }

    [Fact]
    public void Synthetic_sway_moves_every_floor_whole_and_the_sag_moves_none()
    {
        var sb = new SyntheticBuilding(3, 2, 4, 4);
        var sway = sb.SwayShape();
        var tol = 1e-3f * sway.MaxMagnitude();
        var g = MotionSplit.Split(sb.Mesh.Triangles, 3, sb.Mesh.NodeCount, sway.Values, tol, minRigidPrimitives: 1);
        Assert.Equal(sb.Storeys, g.Count(x => x.Rigid));
        Assert.DoesNotContain(g, x => !x.Rigid);
        // Columns run between floors, so they deform.
        var cols = MotionSplit.Split(sb.Mesh.Members, 2, sb.Mesh.NodeCount, sway.Values, tol, minRigidPrimitives: 1);
        Assert.False(Assert.Single(cols).Rigid);

        var sag = sb.SwayAndSagShape();
        var g2 = MotionSplit.Split(sb.Mesh.Triangles, 3, sb.Mesh.NodeCount, sag.Values, 1e-3f * sag.MaxMagnitude(), minRigidPrimitives: 1);
        // Only the odd triangle with every corner on a column line keeps still.
        static int Prims(MotionGroup x) => x.Chunks.Sum(c => c.PrimitiveCount);
        var rigidShare = g2.Where(x => x.Rigid).Sum(Prims) / (double)g2.Sum(Prims);
        Assert.InRange(rigidShare, 0, 0.1);
        Assert.Equal(-0.2f, sag.Values.Where((_, i) => i % 3 == 2).Min(), 2);
    }

    [Theory]
    [InlineData(1)] [InlineData(7)] [InlineData(8)] [InlineData(33)] [InlineData(1_000_003)]
    public void Simd_and_parallel_deformation_match_the_plain_formula(int n)
    {
        var rnd = new Random(n);
        var b = Enumerable.Range(0, n).Select(_ => (float)rnd.NextDouble() * 100).ToArray();
        var f = Enumerable.Range(0, n).Select(_ => (float)rnd.NextDouble() - 0.5f).ToArray();
        var d1 = new float[n]; var d2 = new float[n];
        Deformation.Apply(b, f, 0.37f, d1);
        Deformation.ApplyParallel(b, f, 0.37f, d2, minPerWorker: 1000);
        for (var i = 0; i < n; i++)
        {
            var want = b[i] + 0.37f * f[i];
            Assert.Equal(want, d1[i], 4);
            Assert.Equal(d1[i], d2[i]);
        }
    }

    [Fact]
    public void Lean_modes_run_with_both_shapes_and_other_modes_once()
    {
        var p = new BenchPlan { Sizes = new[] { 2_000 } };
        var cases = p.Cases();
        Assert.Equal(Enum.GetValues<FillMode>().Length + 2, cases.Count);
        Assert.Contains(cases, c => c.Mode == FillMode.PreuploadedLean && c.Shape == BenchShape.SwayAndSag);
        Assert.Contains(cases, c => c.Mode == FillMode.RefillLean && c.Shape == BenchShape.SwayAndSag);
        Assert.DoesNotContain(cases, c => c.Mode == FillMode.RawRefill && c.Shape == BenchShape.SwayAndSag);
        Assert.Equal("PreuploadedLean (SwayAndSag)", new BenchCase(1, FillMode.PreuploadedLean, BenchShape.SwayAndSag).Label);
    }

    [Theory]
    [InlineData(0L, 768L << 20)]
    [InlineData(-5L, 768L << 20)]
    [InlineData(512L << 20, 256L << 20)]
    [InlineData(4L << 30, 1L << 30)]
    [InlineData(8L << 30, 2L << 30)]
    [InlineData(24L << 30, 3L << 30)]
    public void Budget_follows_the_graphics_card(long card, long budget) =>
        Assert.Equal(budget, BenchPlan.BudgetForGraphicsMemory(card));

    [Fact]
    public void Small_rigid_groups_join_the_deforming_group()
    {
        var sb = new SyntheticBuilding(3, 2, 4, 4);
        var sag = sb.SwayAndSagShape();
        var tol = 1e-3f * sag.MaxMagnitude();
        // By default the few still triangles of the sag are not worth their own draws.
        var g = MotionSplit.Split(sb.Mesh.Triangles, 3, sb.Mesh.NodeCount, sag.Values, tol);
        Assert.False(Assert.Single(g).Rigid);
        Assert.Equal(sb.Mesh.TriangleCount, g[0].Chunks.Sum(c => c.PrimitiveCount));
        // Storeys of 192 triangles stay whole with a limit of 100, and fold with a limit of 200.
        var sway = sb.SwayShape();
        Assert.Equal(sb.Storeys, MotionSplit.Split(sb.Mesh.Triangles, 3, sb.Mesh.NodeCount, sway.Values, tol, minRigidPrimitives: 100).Count);
        Assert.False(Assert.Single(MotionSplit.Split(sb.Mesh.Triangles, 3, sb.Mesh.NodeCount, sway.Values, tol, minRigidPrimitives: 200)).Rigid);
    }

    /// <summary>
    /// Plays a lean pre-made loop the way the Revit display does (stored frames for deforming parts,
    /// one copy moved whole for the rest) and checks every vertex of every loop frame against the
    /// exact deflected position.
    /// </summary>
    [Theory]
    [InlineData(false, 24)]
    [InlineData(true, 24)]
    [InlineData(false, 7)]
    public void A_lean_loop_draws_every_vertex_where_it_belongs(bool sag, int framesPerCycle)
    {
        var sb = new SyntheticBuilding(4, 3, 6, 4);
        var mesh = sb.Mesh;
        var shape = sag ? sb.SwayAndSagShape() : sb.SwayShape();
        var scale = Deformation.SuggestScale(mesh, shape);
        var tol = 1e-3f * shape.MaxMagnitude();
        var groups = MotionSplit.Split(mesh.Triangles, 3, mesh.NodeCount, shape.Values, tol, maxVertices: 300, minRigidPrimitives: 50);
        Assert.Equal(!sag, groups.Any(x => x.Rigid));

        var cycle = new FrameCycle(framesPerCycle);
        var stored = new float[cycle.StoredFrames][];
        for (var s = 0; s < stored.Length; s++)
        {
            stored[s] = new float[mesh.Positions.Length];
            Deformation.Apply(mesh.Positions, shape.Values, scale * cycle.FactorOfSlot(s), stored[s]);
        }

        var worst = 0f;
        var exact = new float[mesh.Positions.Length];
        for (var i = 0; i < framesPerCycle; i++)
        {
            var factor = ModeAnimation.FrameFactor(i, framesPerCycle);
            Deformation.Apply(mesh.Positions, shape.Values, scale * factor, exact);
            var slot = cycle.SlotOf(i);
            foreach (var g in groups)
                foreach (var c in g.Chunks)
                    foreach (var n in c.GlobalVertex)
                        for (var a = 0; a < 3; a++)
                        {
                            var t = a == 0 ? g.Translation.X : a == 1 ? g.Translation.Y : g.Translation.Z;
                            var drawn = g.Rigid ? mesh.Positions[3 * n + a] + t * scale * factor : stored[slot][3 * n + a];
                            worst = MathF.Max(worst, MathF.Abs(drawn - exact[3 * n + a]));
                        }
        }
        // Within half the rigid tolerance of the drawn movement, plus float rounding.
        Assert.True(worst <= 0.5f * tol * scale + 1e-4f, $"worst error {worst} m");
    }
}

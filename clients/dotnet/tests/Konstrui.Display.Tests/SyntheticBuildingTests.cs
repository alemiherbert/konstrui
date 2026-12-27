namespace Konstrui.Display.Tests;

public class SyntheticBuildingTests
{
    [Fact]
    public void Counts_match_the_layout()
    {
        var sb = new SyntheticBuilding(3, 2, 4, 5);
        int gx = 16, gy = 11;
        Assert.Equal(4 * 3 * 2 * 5 * 5 * 2, sb.Mesh.TriangleCount);
        Assert.Equal(4 * gx * gy + 4 * 3, sb.Mesh.NodeCount); // slabs plus the base column nodes
        Assert.Equal(4 * 4 * 3, sb.Mesh.MemberCount);
        Assert.Equal(4 * (gx * (gy - 1) + gy * (gx - 1)), sb.Mesh.EdgeCount);
        Assert.Equal(4 * 18.0 * 12.0, MeshTests.Area(sb.Mesh), 2);
    }

    [Theory]
    [InlineData(2_000)]
    [InlineData(20_000)]
    [InlineData(100_000)]
    [InlineData(500_000)]
    [InlineData(5_000_000)]
    public void Bench_sizes_land_near_the_target(int target)
    {
        var sb = SyntheticBuilding.WithAboutTriangles(target);
        Assert.InRange(sb.Mesh.TriangleCount, target * 0.8, target * 1.2);
        Assert.True(sb.Storeys >= 3);
    }

    [Fact]
    public void Half_a_million_triangles_build_quickly()
    {
        // Guards against slow edge de-duplication: this took 89 s with a hash set keyed on low ^ high.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var sb = SyntheticBuilding.WithAboutTriangles(500_000);
        sw.Stop();
        Assert.True(sb.Mesh.TriangleCount > 400_000);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"took {sw.Elapsed.TotalSeconds:0.0} s");
    }

    [Fact]
    public void Bad_sizes_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SyntheticBuilding(0, 1, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SyntheticBuilding.WithAboutTriangles(0));
    }
}

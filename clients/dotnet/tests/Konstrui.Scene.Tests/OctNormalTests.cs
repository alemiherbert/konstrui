using System.Numerics;
using Konstrui.Scene;

namespace Konstrui.Scene.Tests;

public class OctNormalTests
{
    [Fact]
    public void Round_trip_error_is_tiny_over_the_whole_sphere()
    {
        var rng = new Random(1);
        var worst = 0.0;
        for (var i = 0; i < 200_000; i++)
        {
            var v = Vector3.Normalize(new Vector3((float)(rng.NextDouble() * 2 - 1), (float)(rng.NextDouble() * 2 - 1), (float)(rng.NextDouble() * 2 - 1)));
            if (!float.IsFinite(v.X)) continue;
            var (x, y) = OctNormal.Encode(v.X, v.Y, v.Z);
            var d = OctNormal.Decode(x, y);
            Assert.Equal(1f, d.Length(), 4);
            worst = Math.Max(worst, Math.Acos(Math.Clamp(Vector3.Dot(v, d), -1, 1)));
        }
        Assert.True(worst * 180 / Math.PI < 0.05, $"worst angle {worst * 180 / Math.PI}°");
    }

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(-1, 0, 0)]
    [InlineData(0, 1, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(0, 0, 1)]
    [InlineData(0, 0, -1)]
    [InlineData(0.6, 0, -0.8)]
    [InlineData(0, -0.6, -0.8)]
    public void Axes_and_the_lower_seam_decode_exactly_enough(float x, float y, float z)
    {
        var (a, b) = OctNormal.Encode(x, y, z);
        var d = OctNormal.Decode(a, b);
        Assert.True((d - new Vector3(x, y, z)).Length() < 1e-4f, $"{d}");
    }

    [Fact]
    public void Unusable_normals_decode_to_up()
    {
        foreach (var v in new[] { Vector3.Zero, new Vector3(float.NaN, 0, 0), new Vector3(float.PositiveInfinity, 0, 0) })
        {
            var (a, b) = OctNormal.Encode(v.X, v.Y, v.Z);
            Assert.Equal(Vector3.UnitZ, OctNormal.Decode(a, b));
        }
    }

    [Fact]
    public void Extreme_codes_stay_unit_length()
    {
        foreach (var (a, b) in new (short, short)[] { (short.MinValue, short.MinValue), (short.MaxValue, short.MinValue), (short.MinValue, 0), (0, short.MaxValue) })
            Assert.Equal(1f, OctNormal.Decode(a, b).Length(), 4);
    }
}

using Konstrui.Scene;

namespace Konstrui.Scene.Tests;

public class Affine3dTests
{
    [Fact]
    public void Composition_applies_the_inner_transform_first()
    {
        var t = Affine3d.Translation(10, 0, 0).Then(Affine3d.RotationZ(Math.PI / 2));
        var (x, y, z) = t.OfPoint(1, 0, 0); // rotate to (0,1,0), then move to (10,1,0)
        Assert.Equal(10, x, 12);
        Assert.Equal(1, y, 12);
        Assert.Equal(0, z, 12);
        var (vx, vy, _) = t.OfVector(1, 0, 0); // vectors ignore translation
        Assert.Equal(0, vx, 12);
        Assert.Equal(1, vy, 12);
    }

    [Fact]
    public void Determinant_and_finiteness()
    {
        Assert.Equal(1, Affine3d.RotationZ(0.3).Determinant, 12);
        Assert.Equal(8, Affine3d.Scale(2, 2, 2).Determinant, 12);
        Assert.True(Affine3d.Identity.IsFinite);
        Assert.False((Affine3d.Identity with { Tx = double.NaN }).IsFinite);
    }
}

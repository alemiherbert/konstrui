using Konstrui.Display;
using Konstrui.Scene;

namespace Konstrui.Scene.Tests;

public class TestShapesTests
{
    [Fact]
    public void Sway_is_zero_at_the_base_and_one_at_the_top()
    {
        var b = new SyntheticBuilding(2, 2, 4, 2);
        var (x, y) = TestShapes.Sway(b.Mesh);
        var (_, _, minZ, _, _, maxZ) = b.Mesh.Bounds();
        for (var i = 0; i < b.Mesh.NodeCount; i++)
        {
            var z = b.Mesh.Positions[3 * i + 2];
            if (z == minZ) Assert.Equal(0f, x.Values[3 * i]);
            if (z == maxZ) Assert.Equal(1f, y.Values[3 * i + 1], 5);
            Assert.Equal(0f, x.Values[3 * i + 1]);
            Assert.Equal(0f, x.Values[3 * i + 2]);
            Assert.InRange(x.Values[3 * i], 0f, 1f);
        }
        Assert.Equal(1f, x.MaxMagnitude(), 5);
    }

    [Fact]
    public void Sway_of_a_flat_or_empty_model_is_safe()
    {
        var flat = new DisplayMeshBuilder().AddNode(1, 0, 0, 0).AddNode(2, 1, 0, 0).AddMember(1, 1, 2).Build();
        var (x, _) = TestShapes.Sway(flat);
        Assert.All(x.Values, v => Assert.True(float.IsFinite(v)));
        var empty = new LineModelBuilder().Build();
        Assert.Empty(TestShapes.Sway(empty).X.Values);
    }
}

using Konstrui.Display;

namespace Konstrui.Scene;

/// <summary>
/// Made-up shapes for any model, so the window can show movement before the engine has analysed it.
/// They are not results: the window labels them as tests.
/// </summary>
public static class TestShapes
{
    /// <summary>
    /// Sideways sway along x and y, growing smoothly with height (zero at the lowest node, 1 m at the
    /// top before scaling), like a building's first two modes.
    /// </summary>
    public static (NodalField X, NodalField Y) Sway(DisplayMesh mesh)
    {
        var n = mesh.NodeCount;
        var x = new float[3 * n];
        var y = new float[3 * n];
        if (n == 0) return (new NodalField(x), new NodalField(y));
        var (_, _, minZ, _, _, maxZ) = mesh.Bounds();
        var h = maxZ - minZ;
        for (var i = 0; i < n; i++)
        {
            var t = h > 1e-6f ? (mesh.Positions[3 * i + 2] - minZ) / h : 1f;
            var s = t * t * (3f - 2f * t);
            x[3 * i] = s;
            y[3 * i + 1] = s;
        }
        return (new NodalField(x), new NodalField(y));
    }
}

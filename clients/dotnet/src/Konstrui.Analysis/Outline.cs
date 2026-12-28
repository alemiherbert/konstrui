using Konstrui.Scene;

namespace Konstrui.Analysis;

/// <summary>Flat outlines in space.</summary>
internal static class Outline
{
    /// <summary>Whether a point of the outline's plane lies in it, or within <paramref name="near"/> of it.</summary>
    public static bool Covers(Point3[] outline, Point3 p, Point3 normal, double near = 0)
    {
        // Looked at along the axis it faces most.
        var (x, y) = (Math.Abs(normal.X), Math.Abs(normal.Y), Math.Abs(normal.Z)) switch
        {
            var (a, b, c) when c >= a && c >= b => ((Func<Point3, double>)(q => q.X), (Func<Point3, double>)(q => q.Y)),
            var (a, b, _) when a >= b => (q => q.Y, q => q.Z),
            _ => (q => q.Z, q => q.X),
        };
        var inside = false;
        for (int i = 0, j = outline.Length - 1; i < outline.Length; j = i++)
        {
            Point3 a = outline[i], b = outline[j];
            if (near > 0 && Away(p, a, b) <= near) return true;
            if (y(a) > y(p) != y(b) > y(p) && x(p) < (x(b) - x(a)) * (y(p) - y(a)) / (y(b) - y(a)) + x(a)) inside = !inside;
        }
        return inside;
    }

    /// <summary>How far a point is from the line between two others.</summary>
    private static double Away(Point3 p, Point3 a, Point3 b)
    {
        var along = b - a;
        var l = along.Dot(along);
        var t = l > 0 ? Math.Clamp((p - a).Dot(along) / l, 0, 1) : 0;
        return (p - a - t * along).Length;
    }
}

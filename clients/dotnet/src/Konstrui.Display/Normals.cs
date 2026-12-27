namespace Konstrui.Display;

/// <summary>Vertex normals for lit drawing of shell faces.</summary>
public static class Normals
{
    /// <summary>
    /// Area-weighted vertex normals (unit length; zero for nodes on no triangle) for
    /// <paramref name="positions"/> (3 floats per node) and <paramref name="triangles"/>.
    /// </summary>
    public static void Compute(ReadOnlySpan<float> positions, ReadOnlySpan<int> triangles, Span<float> normals)
    {
        if (normals.Length < positions.Length) throw new ArgumentException("Normals must have room for every node.");
        normals[..positions.Length].Clear();
        for (var t = 0; t < triangles.Length; t += 3)
        {
            int a = 3 * triangles[t], b = 3 * triangles[t + 1], c = 3 * triangles[t + 2];
            float ux = positions[b] - positions[a], uy = positions[b + 1] - positions[a + 1], uz = positions[b + 2] - positions[a + 2];
            float vx = positions[c] - positions[a], vy = positions[c + 1] - positions[a + 1], vz = positions[c + 2] - positions[a + 2];
            // The cross product's length is twice the triangle's area, so larger faces count more.
            float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
            normals[a] += nx; normals[a + 1] += ny; normals[a + 2] += nz;
            normals[b] += nx; normals[b + 1] += ny; normals[b + 2] += nz;
            normals[c] += nx; normals[c + 1] += ny; normals[c + 2] += nz;
        }
        for (var i = 0; i < positions.Length; i += 3)
        {
            var len = MathF.Sqrt(normals[i] * normals[i] + normals[i + 1] * normals[i + 1] + normals[i + 2] * normals[i + 2]);
            if (len > 0) { normals[i] /= len; normals[i + 1] /= len; normals[i + 2] /= len; }
        }
    }
}

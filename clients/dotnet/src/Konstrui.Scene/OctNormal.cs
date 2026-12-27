using System.Numerics;

namespace Konstrui.Scene;

/// <summary>
/// Stores a unit normal in two 16-bit signed numbers (octahedral encoding), 4 bytes instead of 12.
/// The shader decodes it with the same formula (see Scene.hlsl, DecodeOct). Worst-case angle
/// error is about 0.04° (measured by the tests), far below what shading shows.
/// </summary>
public static class OctNormal
{
    public static (short X, short Y) Encode(float x, float y, float z)
    {
        var len = MathF.Abs(x) + MathF.Abs(y) + MathF.Abs(z);
        if (!(len > 0) || !float.IsFinite(len)) return (0, 0); // no usable normal: decodes to +z, so shading stays defined
        x /= len; y /= len; z /= len;
        float u, v;
        if (z >= 0) { u = x; v = y; }
        else
        {
            u = (1 - MathF.Abs(y)) * SignNotZero(x);
            v = (1 - MathF.Abs(x)) * SignNotZero(y);
        }
        return (ToSnorm(u), ToSnorm(v));
    }

    public static Vector3 Decode(short sx, short sy)
    {
        // As the GPU's R16G16_SNORM read: max(c / 32767, -1).
        float u = MathF.Max(sx / 32767f, -1f), v = MathF.Max(sy / 32767f, -1f);
        var n = new Vector3(u, v, 1 - MathF.Abs(u) - MathF.Abs(v));
        var t = MathF.Max(-n.Z, 0);
        n.X += n.X >= 0 ? -t : t;
        n.Y += n.Y >= 0 ? -t : t;
        return Vector3.Normalize(n);
    }

    private static float SignNotZero(float a) => a >= 0 ? 1f : -1f;

    private static short ToSnorm(float a) => (short)MathF.Round(Math.Clamp(a, -1f, 1f) * 32767f);
}

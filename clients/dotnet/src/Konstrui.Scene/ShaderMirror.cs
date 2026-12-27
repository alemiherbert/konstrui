using System.Numerics;

namespace Konstrui.Scene;

/// <summary>
/// The shader's arithmetic, written again in C# in the same order and precision, so the tests can
/// check the card's answers (read back on Windows) and so the rules are tested on any machine.
/// </summary>
public static class ShaderMirror
{
    /// <summary>True for NaN, by bits, as Scene.hlsl's IsNan (the HLSL compiler may remove isnan()).</summary>
    public static bool IsNan(float v) => (BitConverter.SingleToUInt32Bits(v) & 0x7FFFFFFFu) > 0x7F800000u;

    /// <summary>The movement of a node this frame: lerp(shape A, shape B, blend).</summary>
    public static Vector3 Movement(AnalysisLayer layer, uint node, in FrameConstants c)
    {
        var s = layer.Shapes;
        if ((c.Flags & (uint)FrameFlags.HasShape) == 0 || s.Length == 0) return Vector3.Zero;
        var a = new Vector3(s[c.ShapeOffsetA + 3 * node], s[c.ShapeOffsetA + 3 * node + 1], s[c.ShapeOffsetA + 3 * node + 2]);
        var b = new Vector3(s[c.ShapeOffsetB + 3 * node], s[c.ShapeOffsetB + 3 * node + 1], s[c.ShapeOffsetB + 3 * node + 2]);
        return a + (b - a) * c.ShapeBlend;
    }

    /// <summary>Where the shader puts an analysis vertex: rest position + factor × movement.</summary>
    public static Vector3 Position(AnalysisLayer layer, uint vertex, in FrameConstants c)
    {
        var v = layer.Vertices[vertex];
        return v.Position + Movement(layer, v.Node, c) * c.ShapeFactor;
    }

    /// <summary>The colour band of a value, as Scene.hlsl's BandOf (matches ColorMap.BandOf away from band edges).</summary>
    public static uint BandOf(float v, float min, float max, uint bands)
    {
        if (bands == 0) return 0;
        if (IsNan(v)) return 0;
        if (max == min) return bands / 2;
        var t = (v - min) / (max - min);
        t = Math.Clamp(t, -1f, 2f);
        var b = (int)MathF.Floor(t * bands);
        return (uint)Math.Clamp(b, 0, (int)bands - 1);
    }

    /// <summary>A building vertex placed by an instance transform, as the building vertex shader does.</summary>
    public static Vector3 InstancePosition(in BuildingVertex v, in InstanceTransform t) => t.OfPoint(v.Position);
}

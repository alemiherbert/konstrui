using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Konstrui.Display;

namespace Konstrui.Scene;

/// <summary>Bits in <see cref="FrameConstants.Flags"/> (same values as Scene.hlsl).</summary>
[Flags]
public enum FrameFlags : uint
{
    None = 0,
    /// <summary>Move analysis vertices by the shape buffer.</summary>
    HasShape = 1,
    /// <summary>Colour the analysis mesh by movement length.</summary>
    ColorByMovement = 2,
}

/// <summary>
/// The per-frame constant buffer (register b0), byte for byte as Scene.hlsl's cbuffer Frame. Every
/// field sits on HLSL's 16-byte packing rules; <see cref="Layout"/> lists the offsets the tests check.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public unsafe struct FrameConstants
{
    public Matrix4x4 ViewProj;      // 0
    public Vector3 LightDir;        // 64
    public float Ghost;             // 76: opacity multiplier for the building
    public Vector3 Eye;             // 80
    public float ShapeFactor;       // 92
    public uint ShapeOffsetA;       // 96
    public uint ShapeOffsetB;       // 100
    public float ShapeBlend;        // 104
    public uint Flags;              // 108
    public float ColorMin;          // 112
    public float ColorMax;          // 116
    public uint Bands;              // 120
    public uint NodeCount;          // 124
    public Vector4 SurfaceColor;    // 128
    public Vector4 LineColor;       // 144
    public fixed float BandColors[MaxBands * 4]; // 160

    public const int MaxBands = 64;
    public const int SizeInBytes = 160 + MaxBands * 16;

    /// <summary>Field offsets, as in Scene.hlsl.</summary>
    public static readonly (string Field, int Offset)[] Layout =
    {
        (nameof(ViewProj), 0), (nameof(LightDir), 64), (nameof(Ghost), 76), (nameof(Eye), 80), (nameof(ShapeFactor), 92),
        (nameof(ShapeOffsetA), 96), (nameof(ShapeOffsetB), 100), (nameof(ShapeBlend), 104), (nameof(Flags), 108),
        (nameof(ColorMin), 112), (nameof(ColorMax), 116), (nameof(Bands), 120), (nameof(NodeCount), 124),
        (nameof(SurfaceColor), 128), (nameof(LineColor), 144), (nameof(BandColors), 160),
    };

    /// <summary>Fills the band colours from a colour map (the same bands as the Revit display).</summary>
    public void SetColorMap(ColorMap map)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (map.Bands > MaxBands) throw new ArgumentOutOfRangeException(nameof(map), $"At most {MaxBands} bands.");
        ColorMin = (float)map.Min;
        ColorMax = (float)map.Max;
        Bands = (uint)map.Bands;
        for (var i = 0; i < map.Bands; i++)
        {
            var c = map.BandColor(i);
            BandColors[4 * i] = c.R / 255f;
            BandColors[4 * i + 1] = c.G / 255f;
            BandColors[4 * i + 2] = c.B / 255f;
            BandColors[4 * i + 3] = 1f;
        }
    }

    public readonly Vector4 BandColor(int i)
    {
        fixed (float* p = BandColors) return new Vector4(p[4 * i], p[4 * i + 1], p[4 * i + 2], p[4 * i + 3]);
    }

    public void SetShape(ShapeFrame f)
    {
        ShapeOffsetA = f.OffsetA;
        ShapeOffsetB = f.OffsetB;
        ShapeBlend = f.Blend;
        ShapeFactor = f.Factor;
        Flags = f.HasShape ? Flags | (uint)FrameFlags.HasShape : Flags & ~(uint)FrameFlags.HasShape;
    }

    public static int OffsetOf(string field) => (int)Marshal.OffsetOf<FrameConstants>(field);

    public static int Size => Unsafe.SizeOf<FrameConstants>();
}

/// <summary>What one draw call draws (register b1), as Scene.hlsl's cbuffer Draw.</summary>
public enum DrawMode : uint
{
    Building = 0,
    Surface = 1,
    Lines = 2,
    /// <summary>Analysis surface in a colour of its own (<see cref="DrawConstants.Color"/>), to stand out.</summary>
    Marked = 3,
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct DrawConstants
{
    public uint Mode;        // 0
    public uint UseColorMap; // 4
    public float DepthBias;  // 8: fraction nearer the camera lines are drawn, so they sit on top of their faces
    public float Pad;        // 12
    public Vector4 Color;    // 16

    public const int SizeInBytes = 32;
}

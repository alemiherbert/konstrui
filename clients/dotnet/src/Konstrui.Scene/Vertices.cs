using System.Numerics;
using System.Runtime.InteropServices;

namespace Konstrui.Scene;

/// <summary>
/// One vertex of the building, 20 bytes, as the graphics card reads it: position in metres from
/// the scene origin, octahedral normal (R16G16_SNORM) and colour with opacity (R8G8B8A8_UNORM).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct BuildingVertex
{
    public float X, Y, Z;
    public short Nx, Ny;
    /// <summary>R in the lowest byte, then G, B, A (opacity).</summary>
    public uint Rgba;

    public const int SizeInBytes = 20;
    public const int OffsetNormal = 12;
    public const int OffsetColor = 16;

    public readonly Vector3 Position => new(X, Y, Z);
    public readonly Vector3 Normal => OctNormal.Decode(Nx, Ny);
}

/// <summary>
/// One vertex of the analysis mesh, 16 bytes: its resting position in metres from the scene origin
/// and the node it belongs to. The shader looks the node's movement up by that index, so a mode
/// shape or a time-history frame costs 12 bytes per node on the card, not a new copy of the mesh.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct AnalysisVertex
{
    public float X, Y, Z;
    public uint Node;

    public const int SizeInBytes = 16;
    public const int OffsetNode = 12;

    public readonly Vector3 Position => new(X, Y, Z);
}

/// <summary>
/// Where one copy of repeated family geometry sits, 48 bytes: rows of a 3 × 4 matrix (rotation and
/// scale in the first three columns, translation in metres from the scene origin in the fourth).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct InstanceTransform
{
    public float M11, M12, M13, M14;
    public float M21, M22, M23, M24;
    public float M31, M32, M33, M34;

    public const int SizeInBytes = 48;

    public static InstanceTransform Identity => new() { M11 = 1, M22 = 1, M33 = 1 };

    /// <summary>The image of <paramref name="p"/> (row i gives coordinate i).</summary>
    public readonly Vector3 OfPoint(Vector3 p) => new(
        M11 * p.X + M12 * p.Y + M13 * p.Z + M14,
        M21 * p.X + M22 * p.Y + M23 * p.Z + M24,
        M31 * p.X + M32 * p.Y + M33 * p.Z + M34);

    public readonly Vector3 OfVector(Vector3 v) => new(
        M11 * v.X + M12 * v.Y + M13 * v.Z,
        M21 * v.X + M22 * v.Y + M23 * v.Z,
        M31 * v.X + M32 * v.Y + M33 * v.Z);
}

/// <summary>An RGBA colour, 0-255 per channel; A is opacity (255 = solid).</summary>
public readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
{
    public uint Packed => R | ((uint)G << 8) | ((uint)B << 16) | ((uint)A << 24);

    public static Rgba Unpack(uint v) => new((byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24));

    public bool IsTransparent => A < 255;

    /// <summary>Revit's material colour and transparency (0 solid to 1 clear).</summary>
    public static Rgba FromRevit(byte r, byte g, byte b, double transparency) =>
        new(r, g, b, (byte)Math.Round(255 * (1 - Math.Clamp(double.IsFinite(transparency) ? transparency : 0, 0, 1))));

    /// <summary>The colour for geometry with no material: Revit's default light grey.</summary>
    public static Rgba Default => new(200, 200, 200);
}

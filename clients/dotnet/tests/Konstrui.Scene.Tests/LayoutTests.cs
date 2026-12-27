using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Konstrui.Scene;

namespace Konstrui.Scene.Tests;

/// <summary>The C# structs must match the shader's input layouts and constant buffers byte for byte.</summary>
public class LayoutTests
{
    [Fact]
    public void Vertex_and_instance_sizes_match_the_input_layouts()
    {
        Assert.Equal(BuildingVertex.SizeInBytes, Unsafe.SizeOf<BuildingVertex>());
        Assert.Equal(BuildingVertex.OffsetNormal, (int)Marshal.OffsetOf<BuildingVertex>(nameof(BuildingVertex.Nx)));
        Assert.Equal(BuildingVertex.OffsetColor, (int)Marshal.OffsetOf<BuildingVertex>(nameof(BuildingVertex.Rgba)));
        Assert.Equal(AnalysisVertex.SizeInBytes, Unsafe.SizeOf<AnalysisVertex>());
        Assert.Equal(AnalysisVertex.OffsetNode, (int)Marshal.OffsetOf<AnalysisVertex>(nameof(AnalysisVertex.Node)));
        Assert.Equal(InstanceTransform.SizeInBytes, Unsafe.SizeOf<InstanceTransform>());
        Assert.Equal(16, (int)Marshal.OffsetOf<InstanceTransform>(nameof(InstanceTransform.M21)));
        Assert.Equal(32, (int)Marshal.OffsetOf<InstanceTransform>(nameof(InstanceTransform.M31)));
    }

    [Fact]
    public void Frame_constants_follow_hlsl_packing()
    {
        Assert.Equal(FrameConstants.SizeInBytes, FrameConstants.Size);
        Assert.Equal(0, FrameConstants.Size % 16);
        foreach (var (field, offset) in FrameConstants.Layout) Assert.Equal(offset, FrameConstants.OffsetOf(field));
        // No field may straddle a 16-byte register (HLSL packing rule for vectors).
        Assert.Equal(64 + 12, FrameConstants.OffsetOf(nameof(FrameConstants.Ghost)));
        Assert.Equal(DrawConstants.SizeInBytes, Unsafe.SizeOf<DrawConstants>());
        Assert.Equal(16, (int)Marshal.OffsetOf<DrawConstants>(nameof(DrawConstants.Color)));
    }

    [Fact]
    public void Shader_declares_the_same_offsets()
    {
        // The HLSL cbuffer carries packoffset-free declarations; check every field appears in order.
        var hlsl = ShaderSource.Hlsl;
        var start = hlsl.IndexOf("cbuffer Frame", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var last = start;
        foreach (var (field, _) in FrameConstants.Layout)
        {
            var at = hlsl.IndexOf(" " + field, last, StringComparison.Ordinal);
            Assert.True(at > last, $"{field} missing or out of order in Scene.hlsl");
            last = at;
        }
        Assert.Contains($"BandColors[{FrameConstants.MaxBands}]", hlsl);
    }

    [Fact]
    public void Colours_pack_red_first()
    {
        var c = new Rgba(1, 2, 3, 4);
        Assert.Equal(0x04030201u, c.Packed);
        Assert.Equal(c, Rgba.Unpack(c.Packed));
        Assert.False(new Rgba(1, 2, 3).IsTransparent);
        Assert.Equal(255, Rgba.FromRevit(0, 0, 0, 0).A);
        Assert.Equal(0, Rgba.FromRevit(0, 0, 0, 1).A);
        Assert.Equal(255, Rgba.FromRevit(0, 0, 0, double.NaN).A);
    }

    [Fact]
    public void Colour_map_fills_band_colours()
    {
        var map = new Konstrui.Display.ColorMap(0, 10, 12);
        var c = new FrameConstants();
        c.SetColorMap(map);
        Assert.Equal(12u, c.Bands);
        for (var i = 0; i < 12; i++)
        {
            var e = map.BandColor(i);
            Assert.Equal(new Vector4(e.R / 255f, e.G / 255f, e.B / 255f, 1), c.BandColor(i));
        }
    }

    [Fact]
    public void Shape_flag_follows_the_frame()
    {
        var c = new FrameConstants { Flags = (uint)FrameFlags.ColorByMovement };
        c.SetShape(new ShapeFrame(3, 6, 0.5f, 2f, true));
        Assert.Equal((uint)(FrameFlags.ColorByMovement | FrameFlags.HasShape), c.Flags);
        Assert.Equal((3u, 6u, 0.5f, 2f), (c.ShapeOffsetA, c.ShapeOffsetB, c.ShapeBlend, c.ShapeFactor));
        c.SetShape(ShapeFrame.None);
        Assert.Equal((uint)FrameFlags.ColorByMovement, c.Flags);
    }
}

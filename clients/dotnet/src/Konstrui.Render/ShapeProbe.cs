using System.Numerics;
using Konstrui.Scene;
using Vortice.Direct3D;
using Vortice.Direct3D11;

namespace Konstrui.Render;

/// <summary>
/// Runs the analytical model's vertex shader on the card and reads back where it put every node
/// (stream output), so the card's movement can be checked against <see cref="ShaderMirror"/>.
/// Used by the tests and by the window's self-test on the user's own card.
/// </summary>
public sealed class ShapeProbe : IDisposable
{
    private const uint NoRasterizedStream = 0xFFFFFFFF;
    private readonly GpuDevice _gpu;
    private readonly ID3D11GeometryShader _gs;

    public unsafe ShapeProbe(GpuDevice gpu, Pipeline pipeline)
    {
        _gpu = gpu;
        var decl = new[] { new SODeclarationEntry { Stream = 0, SemanticName = "WORLDPOS", SemanticIndex = 0, StartComponent = 0, ComponentCount = 3, OutputSlot = 0 } };
        var code = pipeline.AnalysisBytecode;
        fixed (byte* p = code.Span)
            _gs = gpu.Device.CreateGeometryShaderWithStreamOutput((IntPtr)p, (nuint)code.Length, decl, 1, new uint[] { 12 }, 1, NoRasterizedStream, null);
        Pipeline = pipeline;
    }

    public Pipeline Pipeline { get; }

    /// <summary>Positions the card computes for every analysis vertex with <paramref name="frame"/>.</summary>
    public unsafe Vector3[] Run(GpuAnalysis analysis, FrameConstants frame)
    {
        var n = analysis.Layer.Vertices.Length;
        if (n == 0 || analysis.VertexBuffer == null) return Array.Empty<Vector3>();
        var d = _gpu.Device;
        var c = _gpu.Context;
        using var so = d.CreateBuffer(new BufferDescription((uint)(n * 12), BindFlags.StreamOutput, ResourceUsage.Default));
        using var staging = d.CreateBuffer(new BufferDescription((uint)(n * 12), BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        var p = Pipeline;
        c.ClearState();
        c.UpdateSubresource(in frame, p.FrameBuffer);
        var draw = new DrawConstants { Mode = (uint)DrawMode.Lines };
        c.UpdateSubresource(in draw, p.DrawBuffer);
        c.VSSetConstantBuffer(0, p.FrameBuffer);
        c.VSSetConstantBuffer(1, p.DrawBuffer);
        c.VSSetShaderResource(0, analysis.ShapeView!);
        c.IASetInputLayout(p.AnalysisLayout);
        c.IASetVertexBuffer(0, analysis.VertexBuffer, AnalysisVertex.SizeInBytes, 0);
        c.IASetPrimitiveTopology(PrimitiveTopology.PointList);
        c.VSSetShader(p.AnalysisVS);
        c.GSSetShader(_gs);
        c.PSSetShader(null);
        c.SOSetTargets(new[] { so }, new uint[] { 0 });
        c.Draw((uint)n, 0);
        c.SOSetTargets(new ID3D11Buffer[] { null! }, new uint[] { 0 });
        c.GSSetShader(null);
        c.CopyResource(staging, so);
        var map = c.Map(staging, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            return new ReadOnlySpan<Vector3>((void*)map.DataPointer, n).ToArray();
        }
        finally
        {
            c.Unmap(staging, 0);
            c.ClearState();
        }
    }

    public void Dispose() => _gs.Dispose();
}

using Konstrui.Scene;
using Vortice.D3DCompiler;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Konstrui.Render;

/// <summary>Compiled shaders, input layouts and fixed state, made once per device.</summary>
public sealed class Pipeline : IDisposable
{
    public Pipeline(GpuDevice gpu)
    {
        var d = gpu.Device;
        BuildingBytecode = Compile(ShaderSource.BuildingVertex, ShaderSource.VertexProfile);
        AnalysisBytecode = Compile(ShaderSource.AnalysisVertex, ShaderSource.VertexProfile);
        var ps = Compile(ShaderSource.Pixel, ShaderSource.PixelProfile);
        BuildingVS = d.CreateVertexShader(BuildingBytecode.Span);
        AnalysisVS = d.CreateVertexShader(AnalysisBytecode.Span);
        PS = d.CreatePixelShader(ps.Span);

        BuildingLayout = d.CreateInputLayout(new[]
        {
            new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, 0, 0, InputClassification.PerVertexData, 0),
            new InputElementDescription("NORMAL", 0, Format.R16G16_SNorm, BuildingVertex.OffsetNormal, 0, InputClassification.PerVertexData, 0),
            new InputElementDescription("COLOR", 0, Format.R8G8B8A8_UNorm, BuildingVertex.OffsetColor, 0, InputClassification.PerVertexData, 0),
            new InputElementDescription("INSTANCE", 0, Format.R32G32B32A32_Float, 0, 1, InputClassification.PerInstanceData, 1),
            new InputElementDescription("INSTANCE", 1, Format.R32G32B32A32_Float, 16, 1, InputClassification.PerInstanceData, 1),
            new InputElementDescription("INSTANCE", 2, Format.R32G32B32A32_Float, 32, 1, InputClassification.PerInstanceData, 1),
        }, BuildingBytecode.Span);
        AnalysisLayout = d.CreateInputLayout(new[]
        {
            new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, 0, 0, InputClassification.PerVertexData, 0),
            new InputElementDescription("NODE", 0, Format.R32_UInt, AnalysisVertex.OffsetNode, 0, InputClassification.PerVertexData, 0),
        }, AnalysisBytecode.Span);

        // Revit's faces come in either winding and mirrored families flip it: draw both sides.
        Solid = d.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid)
        {
            DepthClipEnable = true, MultisampleEnable = true, AntialiasedLineEnable = false,
        });
        Lines = d.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid)
        {
            DepthClipEnable = true, MultisampleEnable = true, AntialiasedLineEnable = true,
        });
        // Reversed depth: 1 near, 0 far; nearer passes with "greater".
        DepthWrite = d.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.All, ComparisonFunction.GreaterEqual));
        DepthTestOnly = d.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.Zero, ComparisonFunction.GreaterEqual));
        NoDepth = d.CreateDepthStencilState(new DepthStencilDescription(false, DepthWriteMask.Zero, ComparisonFunction.Always));
        Opaque = d.CreateBlendState(BlendDescription.Opaque);
        AlphaBlend = d.CreateBlendState(BlendDescription.NonPremultiplied);

        FrameBuffer = d.CreateBuffer(new BufferDescription((uint)FrameConstants.SizeInBytes, BindFlags.ConstantBuffer, ResourceUsage.Default));
        DrawBuffer = d.CreateBuffer(new BufferDescription((uint)DrawConstants.SizeInBytes, BindFlags.ConstantBuffer, ResourceUsage.Default));
    }

    public ReadOnlyMemory<byte> BuildingBytecode { get; }
    public ReadOnlyMemory<byte> AnalysisBytecode { get; }
    public ID3D11VertexShader BuildingVS { get; }
    public ID3D11VertexShader AnalysisVS { get; }
    public ID3D11PixelShader PS { get; }
    public ID3D11InputLayout BuildingLayout { get; }
    public ID3D11InputLayout AnalysisLayout { get; }
    public ID3D11RasterizerState Solid { get; }
    public ID3D11RasterizerState Lines { get; }
    public ID3D11DepthStencilState DepthWrite { get; }
    public ID3D11DepthStencilState DepthTestOnly { get; }
    public ID3D11DepthStencilState NoDepth { get; }
    public ID3D11BlendState Opaque { get; }
    public ID3D11BlendState AlphaBlend { get; }
    public ID3D11Buffer FrameBuffer { get; }
    public ID3D11Buffer DrawBuffer { get; }

    /// <summary>Compiles one entry point of Scene.hlsl with FXC (d3dcompiler_47, part of Windows).</summary>
    public static ReadOnlyMemory<byte> Compile(string entry, string profile)
    {
        var flags = ShaderFlags.OptimizationLevel3 | ShaderFlags.WarningsAreErrors | ShaderFlags.PackMatrixRowMajor;
        var hr = Compiler.Compile(ShaderSource.Hlsl, null!, null!, entry, "Scene.hlsl", profile, flags, out var blob, out var errors);
        try
        {
            if (hr.Failure || blob == null)
                throw new InvalidOperationException($"Shader {entry} did not compile: {errors?.AsString() ?? hr.ToString()}");
            return blob.AsBytes();
        }
        finally
        {
            blob?.Dispose();
            errors?.Dispose();
        }
    }

    public void Dispose()
    {
        foreach (var x in new IDisposable[] { BuildingVS, AnalysisVS, PS, BuildingLayout, AnalysisLayout, Solid, Lines, DepthWrite, DepthTestOnly, NoDepth, Opaque, AlphaBlend, FrameBuffer, DrawBuffer })
            x.Dispose();
    }
}

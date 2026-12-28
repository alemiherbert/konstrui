using System.Numerics;
using Konstrui.Display;
using Konstrui.Scene;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace Konstrui.Render;

/// <summary>What to show and how; the window's toolbar sets these.</summary>
public sealed class DrawSettings
{
    public bool ShowBuilding { get; set; } = true;
    public bool ShowAnalysisSurfaces { get; set; } = true;
    public bool ShowAnalysisLines { get; set; } = true;

    /// <summary>Building opacity: 1 solid, lower to see the analytical model through it.</summary>
    public float Ghost { get; set; } = 1f;

    public Color4 Background { get; set; } = new(0.93f, 0.94f, 0.96f, 1f);
    public Vector3 LightDirection { get; set; } = Vector3.Normalize(new Vector3(-0.4f, -0.6f, -1f));
    public Vector4 SurfaceColor { get; set; } = new(0.55f, 0.70f, 0.95f, 1f);
    public Vector4 LineColor { get; set; } = new(0.10f, 0.15f, 0.30f, 1f);
    /// <summary>What is picked (<see cref="GpuAnalysis.Mark"/>): unlike any colour results are shown in.</summary>
    public Vector4 MarkColor { get; set; } = new(0.85f, 0.20f, 0.95f, 1f);

    /// <summary>Colour the analytical model by how far each node moves (needs <see cref="ColorMap"/>).</summary>
    public bool ColorByMovement { get; set; }
    public ColorMap? ColorMap { get; set; }

    /// <summary>How much nearer lines are drawn than the faces they lie on (fraction of distance). The analytical faces themselves come half as much nearer than the building's.</summary>
    public float LineDepthBias { get; set; } = 0.002f;
}

/// <summary>Counts from one frame.</summary>
public readonly record struct FrameStats(int DrawCalls, long Triangles, long Lines);

/// <summary>Draws the building and the analytical model with the current camera and result frame.</summary>
public sealed class SceneRenderer : IDisposable
{
    private readonly GpuDevice _gpu;
    private readonly ID3D11Buffer[] _vbs = new ID3D11Buffer[2];
    private static readonly uint[] BuildingStrides = { BuildingVertex.SizeInBytes, InstanceTransform.SizeInBytes };
    private static readonly uint[] ZeroOffsets = { 0, 0 };

    public SceneRenderer(GpuDevice gpu)
    {
        _gpu = gpu;
        Pipeline = new Pipeline(gpu);
    }

    public Pipeline Pipeline { get; }

    /// <summary>The frame constants for a camera, target and result frame (public so tests can mirror them).</summary>
    public static FrameConstants Constants(OrbitCamera camera, float aspect, ShapeFrame shape, DrawSettings s, int nodeCount)
    {
        var f = new FrameConstants
        {
            ViewProj = camera.ViewProjection(aspect),
            LightDir = s.LightDirection,
            Ghost = Math.Clamp(s.Ghost, 0f, 1f),
            Eye = camera.Eye,
            SurfaceColor = s.SurfaceColor,
            LineColor = s.LineColor,
            NodeCount = (uint)nodeCount,
        };
        if (s.ColorMap != null) f.SetColorMap(s.ColorMap);
        if (s.ColorByMovement && s.ColorMap != null) f.Flags |= (uint)FrameFlags.ColorByMovement;
        f.SetShape(shape);
        return f;
    }

    public FrameStats Draw(RenderTarget target, OrbitCamera camera, GpuScene? scene, GpuAnalysis? analysis, ShapeFrame shape, DrawSettings s)
    {
        var c = _gpu.Context;
        var p = Pipeline;
        target.Begin(s.Background);

        var frame = Constants(camera, target.Aspect, shape, s, analysis?.Layer.NodeCount ?? 0);
        c.UpdateSubresource(in frame, p.FrameBuffer);
        c.VSSetConstantBuffer(0, p.FrameBuffer);
        c.PSSetConstantBuffer(0, p.FrameBuffer);
        c.VSSetConstantBuffer(1, p.DrawBuffer);
        c.PSSetConstantBuffer(1, p.DrawBuffer);
        c.PSSetShader(p.PS);
        c.GSSetShader(null);

        int calls = 0;
        long tris = 0, lines = 0;
        var ghosted = frame.Ghost < 0.999f;

        // 1. Solid building.
        if (scene != null && s.ShowBuilding && !ghosted)
            DrawBuilding(scene, opaque: true, transparent: false, p.DepthWrite, p.Opaque, ref calls, ref tris);

        // 2. Analytical model, moved by the shape buffer.
        if (analysis?.VertexBuffer != null)
        {
            c.IASetInputLayout(p.AnalysisLayout);
            c.IASetVertexBuffer(0, analysis.VertexBuffer, AnalysisVertex.SizeInBytes, 0);
            c.VSSetShader(p.AnalysisVS);
            c.VSSetShaderResource(0, analysis.ShapeView!);
            c.OMSetDepthStencilState(p.DepthWrite, 0);
            c.OMSetBlendState(p.Opaque);
            if (s.ShowAnalysisSurfaces && analysis.Triangles != null)
            {
                SetDraw(DrawMode.Surface, s.ColorByMovement, s.LineDepthBias / 2); // in front of a floor or wall in the same plane, behind its own lines
                c.RSSetState(p.Solid);
                c.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                c.IASetIndexBuffer(analysis.Triangles, Vortice.DXGI.Format.R32_UInt, 0);
                c.DrawIndexed((uint)analysis.Layer.Triangles.Length, 0, 0);
                calls++;
                tris += analysis.Layer.Triangles.Length / 3;
            }
            if (s.ShowAnalysisLines && analysis.Lines != null)
            {
                SetDraw(DrawMode.Lines, s.ColorByMovement, s.LineDepthBias);
                c.RSSetState(p.Lines);
                c.IASetPrimitiveTopology(PrimitiveTopology.LineList);
                c.IASetIndexBuffer(analysis.Lines, Vortice.DXGI.Format.R32_UInt, 0);
                c.DrawIndexed((uint)analysis.Layer.Lines.Length, 0, 0);
                calls++;
                lines += analysis.Layer.Lines.Length / 2;
            }
            if (s.ShowAnalysisSurfaces && analysis.Marked != null)
            {
                // Faintly through whatever is in front of it, then fully where nothing is.
                c.RSSetState(p.Solid);
                c.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                c.IASetIndexBuffer(analysis.Marked, Vortice.DXGI.Format.R32_UInt, 0);
                c.OMSetDepthStencilState(p.NoDepth, 0);
                c.OMSetBlendState(p.AlphaBlend);
                SetDraw(DrawMode.Marked, false, 0, s.MarkColor with { W = 0.45f });
                c.DrawIndexed((uint)analysis.MarkedCount, 0, 0);
                c.OMSetDepthStencilState(p.DepthWrite, 0);
                c.OMSetBlendState(p.Opaque);
                SetDraw(DrawMode.Marked, false, s.LineDepthBias, s.MarkColor);
                c.DrawIndexed((uint)analysis.MarkedCount, 0, 0);
                calls += 2;
            }
            c.VSSetShaderResource(0, null!);
        }

        // 3. Glass, and the whole building when ghosted: blended, depth tested, not written.
        if (scene != null && s.ShowBuilding)
            DrawBuilding(scene, opaque: ghosted, transparent: true, p.DepthTestOnly, p.AlphaBlend, ref calls, ref tris);

        return new FrameStats(calls, tris, lines);
    }

    private void DrawBuilding(GpuScene scene, bool opaque, bool transparent, ID3D11DepthStencilState depth, ID3D11BlendState blend, ref int calls, ref long tris)
    {
        var c = _gpu.Context;
        var p = Pipeline;
        c.IASetInputLayout(p.BuildingLayout);
        c.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        c.VSSetShader(p.BuildingVS);
        c.RSSetState(p.Solid);
        c.OMSetDepthStencilState(depth, 0);
        c.OMSetBlendState(blend);
        SetDraw(DrawMode.Building, false, 0f);
        foreach (var b in scene.Batches)
        {
            if (b.IndexBuffer == null) continue;
            _vbs[0] = b.VertexBuffer;
            _vbs[1] = b.Instances;
            c.IASetVertexBuffers(0, 2, _vbs, BuildingStrides, ZeroOffsets);
            c.IASetIndexBuffer(b.IndexBuffer, b.IndexFormat, 0);
            if (opaque && b.OpaqueCount > 0)
            {
                c.DrawIndexedInstanced((uint)b.OpaqueCount, (uint)b.InstanceCount, 0, 0, 0);
                calls++;
                tris += (long)b.OpaqueCount / 3 * b.InstanceCount;
            }
            if (transparent && b.TransparentCount > 0)
            {
                c.DrawIndexedInstanced((uint)b.TransparentCount, (uint)b.InstanceCount, (uint)b.OpaqueCount, 0, 0);
                calls++;
                tris += (long)b.TransparentCount / 3 * b.InstanceCount;
            }
        }
        _vbs[0] = null!;
        _vbs[1] = null!;
    }

    private void SetDraw(DrawMode mode, bool useColorMap, float depthBias, Vector4? color = null)
    {
        var d = new DrawConstants { Mode = (uint)mode, UseColorMap = useColorMap ? 1u : 0u, DepthBias = depthBias, Color = color ?? Vector4.One };
        _gpu.Context.UpdateSubresource(in d, Pipeline.DrawBuffer);
    }

    public void Dispose() => Pipeline.Dispose();
}

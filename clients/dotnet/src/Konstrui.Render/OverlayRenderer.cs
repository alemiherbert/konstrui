using System.Runtime.InteropServices;
using Konstrui.Scene;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Konstrui.Render;

/// <summary>
/// Draws the view cube over the finished scene. It is drawn on its own first, twice as fine as the
/// screen and multisampled, so its thin lines and small words are smooth even where the scene is not
/// (the software renderer). That picture is then laid over the scene as a whole, so that when it is
/// half clear its parts do not show through each other.
/// </summary>
public sealed class OverlayRenderer : IDisposable
{
    private const int MostCorners = 6144, Finer = 2;
    private readonly GpuDevice _gpu;
    private readonly Pipeline _shared;
    private readonly ID3D11VertexShader _vs, _layerVS;
    private readonly ID3D11PixelShader _ps, _layerPS;
    private readonly ID3D11InputLayout _layout;
    private readonly ID3D11Buffer _corners;
    private readonly ID3D11SamplerState _labelSampler, _layerSampler;
    private readonly ID3D11DepthStencilState _noDepth;
    private readonly ID3D11BlendState _over;
    private ID3D11Texture2D? _labels, _drawn, _smooth;
    private ID3D11ShaderResourceView? _labelView, _smoothView;
    private ID3D11RenderTargetView? _drawnView;
    private int _side;

    public OverlayRenderer(GpuDevice gpu, Pipeline shared)
    {
        _gpu = gpu;
        _shared = shared;
        var d = gpu.Device;
        var vs = Pipeline.Compile(ShaderSource.OverlayVertex, ShaderSource.VertexProfile);
        _vs = d.CreateVertexShader(vs.Span);
        _ps = d.CreatePixelShader(Pipeline.Compile(ShaderSource.OverlayPixel, ShaderSource.PixelProfile).Span);
        _layerVS = d.CreateVertexShader(Pipeline.Compile(ShaderSource.LayerVertex, ShaderSource.VertexProfile).Span);
        _layerPS = d.CreatePixelShader(Pipeline.Compile(ShaderSource.LayerPixel, ShaderSource.PixelProfile).Span);
        _layout = d.CreateInputLayout(new[]
        {
            new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, 0, 0, InputClassification.PerVertexData, 0),
            new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, OverlayVertex.OffsetLabel, 0, InputClassification.PerVertexData, 0),
            new InputElementDescription("COLOR", 0, Format.R8G8B8A8_UNorm, OverlayVertex.OffsetFill, 0, InputClassification.PerVertexData, 0),
            new InputElementDescription("COLOR", 1, Format.R8G8B8A8_UNorm, OverlayVertex.OffsetInk, 0, InputClassification.PerVertexData, 0),
        }, vs.Span);
        _corners = d.CreateBuffer(new BufferDescription(MostCorners * OverlayVertex.SizeInBytes, BindFlags.VertexBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));
        _labelSampler = d.CreateSamplerState(new SamplerDescription(Filter.Anisotropic, TextureAddressMode.Clamp, 0, 8));
        _layerSampler = d.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Clamp));
        _noDepth = d.CreateDepthStencilState(DepthStencilDescription.None);
        // Colours already multiplied by their opacity: the only kind that can be laid over twice and stay right.
        _over = d.CreateBlendState(new BlendDescription(Blend.One, Blend.InverseSourceAlpha));
    }

    /// <summary>Sets the picture the words come from: one byte a pixel, 0 for none to 255 for ink, rows from the top.</summary>
    public unsafe void SetLabels(ReadOnlySpan<byte> labels, int width, int height)
    {
        if (width <= 0 || height <= 0 || labels.Length != width * height) throw new ArgumentException("The label picture is not of the size given.");
        _labelView?.Dispose();
        _labels?.Dispose();
        // Halved a few times, so small labels stay smooth; not further, where neighbours would run together.
        var levels = Halves(labels.ToArray(), width, height);
        var pins = levels.Select(l => GCHandle.Alloc(l.Pixels, GCHandleType.Pinned)).ToArray();
        try
        {
            _labels = _gpu.Device.CreateTexture2D(new Texture2DDescription(Format.R8_UNorm, (uint)width, (uint)height, 1, (uint)levels.Count, BindFlags.ShaderResource, ResourceUsage.Immutable),
                levels.Select((l, i) => new SubresourceData(pins[i].AddrOfPinnedObject(), (uint)l.Width)).ToArray());
        }
        finally { foreach (var p in pins) p.Free(); }
        _labelView = _gpu.Device.CreateShaderResourceView(_labels);
    }

    /// <summary>Lays the triangles over a square of the target.</summary>
    /// <param name="left">The square's left edge, pixels; it may lie partly outside.</param>
    /// <param name="opacity">Of the whole, 0 to 1.</param>
    public unsafe void Draw(RenderTarget target, int left, int top, int side, ReadOnlySpan<OverlayVertex> corners, float opacity)
    {
        var count = Math.Min(corners.Length, MostCorners) / 3 * 3;
        if (count == 0 || side <= 0 || opacity <= 0 || _labelView == null) return;
        Fit(side);
        var c = _gpu.Context;
        var map = c.Map(_corners, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        corners[..count].CopyTo(new Span<OverlayVertex>((void*)map.DataPointer, count));
        c.Unmap(_corners, 0);

        c.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        c.RSSetState(_shared.Solid);
        c.OMSetBlendState(_over);
        c.OMSetDepthStencilState(_noDepth, 0);

        // The cube by itself.
        c.OMSetRenderTargets(_drawnView!, null);
        c.RSSetViewport(new Viewport(0, 0, side * Finer, side * Finer, 0, 1));
        c.ClearRenderTargetView(_drawnView!, new Color4(0, 0, 0, 0));
        c.IASetInputLayout(_layout);
        c.IASetVertexBuffer(0, _corners, OverlayVertex.SizeInBytes, 0);
        c.VSSetShader(_vs);
        c.PSSetShader(_ps);
        c.PSSetShaderResource(1, _labelView);
        c.PSSetSampler(0, _labelSampler);
        c.Draw((uint)count, 0);
        if (_drawn != _smooth) c.ResolveSubresource(_smooth!, 0, _drawn!, 0, Format.B8G8R8A8_UNorm);

        // That picture over the scene.
        target.Resume();
        c.RSSetViewport(new Viewport(left, top, side, side, 0, 1));
        c.IASetInputLayout(null);
        c.VSSetShader(_layerVS);
        c.PSSetShader(_layerPS);
        c.PSSetShaderResource(2, _smoothView!);
        c.PSSetSampler(1, _layerSampler);
        var share = new DrawConstants { Color = new System.Numerics.Vector4(Math.Clamp(opacity, 0, 1)) };
        c.UpdateSubresource(in share, _shared.DrawBuffer);
        c.PSSetConstantBuffer(1, _shared.DrawBuffer);
        c.Draw(3, 0);
        c.PSSetShaderResource(2, null!); // it is drawn into again next time
        target.Resume();
    }

    private void Fit(int side)
    {
        if (side == _side) return;
        ReleaseLayer();
        var d = _gpu.Device;
        var size = (uint)(side * Finer);
        var samples = _gpu.SampleCount(4);
        _smooth = d.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, size, size, 1, 1, BindFlags.ShaderResource | BindFlags.RenderTarget));
        _drawn = samples > 1 ? d.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, size, size, 1, 1, BindFlags.RenderTarget, ResourceUsage.Default, CpuAccessFlags.None, (uint)samples, 0, ResourceOptionFlags.None)) : _smooth;
        _drawnView = d.CreateRenderTargetView(_drawn);
        _smoothView = d.CreateShaderResourceView(_smooth);
        _side = side;
    }

    private void ReleaseLayer()
    {
        _side = 0;
        _drawnView?.Dispose(); _drawnView = null;
        _smoothView?.Dispose(); _smoothView = null;
        if (_drawn != _smooth) _drawn?.Dispose();
        _drawn = null;
        _smooth?.Dispose(); _smooth = null;
    }

    private static List<(byte[] Pixels, int Width, int Height)> Halves(byte[] first, int width, int height)
    {
        var all = new List<(byte[] Pixels, int Width, int Height)> { (first, width, height) };
        while (all.Count < 5 && all[^1] is { Width: >= 2, Height: >= 2 } last)
        {
            int w = last.Width / 2, h = last.Height / 2;
            var half = new byte[w * h];
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var i = 2 * y * last.Width + 2 * x;
                    half[y * w + x] = (byte)((last.Pixels[i] + last.Pixels[i + 1] + last.Pixels[i + last.Width] + last.Pixels[i + last.Width + 1] + 2) / 4);
                }
            all.Add((half, w, h));
        }
        return all;
    }

    public void Dispose()
    {
        ReleaseLayer();
        _labelView?.Dispose();
        _labels?.Dispose();
        foreach (var x in new IDisposable[] { _vs, _ps, _layerVS, _layerPS, _layout, _corners, _labelSampler, _layerSampler, _noDepth, _over }) x.Dispose();
    }
}

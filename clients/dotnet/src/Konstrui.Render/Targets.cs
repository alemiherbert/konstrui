using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Konstrui.Render;

/// <summary>A colour target and depth buffer to draw into, multisampled when the card allows.</summary>
public abstract class RenderTarget : IDisposable
{
    protected RenderTarget(GpuDevice gpu, int samples)
    {
        Gpu = gpu;
        Samples = gpu.SampleCount(samples);
    }

    protected GpuDevice Gpu { get; }
    public int Samples { get; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public float Aspect => Height > 0 ? (float)Width / Height : 1f;

    private ID3D11Texture2D? _msaa;
    private ID3D11Texture2D? _depth;
    public ID3D11RenderTargetView? ColorView { get; private set; }
    public ID3D11DepthStencilView? DepthView { get; private set; }

    /// <summary>Bytes the targets take on the card.</summary>
    public long Bytes => (long)Width * Height * (Samples * 8 + 4);

    /// <summary>The single-sample texture the frame ends in (swap chain buffer or offscreen texture).</summary>
    protected abstract ID3D11Texture2D Resolved { get; }

    protected void CreateViews(int width, int height)
    {
        ReleaseViews();
        Width = Math.Max(width, 1);
        Height = Math.Max(height, 1);
        var d = Gpu.Device;
        if (Samples > 1)
        {
            _msaa = d.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)Width, (uint)Height, 1, 1, BindFlags.RenderTarget, ResourceUsage.Default, CpuAccessFlags.None, (uint)Samples, 0, ResourceOptionFlags.None));
            ColorView = d.CreateRenderTargetView(_msaa);
        }
        else ColorView = d.CreateRenderTargetView(Resolved);
        _depth = d.CreateTexture2D(new Texture2DDescription(Format.D32_Float, (uint)Width, (uint)Height, 1, 1, BindFlags.DepthStencil, ResourceUsage.Default, CpuAccessFlags.None, (uint)Samples, 0, ResourceOptionFlags.None));
        DepthView = d.CreateDepthStencilView(_depth);
    }

    /// <summary>Binds the targets and clears them: colour to <paramref name="background"/>, depth to 0 (far, reversed).</summary>
    public void Begin(Color4 background)
    {
        var c = Gpu.Context;
        c.OMSetRenderTargets(ColorView!, DepthView);
        c.RSSetViewport(new Viewport(0, 0, Width, Height, 0, 1));
        c.ClearRenderTargetView(ColorView!, background);
        c.ClearDepthStencilView(DepthView!, DepthStencilClearFlags.Depth, 0f, 0);
    }

    /// <summary>Binds the targets again as they are, after drawing somewhere else.</summary>
    public void Resume()
    {
        Gpu.Context.OMSetRenderTargets(ColorView!, DepthView);
        Gpu.Context.RSSetViewport(new Viewport(0, 0, Width, Height, 0, 1));
    }

    /// <summary>Resolves multisampling into the single-sample texture.</summary>
    protected void Resolve()
    {
        if (_msaa != null) Gpu.Context.ResolveSubresource(Resolved, 0, _msaa, 0, Format.B8G8R8A8_UNorm);
    }

    protected void ReleaseViews()
    {
        Gpu.Context.OMSetRenderTargets((ID3D11RenderTargetView)null!, null);
        ColorView?.Dispose(); ColorView = null;
        DepthView?.Dispose(); DepthView = null;
        _msaa?.Dispose(); _msaa = null;
        _depth?.Dispose(); _depth = null;
    }

    public virtual void Dispose() => ReleaseViews();
}

/// <summary>Draws into a texture and reads the pixels back: for tests and saving pictures.</summary>
public sealed class OffscreenTarget : RenderTarget
{
    private readonly ID3D11Texture2D _texture;
    private readonly ID3D11Texture2D _staging;

    public OffscreenTarget(GpuDevice gpu, int width, int height, int samples = 1) : base(gpu, samples)
    {
        var d = gpu.Device;
        _texture = d.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)Math.Max(width, 1), (uint)Math.Max(height, 1), 1, 1, BindFlags.RenderTarget, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.None));
        _staging = d.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)Math.Max(width, 1), (uint)Math.Max(height, 1), 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read, 1, 0, ResourceOptionFlags.None));
        CreateViews(width, height);
    }

    protected override ID3D11Texture2D Resolved => _texture;

    /// <summary>The finished picture, BGRA, row after row, top first.</summary>
    public unsafe byte[] ReadPixels()
    {
        Resolve();
        var c = Gpu.Context;
        c.CopyResource(_staging, _texture);
        var map = c.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var pixels = new byte[Width * Height * 4];
            for (var y = 0; y < Height; y++)
                new ReadOnlySpan<byte>((byte*)map.DataPointer + (long)y * map.RowPitch, Width * 4).CopyTo(pixels.AsSpan(y * Width * 4));
            return pixels;
        }
        finally
        {
            c.Unmap(_staging, 0);
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        _staging.Dispose();
        _texture.Dispose();
    }
}

/// <summary>Draws into a window through a flip-model swap chain.</summary>
public sealed class SwapChainTarget : RenderTarget
{
    private readonly IDXGISwapChain1 _swap;
    private ID3D11Texture2D? _back;

    public SwapChainTarget(GpuDevice gpu, IntPtr hwnd, int width, int height, int samples = 4) : base(gpu, samples)
    {
        var desc = new SwapChainDescription1((uint)Math.Max(width, 1), (uint)Math.Max(height, 1), Format.B8G8R8A8_UNorm, false,
            Usage.RenderTargetOutput, 2, Scaling.Stretch, SwapEffect.FlipDiscard, AlphaMode.Ignore, SwapChainFlags.None);
        _swap = gpu.Factory.CreateSwapChainForHwnd(gpu.Device, hwnd, desc, null, null);
        // Stop DXGI making the window full screen on Alt+Enter.
        gpu.Factory.MakeWindowAssociation(hwnd, WindowAssociationFlags.IgnoreAltEnter);
        _back = _swap.GetBuffer<ID3D11Texture2D>(0);
        CreateViews(width, height);
    }

    protected override ID3D11Texture2D Resolved => _back!;

    public void Resize(int width, int height)
    {
        width = Math.Max(width, 1);
        height = Math.Max(height, 1);
        if (width == Width && height == Height) return;
        ReleaseViews();
        _back?.Dispose();
        _back = null;
        Gpu.Context.Flush();
        _swap.ResizeBuffers(2, (uint)width, (uint)height, Format.B8G8R8A8_UNorm, SwapChainFlags.None).CheckError();
        _back = _swap.GetBuffer<ID3D11Texture2D>(0);
        CreateViews(width, height);
    }

    /// <summary>Shows the frame, waiting for the screen's refresh. Returns the result: a lost device needs a new one.</summary>
    public SharpGen.Runtime.Result Present()
    {
        Resolve();
        return _swap.Present(1, PresentFlags.None);
    }

    public override void Dispose()
    {
        base.Dispose();
        _back?.Dispose();
        _swap.Dispose();
    }
}

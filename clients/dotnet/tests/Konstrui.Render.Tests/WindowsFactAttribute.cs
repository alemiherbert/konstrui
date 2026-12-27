namespace Konstrui.Render.Tests;

/// <summary>A test that needs Direct3D: runs on Windows (on WARP, Windows' software renderer, so no card is needed), skipped elsewhere.</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Direct3D 11 runs on Windows only.";
    }
}

/// <summary>One WARP device shared by a test class.</summary>
public sealed class WarpFixture : IDisposable
{
    public WarpFixture()
    {
        if (!OperatingSystem.IsWindows()) return;
        Gpu = GpuDevice.Create(useWarp: true);
        Renderer = new SceneRenderer(Gpu);
    }

    public GpuDevice? Gpu { get; }
    public SceneRenderer? Renderer { get; }

    public void Dispose()
    {
        Renderer?.Dispose();
        Gpu?.Dispose();
    }
}

namespace Konstrui.Render.Tests;

/// <summary>A test that needs Direct3D: runs on Windows (on WARP, Windows' software renderer, so no card is needed), skipped elsewhere.</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Direct3D 11 runs on Windows only.";
    }
}

/// <summary>
/// One device shared by a test class: WARP, or one of the computer's own graphics cards when the
/// environment variable KONSTRUI_TEST_GPU is set: 1 for the best card, or part of a card's name
/// (for example Intel) for that one.
/// </summary>
public sealed class WarpFixture : IDisposable
{
    private static string Choice => Environment.GetEnvironmentVariable("KONSTRUI_TEST_GPU")?.Trim() ?? "";
    public static bool UseCard => Choice is not ("" or "0");

    public WarpFixture()
    {
        if (!OperatingSystem.IsWindows()) return;
        Gpu = GpuDevice.Create(Choice == "1" ? null : Choice, useWarp: !UseCard);
        if (UseCard && Choice != "1" && !Gpu.Adapter.Description.Contains(Choice, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"No graphics card named {Choice} could be used; got {Gpu.Adapter.Description}.");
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

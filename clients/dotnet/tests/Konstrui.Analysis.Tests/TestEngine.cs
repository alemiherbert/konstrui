namespace Konstrui.Analysis.Tests;

/// <summary>Konstrui's engine: KONSTRUI_ENGINE_EXE, or the repository's target/release build.</summary>
internal static class TestEngine
{
    public static string? Path { get; } = Find();

    private static string? Find()
    {
        if (Environment.GetEnvironmentVariable("KONSTRUI_ENGINE_EXE") is { Length: > 0 } given && File.Exists(given)) return given;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (System.IO.Path.Combine(dir.FullName, "target", "release", OperatingSystem.IsWindows() ? "konstrui-engine.exe" : "konstrui-engine") is var p && File.Exists(p)) return p;
        return null;
    }
}

/// <summary>A test that needs the engine. Without one it shows as skipped, never as passed.</summary>
internal sealed class EngineFactAttribute : FactAttribute
{
    public EngineFactAttribute() { if (TestEngine.Path == null) Skip = "Konstrui's engine is not built: cargo build --release -p konstrui-engine-host"; }
}

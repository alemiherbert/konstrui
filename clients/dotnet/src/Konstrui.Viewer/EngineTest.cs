using System.Text;
using Konstrui.Display;
using Konstrui.Engine;

namespace Konstrui.Viewer;

/// <summary>
/// Runs Konstrui's engine for the mode shapes of a generated test building. Revit models are not
/// sent to the engine yet (there is no mesher), so this shows real engine results on a model the
/// engine can take today. Runs off every UI thread.
/// </summary>
internal static class EngineTest
{
    public static string? FindEngine()
    {
        var env = Environment.GetEnvironmentVariable("KONSTRUI_ENGINE_EXE");
        if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
        // Beside this program, or beside the add-in, which keeps this program in a folder of its own.
        var here = AppContext.BaseDirectory;
        return new[] { here, Path.Combine(here, "..") }.Select(d => Path.GetFullPath(Path.Combine(d, "konstrui-engine.exe"))).FirstOrDefault(File.Exists);
    }

    public static async Task<(DisplayMesh Mesh, IReadOnlyList<ModeShape> Modes)> RunAsync(string exe, CancellationToken cancel)
    {
        var sb = new SyntheticBuilding(3, 3, 5, 6);
        using var client = new EngineClient(new EngineClientOptions { ExecutablePath = exe, RequestTimeout = TimeSpan.FromMinutes(2) });
        var input = Encoding.UTF8.GetBytes($"{{\"solver\":{sb.EngineModelJson(withSlabLoad: false)},\"densities\":{{\"1\":2500}}}}");
        using var result = await client.CallAsync("modal3d", input, new AnalysisOptions { NumModes = 6 }, cancel).ConfigureAwait(false);
        using var doc = result.Parse();
        return (sb.Mesh, EngineResults.Modes(doc.RootElement, sb.Mesh));
    }
}

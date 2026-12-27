using System.Text;
using System.Text.Json;
using Konstrui.Engine;

namespace Konstrui.Display.Tests;

internal static class EnginePath
{
    public static string? Find()
    {
        var env = Environment.GetEnvironmentVariable("KONSTRUI_ENGINE_EXE");
        if (!string.IsNullOrEmpty(env)) return env;
        var exe = OperatingSystem.IsWindows() ? "konstrui-engine.exe" : "konstrui-engine";
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            foreach (var profile in new[] { "release", "debug" })
            {
                var p = Path.Combine(dir.FullName, "target", profile, exe);
                if (File.Exists(p)) return p;
            }
        return null;
    }

    public static string Require() =>
        Find() ?? throw new InvalidOperationException("Build the engine first (cargo build --release -p konstrui-engine-host) or set KONSTRUI_ENGINE_EXE.");
}

/// <summary>The display path end to end: synthetic building → engine → mesh, deflections and mode shapes.</summary>
public class EngineTests
{
    private static EngineClient Client() => new(new EngineClientOptions { ExecutablePath = EnginePath.Require(), RequestTimeout = TimeSpan.FromMinutes(3) });

    private static byte[] Wrap(string model, string? extra = null) =>
        Encoding.UTF8.GetBytes(extra == null ? model : $"{{\"solver\":{model},{extra}}}");

    [Fact]
    public async Task Linear_deflections_map_onto_the_mesh()
    {
        var sb = new SyntheticBuilding(2, 2, 2, 4);
        await using var c = Client();
        using var r = await c.CallAsync("linear3d", Wrap(sb.EngineModelJson()));
        using var doc = r.Parse();
        var f = NodalField.FromDisplacements(doc.RootElement.GetProperty("displacements"), sb.Mesh);
        var p = sb.Mesh.Positions;
        float minZ = 0;
        for (var i = 0; i < sb.Mesh.NodeCount; i++)
        {
            if (p[3 * i + 2] == 0) Assert.Equal(0f, f.Values[3 * i + 2]); // fixed bases do not move
            minZ = Math.Min(minZ, f.Values[3 * i + 2]);
        }
        Assert.True(minZ < 0, "the slabs sag under their downward load");
        // Symmetric building, symmetric load: a node and its mirror across x = 6 m move as mirror images.
        var at = new Dictionary<(int, int, int), int>();
        int Key(float v) => (int)Math.Round(v * 1000);
        for (var i = 0; i < sb.Mesh.NodeCount; i++) at[(Key(p[3 * i]), Key(p[3 * i + 1]), Key(p[3 * i + 2]))] = i;
        var tol = 1e-4f * -minZ;
        for (var i = 0; i < sb.Mesh.NodeCount; i++)
        {
            var j = at[(Key(12f - p[3 * i]), Key(p[3 * i + 1]), Key(p[3 * i + 2]))];
            Assert.Equal(-f.Values[3 * i], f.Values[3 * j], tol);
            Assert.Equal(f.Values[3 * i + 1], f.Values[3 * j + 1], tol);
            Assert.Equal(f.Values[3 * i + 2], f.Values[3 * j + 2], tol);
        }
        // Shell results carry a von Mises value per corner, ready for colouring.
        var quads = doc.RootElement.GetProperty("quadStresses");
        Assert.Equal(sb.Mesh.TriangleCount / 2, quads.GetArrayLength());
    }

    [Fact]
    public async Task Mode_shapes_animate_on_the_mesh()
    {
        var sb = new SyntheticBuilding(3, 3, 4, 3);
        await using var c = Client();
        using var r = await c.CallAsync("modal3d", Wrap(sb.EngineModelJson(withSlabLoad: false), "\"densities\":{\"1\":2500}"),
            new AnalysisOptions { NumModes = 6 });
        using var doc = r.Parse();
        var modes = EngineResults.Modes(doc.RootElement, sb.Mesh);
        Assert.Equal(6, modes.Count);
        for (var i = 0; i < modes.Count; i++)
        {
            Assert.True(modes[i].Period > 0);
            if (i > 0) Assert.True(modes[i].Period <= modes[i - 1].Period * (1 + 1e-9), "periods come longest first");
            Assert.True(modes[i].Shape.MaxMagnitude() > 0);
        }
        // Mode 1 of a square building is a sway: the roof moves sideways more than the floors below.
        var shape = modes[0].Shape.Values;
        var p = sb.Mesh.Positions;
        double Sway(double z) => Enumerable.Range(0, sb.Mesh.NodeCount)
            .Where(i => Math.Abs(p[3 * i + 2] - z) < 1e-4)
            .Average(i => Math.Sqrt(shape[3 * i] * shape[3 * i] + shape[3 * i + 1] * shape[3 * i + 1]));
        Assert.True(Sway(sb.Height) > Sway(sb.StoreyHeight));

        // One animation frame: positions move by the scaled shape and stay finite.
        var scale = Deformation.SuggestScale(sb.Mesh, modes[0].Shape);
        var anim = new ModeAnimation(2.0);
        var frame = new float[p.Length];
        Deformation.Apply(p, shape, scale * anim.Factor(0.5), frame);
        Assert.All(frame, v => Assert.True(float.IsFinite(v)));
        var moved = Enumerable.Range(0, sb.Mesh.NodeCount).Max(i =>
            MathF.Sqrt(MathF.Pow(frame[3 * i] - p[3 * i], 2) + MathF.Pow(frame[3 * i + 1] - p[3 * i + 1], 2) + MathF.Pow(frame[3 * i + 2] - p[3 * i + 2], 2)));
        Assert.Equal(0.05f * sb.Mesh.Size(), moved, 2);
    }
}

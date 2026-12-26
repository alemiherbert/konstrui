using Konstrui.Engine.Model;

namespace Konstrui.Engine.Tests;

internal static class Engine
{
    /// <summary>The engine binary: KONSTRUI_ENGINE_EXE, or the repository's target/release (then debug) build.</summary>
    public static string Path { get; } = Find();

    private static string Find()
    {
        var env = Environment.GetEnvironmentVariable("KONSTRUI_ENGINE_EXE");
        if (!string.IsNullOrEmpty(env)) return env;
        var exe = OperatingSystem.IsWindows() ? "konstrui-engine.exe" : "konstrui-engine";
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            foreach (var profile in new[] { "release", "debug" })
            {
                var p = System.IO.Path.Combine(dir.FullName, "target", profile, exe);
                if (File.Exists(p)) return p;
            }
        }
        throw new InvalidOperationException("Build the engine first (cargo build --release -p konstrui-engine-host) or set KONSTRUI_ENGINE_EXE.");
    }

    public static EngineClientOptions Options(bool hooks = false, TimeSpan? timeout = null, bool restart = true, long? recycleAbove = null, List<string>? log = null) => new()
    {
        ExecutablePath = Path,
        EnvironmentVariables = hooks ? new Dictionary<string, string> { ["KONSTRUI_ENGINE_TEST_HOOKS"] = "1" } : new Dictionary<string, string>(),
        RequestTimeout = timeout ?? TimeSpan.FromMinutes(2),
        RestartAutomatically = restart,
        RecycleAboveBytes = recycleAbove,
        Log = log == null ? null : line => { lock (log) log.Add(line); },
    };

    public static EngineClient Client(bool hooks = false, TimeSpan? timeout = null, bool restart = true) => new(Options(hooks, timeout, restart));
}

internal static class Models
{
    public const double EMPa = 200_000;
    public const double E = 200e6; // kN/m²
    public const double A = 0.01, I = 1e-4, J = 1e-5;

    /// <summary>A cantilever along x, fixed at node 1, with a tip load fz (kN) at the free end.</summary>
    public static FrameModel3D Cantilever(int n, double length, double fz)
    {
        var m = new FrameModel3D();
        m.AddMaterial(1, EMPa, 0.3);
        m.AddSection(1, A, I, I, J);
        for (var i = 0; i <= n; i++) m.AddNode(i + 1, length * i / n, 0, 0);
        for (var i = 1; i <= n; i++) m.AddFrame(i, i, i + 1, 1, 1);
        m.AddFixedSupport(1);
        m.AddNodalLoad(n + 1, fz: fz);
        return m;
    }

    /// <summary>A simply supported beam along x with a uniform load q (kN/m, local z, downward when negative).</summary>
    public static FrameModel3D SimpleBeam(int n, double length, double q)
    {
        var m = new FrameModel3D();
        m.AddMaterial(1, EMPa, 0.3);
        m.AddSection(1, A, I, I, J);
        for (var i = 0; i <= n; i++) m.AddNode(i + 1, length * i / n, 0, 0);
        for (var i = 1; i <= n; i++)
        {
            m.AddFrame(i, i, i + 1, 1, 1);
            m.AddUniformLoad(i, qz: q);
        }
        m.AddSupport(new Support3D { NodeId = 1, Rx = true, Ry = true, Rz = true, Rrx = true });
        m.AddSupport(new Support3D { NodeId = n + 1, Ry = true, Rz = true });
        return m;
    }

    /// <summary>A vertical cantilever column along z with an axial load p (kN, compression when negative).</summary>
    public static FrameModel3D Column(int n, double height, double p)
    {
        var m = new FrameModel3D();
        m.AddMaterial(1, EMPa, 0.3);
        m.AddSection(1, A, I, I, J);
        for (var i = 0; i <= n; i++) m.AddNode(i + 1, 0, 0, height * i / n);
        for (var i = 1; i <= n; i++) m.AddFrame(i, i, i + 1, 1, 1);
        m.AddFixedSupport(1);
        m.AddNodalLoad(n + 1, fz: p);
        return m;
    }

    /// <summary>
    /// A regular concrete building frame: bays of 6 m, storeys of 3.5 m, columns and beams split into
    /// <paramref name="split"/> elements, gravity on every beam and wind at each floor.
    /// </summary>
    public static FrameModel3D Building(int baysX, int baysY, int storeys, int split = 1)
    {
        var m = new FrameModel3D();
        m.AddMaterial(1, 30_000, 0.2);
        m.AddSection(1, 0.16, 2.13e-3, 2.13e-3, 3.6e-3);  // 400x400 column
        m.AddSection(2, 0.12, 1.6e-3, 0.4e-3, 1.1e-3);    // 300x400 beam
        int node = 0, elem = 0;
        var grid = new int[baysX + 1, baysY + 1, storeys + 1];
        for (var k = 0; k <= storeys; k++)
            for (var j = 0; j <= baysY; j++)
                for (var i = 0; i <= baysX; i++)
                {
                    grid[i, j, k] = ++node;
                    m.AddNode(node, 6.0 * i, 6.0 * j, 3.5 * k);
                    if (k == 0) m.AddFixedSupport(node);
                }
        void Member(int a, int b, int section, double q)
        {
            var na = m.Nodes[a.ToString()];
            var nb = m.Nodes[b.ToString()];
            var prev = a;
            for (var s = 1; s <= split; s++)
            {
                int next;
                if (s == split) next = b;
                else
                {
                    next = ++node;
                    var t = (double)s / split;
                    m.AddNode(next, na.X + (nb.X - na.X) * t, na.Y + (nb.Y - na.Y) * t, na.Z + (nb.Z - na.Z) * t);
                }
                m.AddFrame(++elem, prev, next, 1, section);
                if (q != 0) m.AddUniformLoad(elem, qz: q);
                prev = next;
            }
        }
        for (var k = 1; k <= storeys; k++)
        {
            for (var j = 0; j <= baysY; j++)
                for (var i = 0; i <= baysX; i++)
                {
                    Member(grid[i, j, k - 1], grid[i, j, k], 1, 0);
                    if (i < baysX) Member(grid[i, j, k], grid[i + 1, j, k], 2, -15);
                    if (j < baysY) Member(grid[i, j, k], grid[i, j + 1, k], 2, -15);
                }
            m.AddNodalLoad(grid[0, 0, k], fx: 20, fy: 10);
        }
        return m;
    }
}

internal static class Close
{
    public static void Rel(double expected, double actual, double tol, string what = "")
    {
        var err = Math.Abs(actual - expected) / Math.Max(Math.Abs(expected), 1e-300);
        Assert.True(err <= tol, $"{what}: expected {expected}, got {actual} (relative error {err:E2}, allowed {tol:E2})");
    }
}

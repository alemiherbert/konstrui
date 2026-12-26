// Measures what running the engine as a separate program costs on realistic building models.
// Usage: dotnet run -c Release -- [path-to-konstrui-engine] [--quick | --memory | --memraw | --memdeser]
//   --quick     only the three smaller models
//   --memory    what the C# process keeps after repeated typed analyses of a 10,000-node model
//   --memraw / --memdeser   the same for the call alone and for reading results alone
using System.Diagnostics;
using System.Text.Json;
using Konstrui.Engine;
using Konstrui.Engine.Model;

var exe = args.Length > 0 && !args[0].StartsWith('-') ? args[0] : FindEngine();
var sizes = new List<(int bx, int by, int st, int split)>
{
    (3, 3, 4, 1),
    (6, 6, 8, 2),
    (10, 10, 12, 2),
    (12, 12, 16, 2),
    (15, 15, 20, 2),
};
if (args.Contains("--quick")) sizes = sizes.Take(3).ToList();

if (args.Contains("--memraw") || args.Contains("--memdeser"))
{
    await using var m = new EngineClient(new EngineClientOptions { ExecutablePath = exe });
    var model = Building(12, 12, 16, 2);
    byte[]? json = null;
    if (args.Contains("--memdeser")) using (var raw = await m.CallAsync("linear3d", model, EngineJson.Default.FrameModel3D)) json = raw.Json.ToArray();
    var before = GC.GetTotalMemory(forceFullCollection: true);
    for (var i = 1; i <= 3; i++)
    {
        if (json == null) { using var raw = await m.CallAsync("linear3d", model, EngineJson.Default.FrameModel3D); }
        else Deser(json);
        Console.WriteLine($"{(json == null ? "raw call" : "deserialize")} {i}: kept {Mb(GC.GetTotalMemory(true) - before)}");
    }
    return;
}

if (args.Contains("--memory"))
{
    // What the add-in's own process keeps after typed analyses, once results are dropped.
    await using var m = new EngineClient(new EngineClientOptions { ExecutablePath = exe });
    var model = Building(12, 12, 16, 2);
    var before = GC.GetTotalMemory(forceFullCollection: true);
    for (var i = 1; i <= 5; i++)
    {
        var allocatedBefore = GC.GetTotalAllocatedBytes(true);
        var held = await RunAndMeasure(m, model, before);
        var allocated = GC.GetTotalAllocatedBytes(true) - allocatedBefore;
        var kept = GC.GetTotalMemory(forceFullCollection: true) - before;
        Console.WriteLine($"run {i}: allocated {Mb(allocated)}, results in hand {Mb(held)}, kept after dropping them {Mb(Math.Max(0, kept))}");
    }
    return;
}

await using var client = new EngineClient(new EngineClientOptions { ExecutablePath = exe });
await client.StartAsync();
Console.WriteLine($"engine {client.Info!.EngineVersion}, host {client.Info!.HostVersion}, {Environment.ProcessorCount} cores");

// Small-call latency: the fixed cost of a round trip.
{
    for (var i = 0; i < 200; i++) await client.PingAsync();
    var sw = Stopwatch.StartNew();
    const int n = 5000;
    for (var i = 0; i < n; i++) await client.PingAsync();
    Console.WriteLine($"ping round trip: {sw.Elapsed.TotalMilliseconds * 1000 / n:F1} µs average over {n}");

    var small = Building(1, 1, 1, 1);
    for (var i = 0; i < 100; i++) await client.Linear3dAsync(small);
    sw.Restart();
    for (var i = 0; i < 2000; i++) await client.Linear3dAsync(small);
    Console.WriteLine($"one-bay frame linear3d round trip: {sw.Elapsed.TotalMilliseconds * 1000 / 2000:F1} µs average over 2000");
    using var one = await client.CallAsync("linear3d", small, EngineJson.Default.FrameModel3D);
    var os = one.Stats!;
    Console.WriteLine($"  of which host parse {os.ParseMs * 1000:F0} µs, engine solve {os.SolveMs * 1000:F0} µs, host write {os.WriteMs * 1000:F0} µs");
}

Console.WriteLine();
Console.WriteLine("| model | nodes | elements | DOF | request | response | C# serialize | host parse | engine solve | host write | C# parse results | total | overhead | engine peak memory | pipe + framing | C# allocated per run | C# memory kept after |");
Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
foreach (var (bx, by, st, split) in sizes)
{
    // A fresh engine per size so the peak memory belongs to this model alone.
    await using var c = new EngineClient(new EngineClientOptions { ExecutablePath = exe });
    await c.StartAsync();
    var model = Building(bx, by, st, split);

    // Warm the JSON code paths once on a tiny model.
    using (await c.CallAsync("linear3d", Building(1, 1, 1, 1), EngineJson.Default.FrameModel3D)) { }

    // Run twice and report the second, so one-time start-up costs (JIT, first page faults) don't count.
    var runs = model.Nodes.Count > 8_000 ? 1 : 5;
    var rows = new List<double[]>();
    long peak = 0, reqBytes = 0, resBytes = 0;
    var baseline = GC.GetTotalMemory(forceFullCollection: true); // the model itself and the client
    for (var warm = runs > 1 ? 0 : 1; warm <= runs; warm++)
    {
    var allocatedBefore = GC.GetTotalAllocatedBytes(true);
    var sw = Stopwatch.StartNew();
    var request = JsonSerializer.SerializeToUtf8Bytes(model, EngineJson.Default.FrameModel3D);
    var serializeMs = sw.Elapsed.TotalMilliseconds;

    sw.Restart();
    using var result = await c.CallAsync("linear3d", request);
    var callMs = sw.Elapsed.TotalMilliseconds;

    sw.Restart();
    var typed = result.Deserialize(EngineJson.Default.LinearResults3D);
    var parseMs = sw.Elapsed.TotalMilliseconds;

    var s = result.Stats!;
    var total = serializeMs + callMs + parseMs;
    var overhead = total - s.SolveMs;
    var transport = callMs - s.ParseMs - s.SolveMs - s.WriteMs;
    if (typed.Displacements.Count != model.Nodes.Count) throw new Exception("result is missing nodes");
    if (warm == 0 && runs > 1) continue;
    peak = Math.Max(peak, s.PeakRssBytes ?? 0); reqBytes = request.Length; resBytes = result.Json.Length;
    var allocated = GC.GetTotalAllocatedBytes(true) - allocatedBefore;
    result.Dispose();
    typed = null!;
    request = null!;
    var retained = GC.GetTotalMemory(forceFullCollection: true) - baseline;
    rows.Add(new[] { serializeMs, s.ParseMs, s.SolveMs, s.WriteMs, parseMs, total, overhead, transport, allocated, retained });
    }
    {
    double M(int i) { var v = rows.Select(r => r[i]).OrderBy(x => x).ToArray(); return v[v.Length / 2]; }
    var (serializeMs, pMs, sMs, wMs, parseMs, total, overhead, transport) = (M(0), M(1), M(2), M(3), M(4), M(5), M(6), M(7));
    var (allocated, retained) = (M(8), M(9));
    Console.WriteLine($"| {bx}×{by} bays, {st} storeys | {model.Nodes.Count:N0} | {model.Elements.Count:N0} | {model.Nodes.Count * 6:N0} | {Mb(reqBytes)} | {Mb(resBytes)} | {serializeMs:F0} ms | {pMs:F0} ms | {sMs:F0} ms | {wMs:F0} ms | {parseMs:F0} ms | {total:F0} ms | {overhead:F0} ms ({100 * overhead / total:F0}%) | {Mb(peak)} | {transport:F0} ms | {Mb((long)allocated)} | {Mb(Math.Max(0, (long)retained))} |");
    }
}

Console.WriteLine();
Console.WriteLine($"C# process peak working set: {Mb(Process.GetCurrentProcess().PeakWorkingSet64)}");

// Pure transport: echo payloads of growing size through the engine (needs the test hooks).
{
    await using var echo = new EngineClient(new EngineClientOptions
    {
        ExecutablePath = exe,
        EnvironmentVariables = new Dictionary<string, string> { ["KONSTRUI_ENGINE_TEST_HOOKS"] = "1" },
    });
    await echo.StartAsync();
    Console.WriteLine();
    Console.WriteLine("| echo payload | round trip (median) | throughput |");
    Console.WriteLine("|---|---|---|");
    foreach (var size in new[] { 1 << 10, 160 << 10, 2 << 20, 8 << 20, 64 << 20 })
    {
        var body = System.Text.Encoding.UTF8.GetBytes("{\"text\":\"" + new string('k', size) + "\"}");
        var times = new List<double>();
        for (var i = 0; i < 9; i++)
        {
            var t = Stopwatch.StartNew();
            using (await echo.CallRawAsync("test.echo", body)) { }
            if (i > 0) times.Add(t.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        var med = times[times.Count / 2];
        Console.WriteLine($"| {Mb(size)} | {med:F2} ms | {2.0 * size / 1048576 / (med / 1000):F0} MB/s both ways |");
    }
}



[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static void Deser(byte[] json) => GC.KeepAlive(JsonSerializer.Deserialize(json, EngineJson.Default.LinearResults3D));

// In its own method so no stack slot of the caller keeps the results alive.
[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static async Task<long> RunAndMeasure(EngineClient client, FrameModel3D model, long before)
{
    var r = await client.Linear3dAsync(model);
    var held = GC.GetTotalMemory(forceFullCollection: true) - before;
    GC.KeepAlive(r);
    return held;
}

static string Mb(long bytes) => bytes >= 1 << 20 ? $"{bytes / 1048576.0:F1} MB" : $"{bytes / 1024.0:F0} KB";

static string FindEngine()
{
    var env = Environment.GetEnvironmentVariable("KONSTRUI_ENGINE_EXE");
    if (!string.IsNullOrEmpty(env)) return env;
    var exe = OperatingSystem.IsWindows() ? "konstrui-engine.exe" : "konstrui-engine";
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
    {
        var p = Path.Combine(dir.FullName, "target", "release", exe);
        if (File.Exists(p)) return p;
    }
    throw new FileNotFoundException("Build the engine first: cargo build --release -p konstrui-engine-host");
}

static FrameModel3D Building(int baysX, int baysY, int storeys, int split)
{
    var m = new FrameModel3D();
    m.AddMaterial(1, 30_000, 0.2);
    m.AddSection(1, 0.16, 2.13e-3, 2.13e-3, 3.6e-3);
    m.AddSection(2, 0.12, 1.6e-3, 0.4e-3, 1.1e-3);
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

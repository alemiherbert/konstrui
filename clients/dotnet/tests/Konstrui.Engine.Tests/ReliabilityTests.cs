using System.Diagnostics;
using System.Text;
using Konstrui.Engine.Model;

namespace Konstrui.Engine.Tests;

/// <summary>Refusals, crashes, kills, timeouts, cancellation, restarts and bad engines.</summary>
public sealed class ReliabilityTests
{
    private static byte[] P(string json) => Encoding.UTF8.GetBytes(json);

    [Fact]
    public async Task Refusals_leave_the_engine_running()
    {
        await using var c = Engine.Client();
        await c.PingAsync();
        var pid = c.ProcessId;

        var e = await Assert.ThrowsAsync<EngineException>(() => c.CallAsync("linear3d", P("{\"nodes\":{}}")));
        Assert.Equal(EngineErrorCodes.InvalidInput, e.Code);

        e = await Assert.ThrowsAsync<EngineException>(() => c.CallAsync("noSuchMethod", P("{}")));
        Assert.Equal(EngineErrorCodes.UnknownMethod, e.Code);

        var noOptions = System.Text.Json.JsonSerializer.Serialize(new { input = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(Models.Column(5, 4, 100), EngineJson.Default.FrameModel3D)).RootElement });
        e = await Assert.ThrowsAsync<EngineException>(() => c.CallRawAsync("buckling3d", P(noOptions)));
        Assert.Contains("numModes", e.Message);

        var unsupported = Models.Cantilever(2, 3, -1);
        unsupported.Supports.Clear();
        e = await Assert.ThrowsAsync<EngineException>(() => c.Linear3dAsync(unsupported));
        Assert.Equal(EngineErrorCodes.AnalysisFailed, e.Code);

        e = await Assert.ThrowsAsync<EngineException>(() => c.CallAsync("linear3d", P("{not json")));
        Assert.Equal(EngineErrorCodes.BadRequest, e.Code);

        Assert.Equal(pid, c.ProcessId);
        Assert.Equal(1, c.Starts);
        await c.Linear3dAsync(Models.Cantilever(2, 3, -1));
    }

    [Fact]
    public async Task A_caught_panic_is_a_refusal_not_a_crash()
    {
        await using var c = Engine.Client(hooks: true);
        await c.PingAsync();
        var pid = c.ProcessId;
        var e = await Assert.ThrowsAsync<EngineException>(() => c.CallRawAsync("test.panic", P("{\"text\":\"kaboom\"}")));
        Assert.Equal(EngineErrorCodes.InternalPanic, e.Code);
        Assert.Contains("kaboom", e.Message);
        Assert.Equal(pid, c.ProcessId);
    }

    [Fact]
    public async Task A_crash_is_reported_with_stderr_and_the_next_call_restarts()
    {
        var log = new List<string>();
        await using var c = new EngineClient(Engine.Options(hooks: true, log: log));
        using (await c.CallRawAsync("test.print", P("{\"text\":\"last words before the crash\"}"))) { }
        var e = await Assert.ThrowsAsync<EngineCrashedException>(() => c.CallRawAsync("test.abort", null));
        Assert.Contains("last words before the crash", e.StderrTail);
        Assert.NotEqual(0, e.ExitCode ?? -1);
        Assert.Null(c.ProcessId);

        var r = await c.Linear3dAsync(Models.Cantilever(2, 3, -1));
        Assert.Equal(2, c.Starts);
        Assert.Contains(log, l => l.Contains("crashed"));
    }

    [Fact]
    public async Task Exit_codes_are_passed_on()
    {
        await using var c = Engine.Client(hooks: true);
        var e = await Assert.ThrowsAsync<EngineCrashedException>(() => c.CallRawAsync("test.exit", P("{\"code\":7}")));
        Assert.Equal(7, e.ExitCode);
    }

    [Fact]
    public async Task A_timeout_stops_the_engine_fast_and_the_next_call_works()
    {
        await using var c = Engine.Client(hooks: true, timeout: TimeSpan.FromMilliseconds(400));
        await c.PingAsync();
        var pid = c.ProcessId!.Value;
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<EngineTimeoutException>(() => c.CallRawAsync("test.sleep", P("{\"ms\":30000}")));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
        Assert.True(HasExited(pid), "the stuck engine was stopped");
        await c.PingAsync();
        Assert.Equal(2, c.Starts);
    }

    [Fact]
    public async Task Cancelling_a_call_stops_the_engine_and_the_next_call_works()
    {
        await using var c = Engine.Client(hooks: true);
        await c.PingAsync();
        using var cts = new CancellationTokenSource(300);
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.CallRawAsync("test.sleep", P("{\"ms\":30000}"), cts.Token));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
        await c.PingAsync();
        Assert.Equal(2, c.Starts);
    }

    [Fact]
    public async Task An_engine_killed_between_calls_is_replaced()
    {
        await using var c = Engine.Client();
        await c.PingAsync();
        using (var p = Process.GetProcessById(c.ProcessId!.Value)) { p.Kill(); p.WaitForExit(); }
        await c.Linear3dAsync(Models.Cantilever(2, 3, -1));
        Assert.Equal(2, c.Starts);
    }

    [Fact]
    public async Task An_engine_killed_mid_call_is_a_crash()
    {
        await using var c = Engine.Client(hooks: true);
        await c.PingAsync();
        var pid = c.ProcessId!.Value;
        var call = c.CallRawAsync("test.sleep", P("{\"ms\":20000}"));
        await Task.Delay(300);
        using (var p = Process.GetProcessById(pid)) p.Kill();
        await Assert.ThrowsAsync<EngineCrashedException>(() => call);
        await c.PingAsync();
    }

    [Fact]
    public async Task Without_automatic_restart_a_crashed_engine_stays_down()
    {
        await using var c = Engine.Client(hooks: true, restart: false);
        await Assert.ThrowsAsync<EngineCrashedException>(() => c.CallRawAsync("test.abort", null));
        await Assert.ThrowsAsync<EngineCrashedException>(() => c.PingAsync());
        Assert.Equal(1, c.Starts);
    }

    [Fact]
    public async Task A_missing_executable_is_a_start_failure()
    {
        await using var c = new EngineClient(new EngineClientOptions { ExecutablePath = "/no/such/konstrui-engine" });
        await Assert.ThrowsAsync<EngineStartException>(() => c.PingAsync());
    }

    [Fact]
    public async Task A_program_that_is_not_the_engine_is_a_start_failure()
    {
        if (OperatingSystem.IsWindows()) return;
        // Prints garbage where frames should be.
        await using var c = new EngineClient(new EngineClientOptions
        {
            ExecutablePath = "/bin/sh",
            Arguments = new[] { "-c", "printf 'hello, I am not an engine'; sleep 5", "fake" },
            StartupTimeout = TimeSpan.FromSeconds(3),
        });
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<EngineStartException>(() => c.PingAsync());
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4));
    }

    [Fact]
    public async Task A_program_that_exits_at_once_is_a_start_failure_with_its_output()
    {
        if (OperatingSystem.IsWindows()) return;
        await using var c = new EngineClient(new EngineClientOptions
        {
            ExecutablePath = "/bin/sh",
            Arguments = new[] { "-c", "echo 'missing DLL, say' >&2; exit 9", "fake" },
        });
        var e = await Assert.ThrowsAsync<EngineStartException>(() => c.PingAsync());
        Assert.Contains("missing DLL", e.Message);
    }

    [Fact]
    public async Task A_frame_claiming_to_be_huge_is_a_protocol_error()
    {
        if (OperatingSystem.IsWindows()) return;
        // Answers the handshake properly (by running the real engine), then a liar takes over: here
        // simulated by a fake that sends a length of 0xFFFFFFFF straight away.
        await using var c = new EngineClient(new EngineClientOptions
        {
            ExecutablePath = "/bin/sh",
            Arguments = new[] { "-c", "printf '\\377\\377\\377\\377'; sleep 5", "fake" },
            StartupTimeout = TimeSpan.FromSeconds(3),
        });
        var e = await Assert.ThrowsAsync<EngineStartException>(() => c.PingAsync());
        Assert.IsType<EngineProtocolException>(e.InnerException);
    }

    [Fact]
    public async Task Memory_recycling_replaces_a_bloated_engine_before_the_next_call()
    {
        var log = new List<string>();
        await using var c = new EngineClient(Engine.Options(hooks: true, recycleAbove: 1, log: log));
        await c.PingAsync();
        var first = c.ProcessId;
        await c.PingAsync();
        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
        {
            Assert.NotEqual(first, c.ProcessId);
            Assert.Contains(log, l => l.Contains("recycling"));
        }
    }

    [Fact]
    public async Task Dispose_stops_the_engine_and_fails_a_call_in_flight()
    {
        var c = Engine.Client(hooks: true);
        await c.PingAsync();
        var pid = c.ProcessId!.Value;
        var call = c.CallRawAsync("test.sleep", P("{\"ms\":20000}"));
        await Task.Delay(200);
        c.Dispose();
        await Assert.ThrowsAnyAsync<EngineFailureException>(() => call);
        Assert.True(HasExited(pid));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => c.PingAsync());
    }

    [Fact]
    public async Task Prints_from_the_engine_never_corrupt_answers()
    {
        await using var c = Engine.Client(hooks: true);
        for (var i = 0; i < 50; i++)
        {
            using (await c.CallRawAsync("test.print", P($"{{\"text\":\"{{\\\"v\\\":1,\\\"noise\\\":{i}}}\"}}"))) { }
            await c.Linear3dAsync(Models.Cantilever(2, 3, -1));
        }
    }

    [Fact]
    public async Task Repeated_crash_and_recover_cycles()
    {
        await using var c = Engine.Client(hooks: true);
        for (var i = 0; i < 25; i++)
        {
            await Assert.ThrowsAsync<EngineCrashedException>(() => c.CallRawAsync("test.abort", null));
            var r = await c.Linear3dAsync(Models.Cantilever(2, 3, -1));
            Assert.Equal(3, r.Displacements.Count);
        }
        Assert.Equal(26, c.Starts);
    }

    private static bool HasExited(int pid)
    {
        for (var i = 0; i < 50; i++)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.HasExited) return true;
            }
            catch (ArgumentException)
            {
                return true;
            }
            Thread.Sleep(100);
        }
        return false;
    }
}

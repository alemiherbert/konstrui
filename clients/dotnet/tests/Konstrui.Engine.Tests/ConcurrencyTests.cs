using System.Text;

namespace Konstrui.Engine.Tests;

public sealed class ConcurrencyTests
{
    [Fact]
    public async Task Many_callers_on_one_client_are_queued_and_all_answered_correctly()
    {
        await using var c = Engine.Client();
        var tasks = Enumerable.Range(1, 64).Select(async i =>
        {
            var r = await c.Linear3dAsync(Models.Cantilever(4, 4, -i));
            Close.Rel(-i * 64.0 / (3 * Models.E * Models.I), r.Displacement(5).Uz, 1e-9, $"caller {i}");
        });
        await Task.WhenAll(tasks);
        Assert.Equal(1, c.Starts);
    }

    [Fact]
    public async Task A_pool_spreads_work_across_engines()
    {
        await using var pool = new EnginePool(Engine.Options(), size: 4);
        await pool.StartAllAsync();
        Assert.Equal(4, pool.Clients.Select(x => x.ProcessId).Distinct().Count());
        var tasks = Enumerable.Range(1, 200).Select(i => pool.RunAsync(async c =>
        {
            var r = await c.Linear3dAsync(Models.Cantilever(4, 4, -i));
            return r.Displacement(5).Uz;
        }));
        var uz = await Task.WhenAll(tasks);
        for (var i = 0; i < uz.Length; i++)
            Close.Rel(-(i + 1) * 64.0 / (3 * Models.E * Models.I), uz[i], 1e-9, $"job {i + 1}");
    }

    [Fact]
    public async Task One_crashing_job_in_a_pool_does_not_disturb_the_others()
    {
        await using var pool = new EnginePool(Engine.Options(hooks: true), size: 3);
        var jobs = Enumerable.Range(0, 60).Select(i => pool.RunAsync(async c =>
        {
            if (i % 10 == 3)
            {
                try { using var _ = await c.CallRawAsync("test.abort", null); }
                catch (EngineCrashedException) { return "crashed"; }
                return "survived?";
            }
            var r = await c.Linear3dAsync(Models.Cantilever(2, 3, -1));
            return r.Displacements.Count == 3 ? "ok" : "wrong";
        }));
        var results = await Task.WhenAll(jobs);
        Assert.Equal(54, results.Count(r => r == "ok"));
        Assert.Equal(6, results.Count(r => r == "crashed"));
    }

    [Fact]
    public async Task Cancelling_a_queued_call_does_not_touch_the_running_one()
    {
        await using var c = Engine.Client(hooks: true);
        await c.PingAsync();
        var running = c.CallRawAsync("test.sleep", Encoding.UTF8.GetBytes("{\"ms\":800}"));
        using var cts = new CancellationTokenSource();
        var queued = c.PingAsync(cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        using (await running) { }
        Assert.Equal(1, c.Starts);
    }
}

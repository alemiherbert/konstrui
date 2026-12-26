using System.Text;

namespace Konstrui.Engine.Tests;

public sealed class LargeModelTests
{
    [Fact]
    public async Task A_large_building_round_trips_and_balances()
    {
        await using var c = Engine.Client();
        var model = Models.Building(10, 10, 10, split: 2);
        var r = await c.Linear3dAsync(model);
        Assert.Equal(model.Nodes.Count, r.Displacements.Count);
        Assert.Equal(model.Elements.Count, r.ElementForces.Count);
        var wind = model.Loads.OfType<Model.NodalLoad3D>().Sum(l => l.Fx);
        Close.Rel(-wind, r.Reactions.Sum(x => x.Fx), 1e-8, "horizontal equilibrium");
        Assert.NotNull(r.Equilibrium);
        Assert.True(r.Equilibrium!.ResidualOk);
        Assert.True(r.Equilibrium.RelativeResidual < 1e-9);
        Assert.Equal(6, r.Equilibrium.AppliedForceSum.Length);
        // Lookups by id use an index, so reading every node of a big model stays fast.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (var id in model.Nodes.Values.Select(n => n.Id)) _ = r.Displacement(id);
        foreach (var id in model.Elements.Values.Select(e => e.Id)) _ = r.Forces(id);
        Assert.True(sw.ElapsedMilliseconds < 500, $"{sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Large_payloads_both_ways()
    {
        await using var c = Engine.Client(hooks: true);
        var text = new string('k', 64 << 20);
        var json = Encoding.UTF8.GetBytes($"{{\"text\":\"{text}\"}}");
        using var r = await c.CallRawAsync("test.echo", json);
        Assert.Equal(json.Length, r.Json.Length);
        Assert.True(r.Json.Span.SequenceEqual(json));
    }

    [Fact]
    public async Task A_request_over_the_limit_is_refused_before_it_is_sent()
    {
        await using var c = new EngineClient(new EngineClientOptions { ExecutablePath = Engine.Path, MaxRequestBytes = 1000 });
        await c.PingAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => c.CallAsync("linear3d", Encoding.UTF8.GetBytes(new string(' ', 2000))));
        await c.PingAsync();
        Assert.Equal(1, c.Starts);
    }
}

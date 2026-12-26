using Konstrui.Engine.Model;

namespace Konstrui.Engine.Tests;

/// <summary>End to end: C# model → engine process → C# results, checked against hand calculation.</summary>
public sealed class KnownValuesTests : IAsyncLifetime
{
    private readonly EngineClient _client = Engine.Client();

    public Task InitializeAsync() => _client.StartAsync();
    public Task DisposeAsync() => _client.DisposeAsync().AsTask();

    [Fact]
    public async Task Cantilever_tip_deflection_rotation_and_reactions()
    {
        const double L = 4, P = -10;
        var r = await _client.Linear3dAsync(Models.Cantilever(8, L, P));
        var tip = r.Displacement(9);
        Close.Rel(P * L * L * L / (3 * Models.E * Models.I), tip.Uz, 1e-9, "tip uz = PL³/3EI");
        Close.Rel(-P * L * L / (2 * Models.E * Models.I), tip.Ry, 1e-9, "tip ry = PL²/2EI");
        var root = r.Reaction(1);
        Close.Rel(-P, root.Fz, 1e-12, "vertical reaction");
        Close.Rel(P * L, root.My, 1e-12, "fixed-end moment");
        Close.Rel(L / 8, r.Forces(1).Length, 1e-12, "element length");
    }

    [Fact]
    public async Task Simply_supported_beam_under_uniform_load()
    {
        const double L = 6, q = -12;
        var r = await _client.Linear3dAsync(Models.SimpleBeam(10, L, q));
        Close.Rel(5 * q * Math.Pow(L, 4) / (384 * Models.E * Models.I), r.Displacement(6).Uz, 1e-9, "midspan 5qL⁴/384EI");
        Close.Rel(-q * L, r.Reactions.Sum(x => x.Fz), 1e-12, "reactions carry the whole load");
        var mid = r.Forces(5);
        Close.Rel(Math.Abs(q) * L * L / 8, Math.Abs(mid.MyEnd), 1e-9, "midspan moment qL²/8");
    }

    [Fact]
    public async Task Euler_buckling_of_a_cantilever_column()
    {
        const double H = 5;
        var r = await _client.Buckling3dAsync(Models.Column(16, H, -1), numModes: 2);
        var pcr = Math.PI * Math.PI * Models.E * Models.I / (4 * H * H);
        Close.Rel(pcr, r.Modes[0].LoadFactor, 1e-3, "Pcr = π²EI/4H²");
        Assert.Equal(2, r.Modes.Count);
    }

    [Fact]
    public async Task First_natural_frequency_of_a_cantilever()
    {
        const double L = 3, rho = 7850;
        var model = Models.Cantilever(20, L, 0);
        var r = await _client.Modal3dAsync(new ModalInput3D { Solver = model, Densities = new() { ["1"] = rho } }, numModes: 3);
        var m = rho * Models.A / 1000; // tonnes per metre, consistent with kN and m
        var f1 = 1.875104068711961 * 1.875104068711961 / (2 * Math.PI * L * L) * Math.Sqrt(Models.E * Models.I / m);
        Close.Rel(f1, r.Modes[0].Frequency, 2e-3, "f₁ = (1.875²/2πL²)·√(EI/m)");
        Assert.True(r.Modes[0].Period > 0);
    }

    [Fact]
    public async Task P_delta_amplifies_sway_by_one_over_one_minus_P_over_Pcr()
    {
        const double H = 5;
        var pcr = Math.PI * Math.PI * Models.E * Models.I / (4 * H * H);
        var model = Models.Column(20, H, -0.3 * pcr);
        model.AddNodalLoad(21, fx: 1);
        var r = await _client.PDelta3dAsync(model, maxIter: 100, tolerance: 1e-10);
        Assert.True(r.Converged);
        var amp = r.Results.Displacement(21).Ux / r.LinearResults.Displacement(21).Ux;
        Close.Rel(1 / (1 - 0.3), amp, 0.02, "amplification");
    }

    [Fact]
    public async Task Raw_and_typed_paths_agree()
    {
        var model = Models.Building(2, 2, 3);
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(model, EngineJson.Default.FrameModel3D);
        using var raw = await _client.CallAsync("linear3d", json);
        var fromRaw = raw.Deserialize(EngineJson.Default.LinearResults3D);
        var typed = await _client.Linear3dAsync(model);
        Assert.Equal(typed.Displacements.Count, fromRaw.Displacements.Count);
        for (var i = 0; i < typed.Displacements.Count; i++)
        {
            Assert.Equal(typed.Displacements[i].NodeId, fromRaw.Displacements[i].NodeId);
            Assert.Equal(typed.Displacements[i].Ux, fromRaw.Displacements[i].Ux);
            Assert.Equal(typed.Displacements[i].Rz, fromRaw.Displacements[i].Rz);
        }
        Assert.NotNull(raw.Stats);
        Assert.True(raw.Stats!.SolveMs >= 0);
    }

    [Fact]
    public async Task Building_frame_is_in_equilibrium()
    {
        var model = Models.Building(3, 2, 4, split: 2);
        var r = await _client.Linear3dAsync(model);
        var applied = model.Loads.OfType<NodalLoad3D>().Sum(l => l.Fx);
        Close.Rel(-applied, r.Reactions.Sum(x => x.Fx), 1e-9, "horizontal reactions balance the wind");
        var gravity = model.Loads.OfType<DistributedLoad3D>().Sum(l => l.QZI * r.Forces(l.ElementId).Length);
        Close.Rel(-gravity, r.Reactions.Sum(x => x.Fz), 1e-9, "vertical reactions balance gravity");
    }

    [Fact]
    public async Task Engine_info_describes_the_contract()
    {
        Assert.NotNull(_client.Info);
        Assert.Equal("konstrui.engine", _client.Info!.Protocol);
        Assert.Equal(1, _client.Info.ProtocolVersion);
        Assert.Equal("kN", _client.Info.Units["force"]);
        Assert.Equal("MPa", _client.Info.Units["modulus"]);
        Assert.Contains("linear3d", _client.Info.Methods);
        await _client.PingAsync();
    }
}

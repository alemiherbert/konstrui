using Konstrui.Scene;
using static Konstrui.Analysis.Tests.Buildings;

namespace Konstrui.Analysis.Tests;

/// <summary>Forces and movement along a member, against sums on paper.</summary>
public class DiagramTests
{
    private const double L = 6;
    private static readonly FrameCase Live = new(20, "LL1", LoadNature.Live);

    /// <summary>One beam on two pins, with these loads on it as one live load case.</summary>
    private static async Task<(FrameResults R, MemberDiagram D)> Beam(Point3 a, Point3 b, params (LoadKind Kind, double From, double To, Point3 Qa, Point3 Qb)[] loads)
    {
        var pins = new[] { new FrameSupport(a, Directions.X | Directions.Y | Directions.Z | Directions.TurnX), new FrameSupport(b, Directions.X | Directions.Y | Directions.Z) };
        var x = (b - a).Unit();
        var input = Of(new[] { Buildings.Beam("B", a, b) }, supports: pins) with
        {
            Cases = new[] { Live },
            Loads = loads.Select((l, i) => l.Kind == LoadKind.Point
                ? new FrameLoad(100 + i, 0, LoadKind.Point, new[] { new[] { a + l.From * x } }, new[] { l.Qa }, Array.Empty<Point3>())
                : new FrameLoad(100 + i, 0, LoadKind.Line, new[] { new[] { a + l.From * x, a + l.To * x } }, new[] { l.Qa, l.Qb }, Array.Empty<Point3>())).ToArray(),
        };
        var r = await FrameAnalysis.RunAsync(input, TestEngine.Path!);
        return (r, r.Along(0, Live)!);
    }

    private static double At(MemberDiagram d, double[] v, double x)
    {
        var i = Array.FindLastIndex(d.At, a => a <= x + 1e-9);
        return i == d.At.Length - 1 || d.At[i] >= x - 1e-9 ? v[i] : v[i] + (v[i + 1] - v[i]) * (x - d.At[i]) / (d.At[i + 1] - d.At[i]);
    }

    private static void Near(double expected, double actual, double by = 1e-3) => Assert.InRange(actual, expected - by, expected + by);

    [EngineFact]
    public async Task A_beam_under_an_even_load_sags_with_the_moment_on_paper()
    {
        var (_, d) = await Beam(default, new(L, 0, 0), (LoadKind.Line, 0, L, new(0, 0, -10), new(0, 0, -10)));
        Assert.Equal(0, d.At[0]);
        Near(L, d.At[^1], 1e-9);
        Assert.True(d.At.Zip(d.At.Skip(1)).All(p => p.First <= p.Second));
        Near(10 * L * L / 8, d.My.Max());             // sagging is positive
        Near(10 * L * L / 8, At(d, d.My, 3));
        Near(0, d.My[0]); Near(0, d.My[^1]);
        Near(30, d.Vz[0]); Near(-30, d.Vz[^1]);        // the slope of the moment
        Near(0, At(d, d.Vz, 3));
        Near(10 * (3 * 1.5 - 1.5 * 1.5 / 2), At(d, d.My, 1.5)); // between the pieces' ends too
        Assert.All(d.N.Concat(d.Vy).Concat(d.T).Concat(d.Mz), v => Near(0, v));
        var ei = 210e6 * 14136e-8; // the engine's own bending, and a little shear on top
        Assert.InRange(-d.Uz.Min(), 5 * 10 * Math.Pow(L, 4) / (384 * ei), 1.1 * 5 * 10 * Math.Pow(L, 4) / (384 * ei));
        Near(0, d.Uz[0], 1e-9);
    }

    [EngineFact]
    public async Task A_point_load_shows_as_a_step_in_the_shear()
    {
        var (_, d) = await Beam(default, new(L, 0, 0), (LoadKind.Point, 2, 0, new(0, 0, -60), default));
        Near(60 * 2 * 4 / L, d.My.Max());
        var step = Enumerable.Range(1, d.At.Length - 1).Single(i => Math.Abs(d.At[i] - 2) < 1e-9 && Math.Abs(d.At[i - 1] - 2) < 1e-9);
        Near(40, d.Vz[step - 1]);
        Near(-20, d.Vz[step]);
    }

    [EngineFact]
    public async Task Loads_across_and_along_come_in_the_beams_own_directions()
    {
        var (_, side) = await Beam(default, new(L, 0, 0), (LoadKind.Line, 0, L, new(0, 4, 0), new(0, 4, 0)));
        Near(4 * L * L / 8, side.Mz.Select(Math.Abs).Max());
        Assert.All(side.My, v => Near(0, v));
        // The shear is the slope of the moment on this side as well.
        for (var i = 1; i < side.At.Length; i++) Near((side.Mz[i] - side.Mz[i - 1]) / (side.At[i] - side.At[i - 1]), (side.Vy[i] + side.Vy[i - 1]) / 2);
        var (_, along) = await Beam(default, new(L, 0, 0), (LoadKind.Line, 0, L, new(5, 0, 0), new(5, 0, 0)));
        Near(15, along.N[0]); Near(-15, along.N[^1]); // pulled at its start, pushed at its end: tension is positive
        Near(0, At(along, along.N, 3));
    }

    [EngineFact]
    public async Task A_sloping_beam_with_a_part_load_that_grows_agrees_with_statics()
    {
        Point3 a = new(1, 2, 3), b = new(5, 5, 5), x = (b - a).Unit();
        var length = (b - a).Length;
        var (_, d) = await Beam(a, b, (LoadKind.Line, 1, 4, new(2, 1, -6), new(0, 3, -12)), (LoadKind.Point, 2.2, 0, new(3, -2, -7), default));
        // Turning about its start: what the loads do, the far pin undoes.
        var z = (new Point3(0, 0, 1) - x.Z * x).Unit();
        double q0 = new Point3(2, 1, -6).Dot(z), q1 = new Point3(0, 3, -12).Dot(z), f = new Point3(3, -2, -7).Dot(z);
        double sum = (q0 + q1) / 2 * 3 + f, turn = q0 * 3 * 2.5 + (q1 - q0) / 2 * 3 * 3 + f * 2.2;
        Near(turn / length, d.Vz[^1]);              // at the end, what the pin there pushes back
        Near(-(sum - turn / length), d.Vz[0]);
        Near(0, d.My[^1]);
        for (var i = 1; i < d.At.Length; i++)
            if (d.At[i] - d.At[i - 1] > 1e-9) Assert.InRange((d.My[i] - d.My[i - 1]) / (d.At[i] - d.At[i - 1]), Math.Min(d.Vz[i], d.Vz[i - 1]) - 1e-3, Math.Max(d.Vz[i], d.Vz[i - 1]) + 1e-3);
    }

    [EngineFact]
    public async Task Every_case_and_combination_of_a_building_can_be_drawn()
    {
        var bare = FiveStorey() with { Cases = UsualLoadsTests.Template };
        var r = await FrameAnalysis.RunAsync(UsualLoadsTests.With(bare, UsualLoads.For(FrameStructure.Build(bare), new())), TestEngine.Path!);
        int Of(string name) => Array.FindIndex(r.Structure.Input.Members.ToArray(), m => m.Name == name);
        var live = r.Structure.Input.Cases.Single(c => c.Name == "LL1");
        Near(9.9 * 7.5 * 7.5 / 8, r.Along(Of("S3-2-4"), live)!.My.Max(), 0.01); // 3.3 kN/m² over 3 m
        // The case's own forces for each case, and the worst lean of each combination, with what it is called.
        var hardest = r.Members[Of("C-B4-1")].Combination;
        var combination = r.Combinations.Single(c => hardest.StartsWith(c.Name, StringComparison.Ordinal));
        var (worst, lean) = r.Worst(Of("C-B4-1"), combination)!.Value;
        Assert.InRange(-worst.N.Min(), 2320, 2322); // what its check says: 2,321 kN
        Assert.Equal(hardest, lean);
        var ownWeight = r.Along(Of("C-B4-1"), r.Loading.Own.Case)!;
        Assert.True(ownWeight.N.All(n => n < 0));
        Assert.True(ownWeight.N[0] < ownWeight.N[^1]); // heavier towards its foot
        Assert.Null(r.Worst(Of("C-B4-1"), combination with { Name = "no such combination" }));
    }
}

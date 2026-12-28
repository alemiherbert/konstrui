using Konstrui.Scene;

namespace Konstrui.Scene.Tests;

/// <summary>A cross-section measured from its outline, for families that give no sizes.</summary>
public class SectionOutlineTests
{
    private static readonly (double, double)[] I = { (-0.1, -0.2), (0.1, -0.2), (0.1, -0.18), (0.005, -0.18), (0.005, 0.18), (0.1, 0.18), (0.1, 0.2), (-0.1, 0.2), (-0.1, 0.18), (-0.005, 0.18), (-0.005, -0.18), (-0.1, -0.18) };

    private static void Near(double expected, double actual) => Assert.InRange(actual, expected * 0.999999, expected * 1.000001);

    [Fact]
    public void An_I_shape_matches_its_formulas_wherever_it_is_drawn_and_whichever_way_round()
    {
        foreach (var (dy, dz) in new[] { (0.0, 0.0), (3, -7) })
            foreach (var turned in new[] { false, true })
            {
                var loop = I.Select(p => (p.Item1 + dy, p.Item2 + dz)).ToArray();
                if (turned) Array.Reverse(loop);
                var m = SectionOutline.Measure(new[] { loop })!;
                Near(0.2 * 0.4 - 0.19 * 0.36, m.Area);
                Near((0.2 * 0.064 - 0.19 * 0.046656) / 12, m.Strong);
                Near((0.04 * 0.008 + 0.36 * 1e-6) / 12, m.Weak);
                Assert.Equal((0.4, 0.2), (Math.Round(m.Depth, 9), Math.Round(m.Width, 9)));
            }
    }

    [Fact]
    public void A_hole_takes_away()
    {
        (double, double)[] Square(double half) => new[] { (-half, -half), (half, -half), (half, half), (-half, half) };
        var m = SectionOutline.Measure(new[] { Square(0.1), Square(0.09) })!;
        Near(0.04 - 0.0324, m.Area);
        Near((Math.Pow(0.2, 4) - Math.Pow(0.18, 4)) / 12, m.Strong);
        Near(m.Strong, m.Weak);
        Assert.Equal(m, SectionOutline.Measure(new[] { Square(0.09), Square(0.1) })); // the largest is the outside, in whatever order
    }

    [Fact]
    public void Nothing_to_measure_gives_nothing()
    {
        Assert.Null(SectionOutline.Measure(Array.Empty<(double, double)[]>()));
        Assert.Null(SectionOutline.Measure(new[] { new[] { (0.0, 0.0), (1.0, 1.0), (2.0, 2.0) } }));
    }
}

using Konstrui.Scene;
using static Konstrui.Analysis.Tests.Buildings;

namespace Konstrui.Analysis.Tests;

/// <summary>
/// The checks against numbers from outside this code: the Phase 0 design tool (design/), whose working was
/// rerun in Calcpad, and an independent script. E is 210,000 MPa.
/// </summary>
public class SteelCheckTests
{
    private const double E = 210_000;
    private static SectionValues V(FrameSection s) => SectionValues.Of(s)!;

    [Theory]
    [InlineData(355, 0.0127, 355)]
    [InlineData(355, 0.016, 355)]
    [InlineData(355, 0.0205, 345)]
    [InlineData(355, 0.05, 335)]
    [InlineData(275, 0.0205, 265)]
    [InlineData(275, 0.016, 275)]
    [InlineData(345, 0.03, 345)] // A992: not one of these grades, taken as given
    public void Thicker_steel_yields_sooner(double grade, double thick, double expected) => Assert.Equal(expected, SteelCheck.Yield(grade, thick));

    [Fact]
    public void Buckling_resistances_match_the_independent_script()
    {
        Assert.Equal(3051, SteelCheck.Buckling(Lower, V(Lower), 345, E, 4.2, 4.2).Z, 0);
        Assert.Equal(2339, SteelCheck.Buckling(Upper, V(Upper), 355, E, 3.6, 3.6).Z, 0);
        Assert.Equal(949, SteelCheck.Buckling(Brace, V(Brace), 355, E, Math.Sqrt(36 + 4.2 * 4.2), Math.Sqrt(36 + 4.2 * 4.2)).Z, 0);
        var (y, z) = SteelCheck.Buckling(Lower, V(Lower), 345, E, 4.2, 0);
        Assert.Equal(V(Lower).Area * 345_000, z, 6); // held all along
        Assert.True(y < z);
    }

    [Fact]
    public void Side_buckling_matches_the_design_tool()
    {
        // UB 457x191x67, 3 m between restraints, moment falling to nothing: 363 / 0.69802 in Phase 0's own working.
        Assert.InRange(SteelCheck.SideBuckling(Primary, V(Primary), 355, E, 3, 1.77), 520.0 * 0.998, 520.0 * 1.004);
        Assert.Equal(464, SteelCheck.SideBuckling(Lower, V(Lower), 345, E, 4.2, 1), 0);
        Assert.Equal(320, SteelCheck.SideBuckling(Upper, V(Upper), 355, E, 3.6, 1), 0);
        Assert.Equal(V(Primary).PlasticY * 355_000, SteelCheck.SideBuckling(Primary, V(Primary), 355, E, 0, 1), 6);
        // Over 6 m with the same moment all along, by hand: Mcr 242.9 kNm, slenderness 1.466, curve c, 0.402 of the plastic moment.
        Assert.Equal(210, SteelCheck.SideBuckling(Primary, V(Primary), 355, E, 6, 1), 0);
    }

    [Theory]
    [InlineData(100, 100, 1.00)]
    [InlineData(100, 50, 1.31)]
    [InlineData(0, 80, 1.77)]
    [InlineData(-50, 100, 2.33)]
    [InlineData(-100, 100, 2.55)]
    [InlineData(0, 0, 1.00)]
    public void The_moments_shape_follows_the_published_table(double one, double other, double c1) => Assert.Equal(c1, SteelCheck.MomentShape(one, other), 2);

    [Fact]
    public void Sections_are_classed_by_their_load()
    {
        Assert.Equal(1, SteelCheck.Class(Primary, V(Primary), 355, 0));     // in bending
        Assert.Equal(4, SteelCheck.Class(Primary, V(Primary), 355, 3000));  // its thin web, squeezed hard
        Assert.Equal(2, SteelCheck.Class(Upper, V(Upper), 355, 1500));      // flange 7.8 between 9ε and 10ε
        Assert.Equal(1, SteelCheck.Class(Brace, V(Brace), 355, 500));
        Assert.Equal(4, SteelCheck.Class(new("thin", SectionShape.Pipe, 0.5, 0.5, 0.004, 0.004, 0), V(new("thin", SectionShape.Pipe, 0.5, 0.5, 0.004, 0.004, 0)), 355, 500));
    }

    [Fact]
    public void A_floor_beam_held_by_its_slab_is_checked_in_plain_bending()
    {
        var u = SteelCheck.Of(Secondary, V(Secondary), S355, new(0, 0, 119.9, 224.8, 0, 0, 0), 7.5, 0)!.Value;
        Assert.Equal(224.8 / (V(Secondary).PlasticY * 355_000), u.Part, 6);
        Assert.Equal("Bending", u.Check);
    }

    [Fact]
    public void Compression_alone_is_the_buckling_check()
    {
        var l = Math.Sqrt(36 + 4.2 * 4.2);
        var u = SteelCheck.Of(Brace, V(Brace), S355, new(657.5, 0, 0, 0, 0, 0, 0), l, l)!.Value;
        Assert.Equal(657.5 / 949, u.Part, 3);
        Assert.Equal("Flexural buckling", u.Check);
        Assert.Equal(657.5 / (V(Brace).Area * 355_000), SteelCheck.Of(Brace, V(Brace), S355, new(0, 657.5, 0, 0, 0, 0, 0), l, l)!.Value.Part, 6); // pulled, it does not buckle
    }

    [Fact]
    public void A_column_with_moments_is_worse_than_without_and_matches_annex_B()
    {
        // By hand: N 2316 of 3051 and 4022 kN, My 8 of 464, Mz 2 of 240 kNm, Cm 0.9.
        var u = SteelCheck.Of(Lower, V(Lower), S355, new(2316, 0, 3, 8, 2, 8, 0), 4.2, 4.2)!.Value;
        Assert.InRange(u.Part, 0.780, 0.795);
        Assert.Equal("Axial and bending, buckling", u.Check);
        Assert.True(u.Part > 2316.0 / 3051);
    }

    [Fact]
    public void Shear_can_be_the_worst()
    {
        var u = SteelCheck.Of(Secondary, V(Secondary), S355, new(0, 0, 500, 10, 0, 0, 0), 2, 0)!.Value;
        Assert.Equal("Shear", u.Check);
        Assert.Equal(500 / (V(Secondary).ShearZ * 355_000 / Math.Sqrt(3)), u.Part, 6);
    }

    [Fact]
    public void High_shear_takes_from_the_bending_resistance()
    {
        double At(double v) => SteelCheck.Of(Secondary, V(Secondary), S355, new(0, 0, v, 250, 0, 0, 0), 2, 0)!.Value.Part;
        Assert.Equal(At(0), At(280), 9);  // under half the shear resistance
        Assert.True(At(420) > At(0) * 1.1);
    }

    [Fact]
    public void What_is_not_covered_is_not_passed()
    {
        Assert.Null(SteelCheck.Of(new("PFC", SectionShape.Other, 0, 0, 0, 0, 0, 0.004, 2e-5, 3e-6, 1e-7), V(new("PFC", SectionShape.Other, 0, 0, 0, 0, 0, 0.004, 2e-5, 3e-6, 1e-7)), S355, new(1, 0, 0, 0, 0, 0, 0), 3, 3));
        Assert.Null(SteelCheck.Of(Primary, V(Primary), S355, new(3000, 0, 0, 0, 0, 0, 0), 3, 3)); // Class 4
        Assert.Null(SteelCheck.Of(Primary, V(Primary), S355 with { Yield = 0 }, new(1, 0, 0, 0, 0, 0, 0), 3, 3));
        Assert.Null(SteelCheck.Of(Primary, V(Primary), S355 with { Steel = false }, new(1, 0, 0, 0, 0, 0, 0), 3, 3));
    }
}

using Konstrui.Scene;

namespace Konstrui.Analysis.Tests;

/// <summary>Section properties against the printed tables (SCI P363, BS EN 10365 and EN 10210), in cm.</summary>
public class SectionTests
{
    private static void Near(double expected, double actual, double part = 0.01) => Assert.InRange(actual, expected * (1 - part), expected * (1 + part));

    public static TheoryData<int, double[]> Tables => new()
    {
        // section (in Buildings.Of), then A, Iy, Iz, It, Iw (dm6), Wpl.y, Wpl.z, Wel.y, Wel.z
        { 0, new[] { 64.9, 14100, 968, 23.8, 0.286, 896, 174, 796, 113 } },
        { 1, new[] { 85.5, 29400, 1450, 37.1, 0.705, 1470, 237, 1300, 153 } },
        { 2, new[] { 136, 17500, 5930, 172, 0.898, 1480, 697, 1310, 458 } },
        { 3, new[] { 93.1, 11400, 3910, 57.6, 0.562, 992, 465, 898, 307 } },
        { 4, new[] { 71.2, 2930, 2930, 5870, 0, 411, 411, 303, 303 } },
    };

    [Theory]
    [MemberData(nameof(Tables))]
    public void Rolled_sections_match_the_tables(int section, double[] t)
    {
        var s = SectionValues.Of(Buildings.FiveStorey().Sections[section])!;
        Near(t[0], s.Area * 1e4); Near(t[1], s.Iy * 1e8); Near(t[2], s.Iz * 1e8); Near(t[3], s.It * 1e8, 0.015); Near(t[4], s.Iw * 1e6);
        Near(t[5], s.PlasticY * 1e6); Near(t[6], s.PlasticZ * 1e6); Near(t[7], s.ElasticY * 1e6); Near(t[8], s.ElasticZ * 1e6);
    }

    [Fact]
    public void A_square_tube_matches_the_table()
    {
        var s = SectionValues.Of(new("SHS 100x100x5", SectionShape.Tube, 0.1, 0.1, 0.005, 0.005, 0))!; // corners not given: 1.5 times the thickness
        Near(18.7, s.Area * 1e4); Near(279, s.Iy * 1e8); Near(279, s.Iz * 1e8); Near(439, s.It * 1e8, 0.02); Near(66.4, s.PlasticY * 1e6); Near(55.9, s.ElasticY * 1e6);
    }

    [Fact]
    public void Solid_shapes_match_their_formulas()
    {
        var bar = SectionValues.Of(new("300 x 600", SectionShape.Bar, 0.6, 0.3, 0, 0, 0))!;
        Near(0.18, bar.Area, 1e-9); Near(0.3 * 0.216 / 12, bar.Iy, 1e-9); Near(0.6 * 0.027 / 12, bar.Iz, 1e-9); Near(0.229 * 0.6 * 0.027, bar.It, 0.01);
        var rod = SectionValues.Of(new("50 round", SectionShape.Rod, 0.05, 0.05, 0, 0, 0))!;
        Near(Math.PI * 0.0025 / 4, rod.Area, 1e-9); Near(Math.PI * Math.Pow(0.05, 4) / 64, rod.Iy, 1e-9); Near(2 * rod.Iy, rod.It, 1e-9); Near(Math.Pow(0.05, 3) / 6, rod.PlasticY, 1e-9);
    }

    [Fact]
    public void Other_shapes_take_Revits_own_numbers()
    {
        var s = SectionValues.Of(new("PFC", SectionShape.Other, 0, 0, 0, 0, 0, 0.004, 2e-5, 3e-6, 1e-7))!;
        Assert.Equal((0.004, 2e-5, 3e-6, 1e-7), (s.Area, s.Iy, s.Iz, s.It));
    }

    [Theory]
    [InlineData(SectionShape.Other, 0, 0, 0)]    // nothing known
    [InlineData(SectionShape.I, 0.3, 0.2, 0)]    // no thickness
    [InlineData(SectionShape.I, 0.3, 0.2, 0.2)]  // thicker than it is deep
    [InlineData(SectionShape.Pipe, 0.1, 0.1, 0.06)]
    [InlineData(SectionShape.Bar, 0, 0.2, 0)]
    public void Sizes_that_make_no_section_give_none(SectionShape shape, double depth, double width, double thick) =>
        Assert.Null(SectionValues.Of(new("odd", shape, depth, width, thick, thick, 0)));
}

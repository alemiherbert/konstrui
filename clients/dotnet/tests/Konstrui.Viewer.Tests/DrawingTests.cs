using Konstrui.Analysis.Tests;
using Konstrui.Display;
using Konstrui.Revit.Window;
using Konstrui.Scene;

namespace Konstrui.Viewer.Tests;

/// <summary>What the fast drawing in Revit's views is made of, without Revit.</summary>
public class DrawingTests
{
    // A beam of 8 m along x, 3 m up, and a column under its start. The beam's web is upright.
    private static readonly FrameInput Frame = Buildings.Of(new[] { Buildings.Beam("beam", new(0, 0, 3), new(8, 0, 3)), Buildings.Column("column", 0, 0, 0, 3), Buildings.Diagonal("brace", new(0, 0, 0), new(8, 0, 3)) });

    /// <summary>Forces at five places along each member, and how it moves: given x along it from 0 to 1.</summary>
    private static ForcesUnder Under(Func<double, double> bending, Func<double, double>? axial = null, Func<double, Point3>? moves = null, UnderKind kind = UnderKind.Ultimate) => new(0, "ULS 1", false, Frame.Members.Select((m, i) =>
        Enumerable.Range(0, 5).SelectMany(k =>
        {
            var t = k / 4.0;
            var u = i == 0 && moves != null ? moves(t) : default;
            return new[] { t * (m.End - m.Start).Length, i == 0 ? axial?.Invoke(t) ?? 0 : 0, 0, 0, 0, i == 0 ? bending(t) : 0, 0, u.X, u.Y, u.Z }.Select(v => (float)v);
        }).ToArray()).ToArray()) { Kind = kind, Reactions = new[] { 0f, 0, 500, 0, 0, 0, 0, 0, -100, 0, 0, 0 }, Drift = new[] { 0.02f, 3f } };

    private static FrameReport Report(ForcesUnder under, params double[] uses) => new("", ReportState.Passes, 1, "", Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(),
        Frame.Members.Select((_, i) => new MemberReport(i < uses.Length ? uses[i] : 0.5, "Bending", "", "", "")).ToArray(), new[] { under })
        { Storeys = new[] { 3.0 }, Supports = new[] { new SupportReport(new(0, 0, 0), "column", 500, 0), new SupportReport(new(8, 0, 0), "other", 0, -100) } };

    private static Drawing Draw(Shown what, ForcesUnder under, double scale = 1, IReadOnlyCollection<int>? only = null, Func<FrameMember, bool>? within = null, params double[] uses) => Drawing.Of(Frame, Report(under, uses), under, what, new(false, scale, only), within);
    private static IEnumerable<Point3> Corners(DrawnLayer l, double factor = 0) => Enumerable.Range(0, l.At.Length / 3).Select(i => new Point3(l.At[3 * i], l.At[3 * i + 1], l.At[3 * i + 2]) + factor * (l.Moves is { } m ? new Point3(m[3 * i], m[3 * i + 1], m[3 * i + 2]) : default));

    [Fact]
    public void Members_have_their_real_shape_a_hair_larger_so_the_real_ones_do_not_show_through()
    {
        var solid = Draw(Shown.Utilisation, Under(_ => 0), only: new[] { 0 }).Layers.First(l => !l.Lines && l.Transparency == 0);
        var all = Corners(solid).ToArray();
        var (depth, width) = (all.Max(p => p.Z) - all.Min(p => p.Z), all.Max(p => p.Y) - all.Min(p => p.Y));
        Assert.InRange(depth, Buildings.Secondary.Depth, Buildings.Secondary.Depth + 0.012);
        Assert.InRange(width, Buildings.Secondary.Width, Buildings.Secondary.Width + 0.012);
        Assert.Contains(all, p => Math.Abs(p.Y) < Buildings.Secondary.Web / 2 + 0.006 && Math.Abs(p.Y) > 0.001); // it has a web: it is no box
        Assert.Equal(-0.0, all.Min(p => p.X), 0.01);
        Assert.Equal(8, all.Max(p => p.X), 0.01);
        Assert.All(solid.Indices, i => Assert.InRange(i, 0, all.Length - 1));
        Assert.Equal(0, solid.Indices.Length % 3);
        Assert.Equal(all.Length, solid.Colours.Length);
    }

    [Fact]
    public void Utilisation_status_and_sections_colour_each_member_and_say_what_the_colours_are()
    {
        Rgb Of(Drawing d, int member) => d.ColourOf(member);
        var use = Draw(Shown.Utilisation, Under(_ => 0), uses: new[] { 0.2, 0.95, 1.3 });
        Assert.Equal(3, new[] { Of(use, 0), Of(use, 1), Of(use, 2) }.Distinct().Count());
        Assert.Contains(use.Legend, l => l.Words.Contains("100%"));
        var status = Draw(Shown.Status, Under(_ => 0), uses: new[] { 0.2, 0.95, 1.3 });
        Assert.Equal(new[] { "Pass (1)", "Warning (1)", "Fail (1)" }, status.Legend.Select(l => l.Words));
        Assert.Equal(new[] { Of(status, 0), Of(status, 1), Of(status, 2) }, status.Legend.Select(l => l.Colour));
        Assert.Equal("Not checked (1)", Draw(Shown.Status, Under(_ => 0), uses: new[] { 0.2, 0.3, double.NaN }).Legend[^1].Words);
        var sections = Draw(Shown.Sections, Under(_ => 0));
        Assert.Equal(new[] { "254x254x107UC (1)", "356x171x51UB (1)", "CHS193.7x12.5 (1)" }, sections.Legend.Select(l => l.Words).Order(StringComparer.Ordinal));
        Assert.Equal(3, sections.Legend.Select(l => l.Colour).Distinct().Count());
    }

    /// <summary>One kind of member is looked at: the others stay to show where it is, but do not take part.</summary>
    [Fact]
    public void Members_that_are_not_looked_at_are_faint()
    {
        var d = Draw(Shown.Status, Under(_ => 0), only: new[] { 1 }, uses: new[] { 1.5, 0.2, 0.2 });
        Assert.Equal(new[] { "Pass (1)" }, d.Legend.Select(l => l.Words));
        var faint = d.Layers.Single(l => !l.Lines && l.Transparency > 150);
        Assert.True(Corners(faint).Max(p => p.X) > 7.9); // the beam is among them
        Assert.True(Corners(d.Layers.Single(l => !l.Lines && l.Transparency == 0)).Max(p => p.X) < 1); // and the column by itself is not
    }

    [Fact]
    public void A_diagram_stands_on_the_tension_side_and_its_size_follows_the_slider()
    {
        // Sagging, 100 kNm in the middle: pulled below.
        var d = Draw(Shown.Bending, Under(t => 400 * t * (1 - t)));
        var fill = d.Layers.Single(l => !l.Lines && l.Transparency > 0);
        var deep = 3 - Corners(fill).Min(p => p.Z);
        Assert.Equal(3, Corners(fill).Max(p => p.Z), 1e-6);
        Assert.InRange(deep, 0.5, 2.5);
        Assert.Equal(4, Corners(fill).MinBy(p => p.Z).X, 1e-6);
        Assert.Equal(2 * deep, 3 - Corners(Draw(Shown.Bending, Under(t => 400 * t * (1 - t)), scale: 2).Layers.Single(l => !l.Lines && l.Transparency > 0)).Min(p => p.Z), 1e-5);
        Assert.Contains(d.Legend, l => l.Words.Contains("100 kNm"));
        Assert.Contains(d.Layers, l => l.Lines);
    }

    /// <summary>A core wall carries many times what a beam does. On one scale there would be nothing left of the beam's diagram.</summary>
    [Fact]
    public void Walls_have_a_scale_of_their_own_and_the_legend_says_so()
    {
        var frame = Frame with { Members = Frame.Members.Select((m, i) => i == 1 ? m with { Role = MemberRole.Wall } : m).ToArray() };
        var under = Under(t => 400 * t * (1 - t));
        for (var r = 0; r < under.Along[1].Length; r += ForcesUnder.Numbers) under.Along[1][r + 5] = 20_000;
        var d = Drawing.Of(frame, Report(under), under, Shown.Bending, new(false, 1, null));
        Assert.InRange(3 - Corners(d.Layers.Single(l => !l.Lines)).Where(p => p.X > 1).Min(p => p.Z), 0.5, 2.5); // the beam's is as deep as without the wall
        Assert.Equal(new[] { "Up to 100 kNm", "Walls up to 20,000 kNm, on a scale of their own" }, d.Legend.Select(l => l.Words));
    }

    /// <summary>From one side of the member to the other the diagram goes through the line itself, not across in a bow.</summary>
    [Fact]
    public void A_force_that_changes_sign_crosses_the_member_where_it_is_nothing()
    {
        var d = Draw(Shown.Axial, Under(_ => 0, axial: t => 100 - 160 * t)); // nothing at 0.625 of 8 m
        var fill = d.Layers.Single(l => !l.Lines && l.Transparency > 0);
        Assert.Contains(Corners(fill), p => Math.Abs(p.X - 5) < 1e-4 && Math.Abs(p.Z - 3) < 1e-4);
        var at = Corners(fill).ToArray();
        for (var i = 0; i < fill.Indices.Length; i += 3)
        {
            var z = fill.Indices.Skip(i).Take(3).Select(k => at[k].Z - 3).ToArray();
            Assert.False(z.Max() > 1e-4 && z.Min() < -1e-4);
        }
        // Tension and compression in two colours, which the legend names.
        Assert.Equal(2, d.Legend.Count);
        Assert.Contains(d.Legend, l => l.Words.StartsWith("Tension") && l.Words.Contains("100 kN"));
        Assert.Contains(d.Legend, l => l.Words.StartsWith("Compression") && l.Words.Contains("60 kN"));
    }

    [Fact]
    public void The_deflected_shape_moves_and_says_how_much_it_is_magnified()
    {
        var d = Draw(Shown.Deflection, Under(_ => 0, moves: t => new(0, 0, -0.02 * Math.Sin(Math.PI * t)), kind: UnderKind.Serviceability));
        Assert.True(d.CanMove);
        var solid = d.Layers.Single(l => !l.Lines && l.Moves != null);
        double Middle(double f) => Corners(solid, f).Where((_, i) => Math.Abs(solid.At[3 * i] - 4) < 0.01 && solid.At[3 * i + 2] > 2.5).Average(p => p.Z);
        Assert.Equal(3, Middle(0), 0.01);
        Assert.Equal(-0.02 * d.Magnified, Middle(1) - Middle(0), 0.01);
        Assert.InRange(0.02 * d.Magnified, 0.2, 2);
        // The ends turn with it: the top of the beam's start goes inwards, the bottom outwards.
        var start = Enumerable.Range(0, solid.At.Length / 3).Where(i => Math.Abs(solid.At[3 * i]) < 0.01 && solid.At[3 * i + 2] > 3.1).ToArray();
        Assert.NotEmpty(start);
        Assert.All(start, i => Assert.True(solid.Moves![3 * i] > 0));
        Assert.Contains(d.Legend, l => l.Words.Contains("20 mm"));
        Assert.Contains(d.Layers, l => l.Lines && l.Moves == null); // where it was
        // Forces and colours stand still.
        Assert.False(Draw(Shown.Bending, Under(t => t)).CanMove);
        Assert.Equal(0, Drawing.Swing(0), 1e-9);
        Assert.Equal(1, Drawing.Swing(Drawing.Period / 2), 1e-9);
    }

    /// <summary>Text is what makes Revit slow: the largest are written, and no more than can be read.</summary>
    [Fact]
    public void The_largest_values_stand_where_the_diagram_is_deepest()
    {
        var d = Draw(Shown.Bending, Under(t => 400 * t * (1 - t)));
        var (at, value) = Assert.Single(d.Labels);
        Assert.Equal(100, value, 1e-3);
        Assert.Equal(4, at.X, 1e-6);
        Assert.True(at.Z < 3);
        Assert.Equal(new[] { 130.0, 95, 20 }, Draw(Shown.Status, Under(_ => 0), uses: new[] { 0.2, 0.95, 1.3 }).Labels.Select(l => Math.Round(l.Value)));
        Assert.Equal(new[] { 500.0, -100 }, Draw(Shown.Reactions, Under(_ => 0)).Labels.Select(l => Math.Round(l.Value)));
        Assert.Empty(Draw(Shown.Sections, Under(_ => 0)).Labels);
        Assert.Equal(-20, Draw(Shown.Deflection, Under(_ => 0, moves: t => new(0, 0, 0.02 * Math.Sin(Math.PI * t)))).Labels[0].Value, 0.01); // up is less than nothing down
    }

    /// <summary>In a view of the real building the colours lie on the real members, which hang under the lines they are analysed on.</summary>
    [Fact]
    public void Results_can_be_drawn_where_the_real_members_are()
    {
        var under = Under(t => 400 * t * (1 - t), moves: t => new(0, 0, -0.02 * Math.Sin(Math.PI * t)));
        foreach (var what in new[] { Shown.Status, Shown.Deflection })
        {
            Drawing At(Func<int, Point3>? place) => Drawing.Of(Frame, Report(under), under, what, new(false, 1, null), null, place);
            var (line, real) = (At(null), At(m => m == 0 ? new(0, 0, -0.34) : default));
            for (var l = 0; l < line.Layers.Count; l++)
            {
                var moved = Corners(line.Layers[l]).Zip(Corners(real.Layers[l])).Select(p => p.Second - p.First).ToArray();
                Assert.All(moved, d => Assert.True(d.Length < 1e-5 || (d - new Point3(0, 0, -0.34)).Length < 1e-5));
                Assert.Contains(moved, d => d.Length > 0.3);
                Assert.Contains(moved, d => d.Length < 1e-5); // the others stay
            }
            double Highest(Drawing d) => d.Labels.Where(x => Math.Abs(x.At.X - 4) < 0.01).Max(x => x.At.Z); // the beam's, in its middle
            Assert.Equal(Highest(line) - 0.34, Highest(real), 1e-5);
        }
    }

    /// <summary>A concrete beam is so deep that a diagram from its middle would be inside it.</summary>
    [Fact]
    public void Among_real_members_a_diagram_starts_at_their_face()
    {
        var under = Under(t => 400 * t * (1 - t) - 40); // hogs at its ends, sags between
        Drawing At(Func<int, Point3>? place) => Drawing.Of(Frame, Report(under), under, Shown.Bending, new(false, 1, null), null, place);
        double[] Heights(Drawing d) => Corners(d.Layers.Single(l => !l.Lines)).Select(p => p.Z - 3).ToArray();
        var (line, real) = (Heights(At(null)), Heights(At(_ => default)));
        var half = Buildings.Secondary.Depth / 2;
        Assert.Contains(line, z => Math.Abs(z) < 0.01);
        Assert.All(real, z => Assert.True(Math.Abs(z) >= half)); // none of it inside
        Assert.Equal(line.Min() - half, real.Min(), 0.01);
        Assert.Equal(line.Max() + half, real.Max(), 0.01);
    }

    /// <summary>A beam inside a wall has nothing of its own to tell. It must not stay behind when the building moves.</summary>
    [Fact]
    public void What_has_no_movement_of_its_own_is_not_drawn_standing_still()
    {
        var under = Under(_ => 0, moves: t => new(0, 0, -0.02 * Math.Sin(Math.PI * t)), kind: UnderKind.Serviceability);
        var without = under with { Along = under.Along.Select((a, i) => i == 1 ? Array.Empty<float>() : a).ToArray() };
        Assert.True(Draw(Shown.Deflection, without).Layers.Sum(l => l.Indices.Length) < Draw(Shown.Deflection, under).Layers.Sum(l => l.Indices.Length));
        Assert.DoesNotContain(Corners(Draw(Shown.Deflection, without).Layers.Single(l => l.Moves != null)), p => Math.Abs(p.X) < 0.2 && p.Z is > 0.5 and < 2.5 && Math.Abs(p.Z - 3.0 / 8 * p.X) > 0.4);
    }

    [Fact]
    public void Drift_shows_columns_by_how_much_of_the_limit_they_use()
    {
        var under = Under(_ => 0, kind: UnderKind.Serviceability); // 20 mm in 3 m: twice h / 300
        var column = under.Along[1];
        for (var r = 0; r < column.Length; r += ForcesUnder.Numbers) column[r + 8] = -0.02f * column[r] / 3;
        var d = Draw(Shown.Drift, under);
        Assert.True(d.CanMove);
        Assert.Equal(Draw(Shown.Status, Under(_ => 0), uses: new[] { 1.5, 1.5, 1.5 }).ColourOf(1), d.ColourOf(1)); // over it: as a member that fails
        Assert.NotEqual(d.ColourOf(0), d.ColourOf(1));
    }

    [Fact]
    public void Reactions_push_up_from_below_and_an_uplift_pulls_down()
    {
        var d = Draw(Shown.Reactions, Under(_ => 0));
        var solid = d.Layers.Where(l => !l.Lines && l.Transparency == 0).SelectMany(l => Corners(l)).ToArray();
        Assert.True(solid.All(p => p.Z <= 1e-6)); // below what they hold
        var (big, small) = (solid.Where(p => p.X < 4).Min(p => p.Z), solid.Where(p => p.X > 4).Min(p => p.Z));
        Assert.Equal(5, big / small, 0.1);
        Assert.Contains(d.Legend, l => l.Words.Contains("500 kN"));
        Assert.Contains(d.Legend, l => l.Words.Contains("Uplift") && l.Words.Contains("100 kN"));
    }

    [Fact]
    public void Only_what_a_plan_shows_is_drawn_and_nothing_at_all_is_said()
    {
        var some = Draw(Shown.Status, Under(_ => 0), within: m => m.Role == MemberRole.Column);
        Assert.True(some.Layers.SelectMany(l => Corners(l)).Max(p => p.X) < 1);
        Assert.False(some.IsEmpty);
        Assert.True(Draw(Shown.Bending, Under(_ => 0)).IsEmpty); // no moment anywhere
        Assert.True(Draw(Shown.Status, Under(_ => 0), within: _ => false).IsEmpty);
        var (low, high) = some.Bounds;
        Assert.True(low.Z <= 0 && high.Z >= 3 && low.IsFinite && high.IsFinite);
        // A model's worth of members stays within what a graphics card takes in one go and draws at every frame.
        var member = Draw(Shown.Deflection, Under(_ => 0, moves: t => new(0, 0, -0.02 * t * (1 - t)))).Layers.Sum(l => l.At.Length / 3) / 3;
        Assert.InRange(member, 20, 400);
    }
}

using Konstrui.Scene;
using static Konstrui.Analysis.Tests.Buildings;

namespace Konstrui.Analysis.Tests;

/// <summary>How Revit's lines become a frame: what joins what, what holds it up, and which floors tie it together.</summary>
public class StructureTests
{
    private static int NodeAt(FrameStructure s, double x, double y, double z) => Array.FindIndex(s.Nodes, n => (n - new Point3(x, y, z)).Length < 0.03);

    [Fact]
    public void A_beam_that_ends_on_another_joins_it_there()
    {
        // Two columns, a main beam between them, and a floor beam from its middle to a third column.
        var s = FrameStructure.Build(Of(new[] { Column("A", 0, 0, 0, 4), Column("B", 0, 6, 0, 4), Column("C", 7, 3, 0, 4), Beam("main", new(0, 0, 4), new(0, 6, 4)), Beam("floor", new(0, 3, 4), new(7, 3, 4)) }));
        var middle = NodeAt(s, 0, 3, 4);
        Assert.Contains(s.PiecesOf[3], p => s.Pieces[p].J == middle);
        Assert.Equal(middle, s.Pieces[s.PiecesOf[4][0]].I);
        Assert.Equal(3, s.JointsOf[3].Length); // its ends and the middle
        // Only the member's own ends are pinned, not where it was cut.
        var main = s.PiecesOf[3].Select(p => s.Pieces[p]).ToArray();
        Assert.Equal(Pinned, main[0].StartFree);
        Assert.Equal(Pinned, main[^1].EndFree);
        Assert.All(main[1..], p => Assert.Equal(Directions.None, p.StartFree));
        Assert.All(main[..^1], p => Assert.Equal(Directions.None, p.EndFree));
        Assert.Equal(6, main.Sum(p => p.Length), 9);
    }

    [Fact]
    public void Ends_a_little_apart_join_and_ends_further_apart_do_not()
    {
        var near = FrameStructure.Build(Of(new[] { Column("A", 0, 0, 0, 4), Column("B", 6, 0, 0, 4), Beam("b", new(0.012, 0, 4), new(6, 0, 3.99)) }));
        Assert.Equal(near.Pieces[near.PiecesOf[0][^1]].J, near.Pieces[near.PiecesOf[2][0]].I);
        Assert.Empty(near.Notes);
        var apart = FrameStructure.Build(Of(new[] { Column("A", 0, 0, 0, 4), Column("B", 6, 0, 0, 4), Beam("b", new(0.1, 0, 4), new(5.9, 0, 4)) }));
        Assert.Empty(apart.PiecesOf[2]); // it hangs in the air
        Assert.Contains(apart.Notes, n => n.Contains("1 member") && n.Contains("left out"));
    }

    [Fact]
    public void Crossing_members_that_do_not_end_there_stay_apart()
    {
        var s = FrameStructure.Build(Of(new[] { Column("A", 0, 0, 0, 4), Column("B", 6, 0, 0, 4), Diagonal("x1", new(0, 0, 0), new(6, 0, 4)), Diagonal("x2", new(6, 0, 0), new(0, 0, 4)) }));
        Assert.Equal(4, s.Nodes.Length - s.PiecesOf[0].Length - s.PiecesOf[1].Length + 2); // the columns' ends, and nodes along the columns only
        Assert.Single(s.PiecesOf[2]);
    }

    [Fact]
    public void Column_feet_stand_on_pins_unless_Revit_has_supports()
    {
        var members = new[] { Column("A", 0, 0, 0, 4), Column("B", 6, 0, 0, 4), Beam("b", new(0, 0, 4), new(6, 0, 4)) };
        var s = FrameStructure.Build(Of(members));
        Assert.Equal(new[] { NodeAt(s, 0, 0, 0), NodeAt(s, 6, 0, 0) }.Order(), s.Supports.Keys.Order());
        Assert.All(s.Supports.Values, d => Assert.Equal(Directions.Pinned, d));
        s = FrameStructure.Build(Of(members, supports: new[] { new FrameSupport(new(0, 0, 0), Directions.All) }));
        Assert.Equal(Directions.All, s.Supports[NodeAt(s, 0, 0, 0)]);
        Assert.Equal(Directions.Pinned, s.Supports[NodeAt(s, 6, 0, 0)]);
    }

    [Fact]
    public void A_column_that_stands_on_a_beam_has_no_support_there()
    {
        var s = FrameStructure.Build(Of(new[] { Column("A", 0, 0, 0, 4), Column("B", 6, 0, 0, 4), Beam("b", new(0, 0, 4), new(6, 0, 4)), Column("on it", 3, 0, 4, 8) }));
        Assert.Equal(2, s.Supports.Count);
    }

    [Fact]
    public void Columns_joined_by_ground_beams_are_still_supported()
    {
        var s = FrameStructure.Build(Of(new[] { Column("A", 0, 0, 0, 4), Column("B", 6, 0, 0, 4), Beam("ground", new(0, 0, 0), new(6, 0, 0)), Beam("top", new(0, 0, 4), new(6, 0, 4)) }));
        Assert.Equal(2, s.Supports.Count);
    }

    [Fact]
    public void Nothing_to_stand_on_is_said()
    {
        Assert.Contains("support", Assert.Throws<FrameProblemException>(() => FrameStructure.Build(Of(new[] { Beam("b", new(0, 0, 4), new(6, 0, 4)) }))).Message);
        Assert.Contains("no analytical members", Assert.Throws<FrameProblemException>(() => FrameStructure.Build(FrameInput.Empty)).Message);
    }

    [Fact]
    public void A_section_of_no_known_size_is_named()
    {
        var input = Of(new[] { Column("A", 0, 0, 0, 4) }) with { Sections = new[] { Secondary, Primary, new FrameSection("Mystery", SectionShape.Other, 0, 0, 0, 0, 0) } };
        Assert.Contains("Mystery", Assert.Throws<FrameProblemException>(() => FrameStructure.Build(input)).Message);
    }

    [Fact]
    public void The_five_storey_building_comes_together()
    {
        var s = FrameStructure.Build(FiveStorey());
        Assert.Equal(20, s.Supports.Count);
        Assert.Equal(Levels, s.Floors.Select(f => f.Height));
        // Each floor: 20 columns, 15 middles of main beams, and the points along beams.
        Assert.All(s.Floors, f => Assert.All(f.Others.Append(f.Master), n => Assert.Equal(f.Height, s.Nodes[n].Z, 6)));
        Assert.All(s.Floors, f => Assert.Equal(s.Nodes.Count(n => Math.Abs(n.Z - f.Height) < 1e-6), f.Others.Length + 1));
        Assert.Empty(s.Notes);
        var column = s.Pieces[s.PiecesOf[0][0]];
        Assert.Equal(new Point3(0, 1, 0), column.Z); // the web runs along y
        Assert.Equal(new Point3(1, 0, 0), column.Y);
        Assert.All(s.Pieces, p => Assert.Equal(p.X.Cross(p.Y).Z, p.Z.Z, 9)); // right-handed
    }

    [Fact]
    public void Floors_in_panels_that_share_joints_move_as_one()
    {
        var input = FiveStorey();
        var bays = Levels.SelectMany(z => new[] { Floor(0, 0, 15, 18, z), Floor(15, 0, 30, 18, z) });
        var s = FrameStructure.Build(input with { Floors = bays.ToArray() });
        Assert.Equal(5, s.Floors.Count);
        Assert.All(s.Floors, f => Assert.Equal(2, f.Panels.Length));
    }

    [Fact]
    public void A_sloping_roof_is_left_out_as_a_floor_and_said()
    {
        var slope = new FrameFloor(9, "Roof", new[] { new Point3[] { new(0, 0, 4), new(6, 0, 4), new(6, 5, 5), new(0, 5, 5) } }, 1);
        var s = FrameStructure.Build(Of(new[] { Column("A", 0, 0, 0, 4), Column("B", 6, 0, 0, 4), Beam("b", new(0, 0, 4), new(6, 0, 4)) }, new[] { slope }));
        Assert.Empty(s.Floors);
        Assert.Contains(s.Notes, n => n.Contains("slop"));
    }
}

using Konstrui.Engine.Model;

namespace Konstrui.Engine.Tests;

/// <summary>What a building needs beyond a plain frame: sections facing a given way, floors rigid in plan, and floor mass.</summary>
public class BuildingModelTests
{
    /// <summary>Two columns 4 m high and 6 m apart, fixed at the foot, stiff about x and weak about y, with nothing between their heads.</summary>
    private static FrameModel3D Columns()
    {
        var m = new FrameModel3D();
        m.AddMaterial(1, Models.EMPa, 0.3);
        m.AddSection(1, 0.01, 1e-4, 2e-5, 1e-5); // Iy, Iz
        m.AddNode(1, 0, 0, 0); m.AddNode(2, 0, 0, 4); m.AddNode(3, 6, 0, 0); m.AddNode(4, 6, 0, 4);
        foreach (var (id, i, j) in new[] { (1, 1, 2), (2, 3, 4) })
        {
            var e = m.AddFrame(id, i, j, 1, 1);
            (e.LocalYx, e.LocalYy, e.LocalYz) = (1, 0, 0); // local y along x: bending about it is a push along y
        }
        m.AddFixedSupport(1);
        m.AddFixedSupport(3);
        return m;
    }

    private static double Tip(double force, double i) => force * 64 / (3 * Models.E * i); // F L³ / 3 E I

    [Fact]
    public async Task A_section_faces_the_way_it_is_told()
    {
        await using var engine = Engine.Client();
        var m = Columns();
        m.AddNodalLoad(2, fx: 10, fy: 10);
        var d = (await engine.Linear3dAsync(m)).Displacement(2);
        Assert.Equal(Tip(10, 1e-4), d.Uy, 9);
        Assert.Equal(Tip(10, 2e-5), d.Ux, 9);
    }

    [Fact]
    public async Task A_floor_rigid_in_plan_shares_a_push_between_its_columns()
    {
        await using var engine = Engine.Client();
        var m = Columns();
        m.AddNodalLoad(2, fx: 10);
        m.Constraints = new() { new FloorConstraint { MasterNode = 2, SlaveNodes = { 4 } } };
        var r = await engine.Linear3dAsync(m);
        Assert.Equal(Tip(5, 2e-5), r.Displacement(2).Ux, 9);
        Assert.Equal(r.Displacement(2).Ux, r.Displacement(4).Ux, 12);
    }

    [Fact]
    public async Task Mass_put_on_the_joints_sets_the_period()
    {
        await using var engine = Engine.Client();
        var m = Columns();
        m.Masses = new() { Nodal = { new NodalMass3D { NodeId = 2, MassX = 50, MassY = 50, MassZ = 0 }, new NodalMass3D { NodeId = 4, MassX = 50, MassY = 50, MassZ = 0 } } };
        var modes = await engine.Modal3dAsync(new ModalInput3D { Solver = m, Densities = { ["1"] = 1 } }, 2);
        var k = 3 * Models.E * 2e-5 / 64; // the weak way first
        Assert.Equal(2 * Math.PI * Math.Sqrt(50 / k), modes.Modes[0].Period, 3);
        Assert.InRange(modes.TotalMass, 100, 100.2);
    }
}

using System.Numerics;
using System.Runtime.InteropServices;
using Konstrui.Scene;

namespace Konstrui.Scene.Tests;

/// <summary>The view cube against what was measured on Revit 2025's own.</summary>
public class ViewCubeTests
{
    private const int W = 1300, H = 1200;
    private const float Degree = MathF.PI / 180;

    private static ViewCube Cube(float trueNorth = 0)
    {
        var c = new ViewCube { TrueNorth = trueNorth * Degree };
        c.Place(W, H, 1);
        return c;
    }

    private static OrbitCamera Looking(float yaw, float pitch) => new() { Yaw = yaw * Degree, Pitch = pitch * Degree };

    /// <summary>Every place that shows, and where its middle is, found by looking under every pixel.</summary>
    private static Dictionary<CubeSpot, Vector2> Shown(ViewCube cube, OrbitCamera cam)
    {
        var sums = new Dictionary<CubeSpot, (Vector2 Sum, int N)>();
        for (var x = cube.Left; x < W; x++)
            for (var y = 0; y < cube.Side; y++)
                if (cube.At(cam, x, y) is { Part: not CubePart.None } s)
                {
                    var (sum, n) = sums.GetValueOrDefault(s);
                    sums[s] = (sum + new Vector2(x, y), n + 1);
                }
        return sums.ToDictionary(s => s.Key, s => s.Value.Sum / s.Value.N);
    }

    [Theory] // the view's size, and the side of the cube's square there, both in pixels at 150 %
    [InlineData(1692, 1154, 270)]
    [InlineData(1362, 924, 235)]
    [InlineData(1112, 774, 196)]
    [InlineData(862, 624, 159)]
    [InlineData(522, 1154, 132)]
    [InlineData(1692, 424, 108)]
    [InlineData(442, 324, 82)]
    [InlineData(292, 224, 78)]
    public void It_is_as_big_as_Revits_in_a_view_of_the_same_size(int width, int height, int side)
    {
        var c = new ViewCube();
        c.Place(width, height, 1.5f);
        Assert.InRange(c.Side, side - 1.5, side + 1.5);
        Assert.Equal(width, c.Left + c.Side); // in the corner, like Revit's
    }

    public static TheoryData<int, int, int, float, float> Sides => new()
    {
        { 0, -1, 0, 0, 0 }, { 1, 0, 0, -90, 0 }, { 0, 1, 0, 180, 0 }, { -1, 0, 0, 90, 0 }, { 0, 0, 1, 0, 90 }, { 0, 0, -1, 0, -90 },
    };

    [Theory]
    [MemberData(nameof(Sides))]
    public void Each_side_is_seen_square_on_after_a_click(int x, int y, int z, float yaw, float pitch)
    {
        var cube = Cube();
        var cam = new OrbitCamera(); // from the south-west and above
        cube.LookFrom(cam, new CubeSpot(CubePart.Cube, x, y, z));
        Assert.Equal(0, MathF.IEEERemainder(cam.Yaw - yaw * Degree, MathF.Tau), 4);
        Assert.Equal(pitch * Degree, cam.Pitch, 4);
        Assert.Equal(-1, Vector3.Dot(cam.Forward, new Vector3(x, y, z)), 4);
        Assert.True(float.IsFinite(cam.View.M11) && Matrix4x4.Invert(cam.View, out _)); // straight down too
        var shown = Shown(cube, cam);
        // Only that side, its edges and corners, and an arrow to each of the four around it.
        Assert.Equal(9, shown.Keys.Count(s => s.Part == CubePart.Cube));
        Assert.All(shown.Keys.Where(s => s.Part == CubePart.Cube), s => Assert.Equal(1, Vector3.Dot(s.Direction, new Vector3(x, y, z))));
        var arrows = shown.Keys.Where(s => s.Part == CubePart.Arrow).ToArray();
        Assert.Equal(4, arrows.Length);
        Assert.All(arrows, a => { Assert.Equal(1, a.Direction.Length()); Assert.Equal(0, Vector3.Dot(a.Direction, new Vector3(x, y, z))); });
        Assert.Contains(new CubeSpot(CubePart.RollLeft), shown.Keys);
        Assert.Contains(new CubeSpot(CubePart.RollRight), shown.Keys);
    }

    [Fact]
    public void Every_one_of_the_26_places_can_be_reached_and_leads_to_its_view()
    {
        var cube = Cube();
        var reached = new HashSet<CubeSpot>();
        for (var yaw = -170; yaw <= 180; yaw += 35)
            foreach (var pitch in new[] { -50, -20, 25, 55 })
            {
                var cam = Looking(yaw, pitch);
                foreach (var (spot, _) in Shown(cube, cam))
                {
                    if (spot.Part != CubePart.Cube) continue;
                    reached.Add(spot);
                    var view = cam.Copy();
                    cube.LookFrom(view, spot);
                    Assert.Equal(-1, Vector3.Dot(view.Forward, Vector3.Normalize(spot.Direction)), 3);
                    Assert.Equal(spot, cube.Nearest(view)); // and there the cube says so
                }
            }
        Assert.Equal(26, reached.Count);
    }

    [Theory]
    [InlineData(36.9f, 20.26f, -1, -1, 1)]
    [InlineData(20, 35.264f, 0, -1, 1)]
    [InlineData(60, 45, -1, -1, 1)]
    [InlineData(90, 45, -1, 0, 1)]
    [InlineData(180, 30, 0, 1, 1)]
    [InlineData(150, 10, -1, 1, 0)]
    [InlineData(0, 5, 0, -1, 0)]
    public void The_nearest_view_is_the_one_Revit_tints(float yaw, float pitch, int x, int y, int z) =>
        Assert.Equal(new CubeSpot(CubePart.Cube, x, y, z), new ViewCube().Nearest(Looking(yaw, pitch)));

    [Fact]
    public void The_compass_shows_true_north()
    {
        var cube = Cube(trueNorth: 26);
        var cam = Looking(0, 90); // from above, project north up
        var shown = Shown(cube, cam);
        var middle = new Vector2(cube.Left + cube.Side / 2f, cube.Side / 2f);
        var north = shown[new CubeSpot(CubePart.Compass, 0, 1)] - middle;
        Assert.InRange(MathF.Atan2(north.X, -north.Y) / Degree, 24.5f, 27.5f); // clockwise from straight up
        cube.LookFrom(cam, new CubeSpot(CubePart.Compass, 0, -1));
        Assert.Equal(26, cam.Yaw / Degree, 2); // from true south, looking true north
        Assert.Contains(new CubeSpot(CubePart.Compass), shown.Keys); // the ring itself, to drag
        cube.ShowCompass = false;
        Assert.DoesNotContain(Shown(cube, Looking(0, 90)).Keys, s => s.Part == CubePart.Compass);
    }

    [Fact]
    public void With_another_front_the_cube_turns_and_the_compass_does_not()
    {
        var cube = Cube(trueNorth: 10);
        var compass = Shown(cube, Looking(30, 90))[new CubeSpot(CubePart.Compass, 0, 1)];
        cube.Front = 30 * Degree;
        Assert.Equal(compass, Shown(cube, Looking(30, 90))[new CubeSpot(CubePart.Compass, 0, 1)]);
        var cam = Looking(-100, 40);
        cube.LookFrom(cam, new CubeSpot(CubePart.Cube, 0, -1, 0));
        Assert.Equal(30, cam.Yaw / Degree, 3);
        Assert.Equal(new CubeSpot(CubePart.Cube, 0, -1, 0), cube.Nearest(cam));
        Assert.Contains(new CubeSpot(CubePart.RollLeft), Shown(cube, cam).Keys); // seen square on
        cam.Yaw += 3 * Degree;
        Assert.Equal(-3, cube.Settle(cam).Yaw / Degree, 2);
        cube.LookFrom(cam, new CubeSpot(CubePart.Cube, 0, 0, 1));
        Assert.Equal(30, cam.Yaw / Degree, 3); // TOP reads upright from that front
    }

    [Fact]
    public void From_below_the_compass_is_in_front_of_the_cube()
    {
        var cube = Cube();
        CubePart Under(float yaw, float pitch)
        {
            // Where the south letter is, which the cube covers from above on the far side only.
            var cam = Looking(yaw, pitch);
            return Shown(cube, cam).Keys.Any(s => s is { Part: CubePart.Compass, Y: -1 }) ? CubePart.Compass : CubePart.Cube;
        }
        Assert.Equal(CubePart.Compass, Under(0, -20)); // passes across FRONT
        Assert.Equal(CubePart.Cube, Under(180, 20));    // hidden behind BACK
    }

    [Theory]
    [InlineData(3, 4, 0, 0)]          // both angles near FRONT's
    [InlineData(48, 20.26f, 45, 20.26f)] // only the turn is near: the pitch stays
    [InlineData(36.9f, 33, 36.9f, 35.264f)]
    [InlineData(20, 20, 20, 20)]       // near nothing
    [InlineData(93, 87, 90, 90)]       // TOP, at the nearest quarter turn
    public void A_view_let_go_near_a_standard_one_settles_there(float yaw, float pitch, float toYaw, float toPitch)
    {
        var cam = Looking(yaw, pitch);
        var (turn, tip) = new ViewCube().Settle(cam);
        Assert.Equal(toYaw, (cam.Yaw + turn) / Degree, 2);
        Assert.Equal(toPitch, (cam.Pitch + tip) / Degree, 2);
    }

    [Fact]
    public void Roll_arrows_turn_the_picture_a_quarter()
    {
        var front = Looking(0, 0);
        ViewCube.Turn(front, CubePart.RollLeft); // the building's right goes up
        Assert.Equal(1, front.Up.X, 4);
        Assert.Equal(-1, front.Right.Z, 4);
        for (var i = 0; i < 3; i++) ViewCube.Turn(front, CubePart.RollLeft);
        Assert.Equal(0, MathF.Abs(front.Roll), 4);
        foreach (var pitch in new[] { 90, -90 })
        {
            // Straight down or up it is a walk around the model, so orbiting from there stays upright.
            var cam = Looking(0, pitch);
            var right = cam.Right;
            ViewCube.Turn(cam, CubePart.RollLeft);
            Assert.Equal(0, cam.Roll);
            Assert.Equal(1, Vector3.Dot(right, cam.Up), 4);
        }
    }

    [Fact]
    public void What_is_lit_lies_where_the_mouse_finds_it()
    {
        var cube = Cube(trueNorth: 26);
        var v = new List<OverlayVertex>();
        foreach (var cam in new[] { Looking(-40, 28), Looking(0, 0), Looking(30, -40) })
            foreach (var (spot, at) in Shown(cube, cam))
            {
                cube.Build(cam, spot, 1, v);
                Assert.Equal(0, v.Count % 3);
                // Whatever is lit is blue; nothing else is.
                var lit = v.Where(x => x.Fill.B > x.Fill.R + 45 && x.Fill.A > 0).Select(x => new Vector2(cube.Left + (x.Position.X + 1) / 2 * cube.Side, (1 - x.Position.Y) / 2 * cube.Side)).ToArray();
                if (spot is { Part: CubePart.Compass, IsView: true }) continue; // its colour comes from the label picture
                Assert.NotEmpty(lit);
                Assert.InRange(at.X, lit.Min(p => p.X) - 1, lit.Max(p => p.X) + 1);
                Assert.InRange(at.Y, lit.Min(p => p.Y) - 1, lit.Max(p => p.Y) + 1);
            }
    }

    [Theory]
    [InlineData(900, 700, 1f, true)]
    [InlineData(2560, 1400, 2f, true)]
    [InlineData(260, 200, 1.5f, true)] // a small tile: a smaller cube
    [InlineData(100, 90, 1f, false)]   // no room
    [InlineData(1, 1, 1f, false)]
    public void It_stays_inside_its_square_or_away(int w, int h, float dpi, bool shown)
    {
        var cube = new ViewCube { LetterOutlines = new[] { new[] { new[] { new Vector2(-0.5f, -0.4f), new Vector2(0.5f, 0.4f) } } } };
        cube.Place(w, h, dpi);
        Assert.Equal(shown, cube.Side > 0);
        var v = new List<OverlayVertex>();
        for (var yaw = 0; yaw < 360; yaw += 40)
            for (var pitch = -90; pitch <= 90; pitch += 15)
                foreach (var awake in new[] { 0f, 0.4f, 1f })
                {
                    cube.Build(Looking(yaw, pitch), default, awake, v);
                    Assert.Equal(shown, v.Count > 0);
                    Assert.All(v, x => { Assert.InRange(x.Position.X, -1.02f, 1.02f); Assert.InRange(x.Position.Y, -1.02f, 1.02f); Assert.True(x.Position.Z > 0); });
                }
    }

    [Fact]
    public void Overlay_corners_have_the_layout_the_shader_reads()
    {
        Assert.Equal(OverlayVertex.SizeInBytes, Marshal.SizeOf<OverlayVertex>());
        Assert.Equal(OverlayVertex.OffsetLabel, (int)Marshal.OffsetOf<OverlayVertex>("<Label>k__BackingField"));
        Assert.Equal(OverlayVertex.OffsetInk, (int)Marshal.OffsetOf<OverlayVertex>("<Ink>k__BackingField"));
        Assert.Equal(ViewCube.LabelColumns * ViewCube.LabelRows, ViewCube.EmptyLabel + 1);
        Assert.Equal(ViewCube.LetterLabel, ViewCube.Words.Count);
    }
}

public class CameraFeelTests
{
    private static Vector2 OnScreen(OrbitCamera cam, Vector3 p) { var c = Vector4.Transform(new Vector4(p, 1), cam.ViewProjection(1.5f)); return new Vector2(c.X, c.Y) / c.W; }

    [Theory]
    [InlineData(false, 0f)]
    [InlineData(true, 0f)]
    [InlineData(true, 1.1f)]
    public void Orbiting_turns_about_the_model_and_not_what_is_looked_at(bool parallel, float roll)
    {
        var pivot = new Vector3(3, -4, 5);
        var cam = new OrbitCamera { Target = new Vector3(20, 10, 2), Distance = 60, Yaw = 0.4f, Pitch = 0.3f, Parallel = parallel, Roll = roll, Reach = 200 };
        var before = OnScreen(cam, pivot);
        cam.OrbitAround(pivot, 120, -45);
        Assert.Equal(before.X, OnScreen(cam, pivot).X, 3);
        Assert.Equal(before.Y, OnScreen(cam, pivot).Y, 3);
        Assert.NotEqual(new Vector3(20, 10, 2), cam.Target);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(MathF.PI / 2)]
    [InlineData(-2f)]
    public void The_near_side_follows_the_mouse_however_the_picture_is_turned(float roll)
    {
        var cam = new OrbitCamera { Distance = 50, Yaw = 0.4f, Pitch = 0.2f, Roll = roll, Parallel = true, Reach = 100 };
        var near = -cam.Forward * 10; // on the side of the model towards the viewer
        var before = OnScreen(cam, near);
        cam.OrbitAround(Vector3.Zero, 6, 0);
        var moved = OnScreen(cam, near) - before;
        Assert.True(moved.X > 0 && moved.X > 5 * MathF.Abs(moved.Y), $"{moved}");
    }

    [Fact]
    public void In_parallel_projection_size_does_not_change_with_distance_and_depth_still_sorts()
    {
        var cam = new OrbitCamera { Distance = 40, Yaw = 0, Pitch = 0, Parallel = true, Reach = 80 };
        var still = new OrbitCamera { Distance = 40, Yaw = 0, Pitch = 0 };
        Assert.Equal(OnScreen(still, new Vector3(5, 0, 3)).X, OnScreen(cam, new Vector3(5, 0, 3)).X, 4); // at the target's distance both agree
        Assert.Equal(OnScreen(cam, new Vector3(5, -30, 3)).X, OnScreen(cam, new Vector3(5, 60, 3)).X, 4);
        var last = 2f;
        foreach (var away in new[] { -79f, -30, 0, 30, 79 })
        {
            var c = Vector4.Transform(new Vector4(0, away, 0, 1), cam.ViewProjection(1.5f));
            Assert.Equal(1, c.W);
            Assert.InRange(c.Z, 0, 1);
            Assert.True(c.Z < last);
            last = c.Z;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fit_comes_as_close_as_it_can(bool parallel)
    {
        var bounds = new SceneBounds(new Vector3(-30, -10, 0), new Vector3(30, 10, 25));
        foreach (var (yaw, pitch) in new[] { (0f, 0f), (0.7f, 0.4f), (-2f, 1.2f), (1f, -MathF.PI / 2) })
            foreach (var aspect in new[] { 0.5f, 1.5f })
            {
                var cam = new OrbitCamera { Yaw = yaw, Pitch = pitch, Parallel = parallel, Reach = 200 };
                cam.Fit(bounds, aspect);
                var vp = cam.ViewProjection(aspect);
                var most = bounds.Corners().Max(p => { var c = Vector4.Transform(new Vector4(p, 1), vp); return MathF.Max(MathF.Abs(c.X / c.W), MathF.Abs(c.Y / c.W)); });
                Assert.InRange(most, 0.85f, 1f);
            }
    }

    [Fact]
    public void A_move_starts_and_ends_where_it_should_and_goes_the_short_way()
    {
        var from = new OrbitCamera { Yaw = 3.0f, Pitch = 0.2f, Distance = 10, Target = new Vector3(1, 2, 3) };
        var to = new OrbitCamera { Yaw = -3.0f, Pitch = 1f, Distance = 1000, Target = new Vector3(4, 5, 6), Roll = MathF.PI / 2 };
        var move = new CameraMove(from, to, 0.5);
        var cam = new OrbitCamera();
        Assert.False(move.Apply(cam, 0));
        Assert.Equal(3.0f, cam.Yaw, 4);
        Assert.Equal(10, cam.Distance, 3);
        Assert.False(move.Apply(cam, 0.25));
        Assert.InRange(cam.Yaw, 3.0f, 3.3f); // on through half a turn, not back through 0
        Assert.True(move.Apply(cam, 9));
        Assert.Equal((to.Yaw, to.Roll, to.Target), (cam.Yaw, cam.Roll, cam.Target));
        Assert.Equal(1000, cam.Distance, 1);
    }

    [Fact]
    public void One_notch_of_the_wheel_is_Revits()
    {
        var cam = new OrbitCamera { Distance = 382.218f };
        cam.Zoom(1);
        Assert.Equal(332.363f, cam.Distance, 1); // measured in Revit 2025: the width of the same view before and after
        cam.Zoom(1);
        Assert.Equal(289.012f, cam.Distance, 1);
    }
}

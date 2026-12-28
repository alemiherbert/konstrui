using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Konstrui.Scene;

namespace Konstrui.Viewer.Tests;

/// <summary>The mouse does in the 3D window what it does in Revit's 3D views.</summary>
[Collection("The window's program")]
public sealed class MouseTests : ViewerSession
{
    private readonly record struct Look(float Yaw, float Pitch, float Distance, string Target);

    private Look Now()
    {
        var f = Field("view").Split(' ');
        float N(int i) => float.Parse(f[i], CultureInfo.InvariantCulture);
        return new Look(N(0), N(1), N(2), string.Join(' ', f[3..]));
    }

    private string Field(string name) => Tell("status").Split('|').Single(x => x.StartsWith(name + "=", StringComparison.Ordinal))[(name.Length + 1)..];

    private Look Settled()
    {
        var c = Stopwatch.StartNew();
        while (Field("moving") == "True") { Assert.True(c.Elapsed.TotalSeconds < 10, "it never stopped turning"); Thread.Sleep(20); }
        return Now();
    }

    /// <summary>Where a place on the cube is, in pixels.</summary>
    private string Cube(string place)
    {
        var at = Tell("cube " + place);
        Assert.True(at != "not shown", $"{place} does not show from {Now()}");
        return at;
    }

    private void Do(string mouse) => Assert.Equal("ok", Tell("mouse " + mouse));

    [Fact]
    public void Middle_pans_shift_middle_orbits_the_wheel_zooms_and_a_double_click_fits()
    {
        Showing();
        var start = Now();
        Do("middle 400 300 480 330");
        var panned = Now();
        Assert.NotEqual(start.Target, panned.Target);
        Assert.Equal(start with { Target = "" }, panned with { Target = "" });

        Do("shift 400 300 480 330");
        var turned = Now();
        // 80 pixels of half a turn over the height of the view, and 30 over its width: Revit's speeds.
        var size = Field("panel").Split('x').Select(float.Parse).ToArray();
        Assert.Equal(80 * 180 / size[1], turned.Yaw - panned.Yaw, 0.15f);
        Assert.Equal(30 * 180 / size[0], turned.Pitch - panned.Pitch, 0.15f);
        Assert.Equal(panned.Distance, turned.Distance);

        Do("wheel 400 300");
        Assert.True(Now().Distance < turned.Distance);

        Do("double 400 300");
        var whole = Now();
        Assert.Equal(turned with { Target = start.Target, Distance = whole.Distance }, whole); // the middle of the model again, from the same side
        Do("wheel 200 100");
        Do("middle 400 300 300 200");
        Do("double 400 300");
        Assert.Equal(whole, Now());
    }

    [Fact]
    public void The_left_button_leaves_the_view_alone_away_from_the_cube()
    {
        Showing();
        var start = Now();
        Do("left 400 300 500 360");
        Do("left 400 300");
        Assert.Equal(start, Settled());
    }

    [Fact]
    public void The_cube_turns_the_view_by_click_and_by_drag_and_home_goes_back()
    {
        Showing();
        var home = Now();
        Do("left " + Cube("cube 0 -1 0"));
        var front = Settled();
        Assert.Equal((0f, 0f), (front.Yaw, front.Pitch));
        Do("left " + Cube("arrow 1 0 0")); // the arrow beside FRONT
        Assert.Equal(-90f, Settled().Yaw);
        Do("left " + Cube("arrow 0 0 1"));
        var top = Settled();
        Assert.Equal((-90f, 90f), (top.Yaw, top.Pitch));

        var at = Cube("cube 0 0 1").Split(' ').Select(int.Parse).ToArray();
        Do($"left {at[0]} {at[1]} {at[0] - 30} {at[1] - 25}");
        var dragged = Settled();
        Assert.True(dragged.Yaw < top.Yaw - 10 && dragged.Pitch < top.Pitch - 10, $"{top} -> {dragged}");

        Do("left " + Cube("home 0 0 0"));
        Assert.Equal(home, Settled());
    }

    [Fact]
    public void Let_go_near_one_of_its_views_the_cube_settles_there()
    {
        Showing();
        Do("left " + Cube("cube 0 -1 0"));
        Settled();
        var at = Cube("cube 0 -1 0").Split(' ').Select(int.Parse).ToArray();
        Do($"left {at[0]} {at[1]} {at[0] + 7} {at[1] + 6}"); // a few degrees off
        var front = Settled();
        Assert.Equal((0f, 0f), (front.Yaw, front.Pitch));
        Do($"left {at[0]} {at[1]} {at[0] + 30} {at[1] + 6}"); // well past it sideways, still level
        var beside = Settled();
        Assert.True(beside.Yaw > 10 && beside.Pitch == 0, $"{beside}");
    }

    [Fact]
    public void The_roll_arrows_the_compass_and_the_menu_do_what_they_say()
    {
        Showing();
        Do("left " + Cube("cube 0 -1 0"));
        Settled();
        Do("left " + Cube("rollleft 0 0 0"));
        Settled();
        Assert.Equal("90.0", Field("roll"));
        Do("left " + Cube("rollright 0 0 0"));
        Settled();
        Assert.Equal("0.0", Field("roll"));

        Assert.Equal("True", Field("parallel")); // as Revit's 3D views are
        Assert.Equal("ok", Tell("menu Perspective"));
        Assert.Equal("False", Field("parallel"));
        Assert.Equal("ok", Tell("menu Orient to a Direction/Southeast Isometric"));
        var iso = Settled();
        Assert.Equal((-45f, 35.3f), (iso.Yaw, iso.Pitch));
        Assert.Equal("ok", Tell("menu Set Current View as Home"));
        Do("left " + Cube("compass 0 -1 0")); // S
        Assert.Equal(0f, Settled().Yaw);
        Assert.Equal("ok", Tell("menu Go Home"));
        Assert.Equal(iso, Settled());
        Assert.Equal("ok", Tell("menu Show Compass"));
        Assert.Equal("not shown", Tell("cube compass 0 -1 0"));

        // The Revit file's own views.
        Assert.Equal("ok", Tell("menu Orient to View/Elevations/East & West"));
        Assert.Equal((-90f, 0f), (Settled().Yaw, Now().Pitch));
        Assert.Equal("ok", Tell("menu Set Front to View/Elevations/East & West"));
        Assert.Equal((-90f, 0f), (Settled().Yaw, Now().Pitch));
        Cube("arrow 0 0 1"); // the cube faces its FRONT squarely now
        Do("left " + Cube("cube 0 -1 0"));
        Assert.Equal(-90f, Settled().Yaw);
        Assert.Equal("ok", Tell("menu Reset Front"));
        Cube("cube 1 0 0"); // and RIGHT again
        Assert.Equal("greyed out", Tell("menu Save View"));
    }

    [Fact]
    public void The_cube_wakes_when_the_mouse_comes_near_and_goes_back_to_sleep()
    {
        Showing();
        // Told again and again, as a mouse does: Windows also tells a new window where the real mouse is, at any moment.
        string Until(string wanted, string? point = null)
        {
            var c = Stopwatch.StartNew();
            while (Field("awake") != wanted && c.Elapsed.TotalSeconds < 5)
            {
                if (point != null) Tell("point " + point);
                Thread.Sleep(20);
            }
            return Field("awake");
        }
        Assert.Equal("0.00", Until("0.00"));
        Assert.Equal("1.00", Until("1.00", Cube("home 0 0 0")));
        Assert.Equal("0.00", Until("0.00", "10 300"));
        var drawn = Field("drawn");
        Thread.Sleep(300);
        Assert.Equal(drawn, Field("drawn")); // and then nothing is drawn any more
    }

    [Fact]
    public void The_scroll_bars_move_the_view_as_far_as_Revits_do_and_go_back_to_the_middle()
    {
        Showing();
        Do("left " + Cube("cube 0 -1 0")); // from the front, up on screen is up and right is right
        Settled();
        var size = Field("panel").Split('x').Select(float.Parse).ToArray();
        float[] Target() => Now().Target.Split(' ').Select(t => float.Parse(t, CultureInfo.InvariantCulture)).ToArray();
        var metres = 2 * Now().Distance * MathF.Tan(MathF.PI / 8) / size[1]; // a pixel, at the target
        var start = Target();
        Assert.Equal("middle middle", Field("bars"));

        Assert.Equal("ok", Tell("scroll down"));
        Assert.Equal(-0.12f * size[1] * metres, Target()[2] - start[2], 0.02f);
        Assert.Equal("ok", Tell("scroll right page"));
        Assert.Equal(size[0] * metres, Target()[0] - start[0], 0.02f);
        Assert.Equal("moved moved", Field("bars"));
        Assert.Equal("ok", Tell("scroll left page"));
        Assert.Equal("ok", Tell("scroll up"));
        Assert.Equal(start[2], Target()[2], 0.02f);

        Tell("scroll down");
        Do("wheel 400 300");
        var c = Stopwatch.StartNew();
        while (Field("bars") != "middle middle") { Assert.True(c.Elapsed.TotalSeconds < 5, Field("bars")); Thread.Sleep(20); }
    }

    [Fact]
    public void The_cube_shows_the_levels_too_at_one_size_from_every_side()
    {
        var p = Showing();
        // Levels that reach much further than the building, and to one side of it.
        var m = Building(2, 2, 3, 3);
        p.Send(m with { Around = new SceneBounds(new Vector3(-60, -20, -1), new Vector3(20, 30, 12)) });
        Do("left " + Cube("cube 0 0 1"));
        var top = Settled();
        Assert.Equal("-20.000 5.000 5.500", top.Target);
        for (var i = 0; i < 5; i++) Do("wheel 300 300");
        Assert.True(Now().Distance < top.Distance * 0.6f);
        Do("left " + Cube("cube 0 -1 1")); // back out while it turns
        Assert.Equal(top.Distance, Settled().Distance, 0.002f);
        Do("left " + Cube("cube 1 -1 1"));
        var corner = Settled();
        Assert.Equal(45, MathF.Abs(corner.Yaw), 0.1f);
        Assert.Equal(top with { Yaw = corner.Yaw, Pitch = corner.Pitch }, corner);
        Tell("menu Go Home");
        Assert.Equal((top.Distance, top.Target), (Settled().Distance, Now().Target));
    }
}

using System.Drawing;
using System.Windows.Forms;
using Konstrui.Scene;

namespace Konstrui.Viewer;

/// <summary>
/// The view cube's menu, from the small arrow beside it or a right click on it: the same entries as
/// Revit's, in the same order. Those that need something this window does not have yet are greyed out.
/// </summary>
internal sealed class CubeMenu
{
    private readonly Control _on;
    private readonly Action _draw;

    /// <param name="draw">Draws if there is something to: while the menu is open the window's own loop does not run.</param>
    public CubeMenu(Control on, Action draw)
    {
        _on = on;
        _draw = draw;
    }

    public required OrbitCamera Camera { get; init; }
    public required ViewCube Cube { get; init; }
    public required Action GoHome { get; init; }
    public required Action SetHome { get; init; }
    public required Action Help { get; init; }

    /// <summary>Turns the view to a yaw and a pitch, radians.</summary>
    public required Action<double, double> LookAlong { get; init; }

    /// <summary>The views of the Revit file.</summary>
    public IReadOnlyList<NamedView> Views { get; set; } = Array.Empty<NamedView>();

    public bool IsOpen { get; private set; }

    /// <summary>Opens it once the click that asked for it has been dealt with.</summary>
    public void Open(Point at) => _on.BeginInvoke(() =>
    {
        if (IsOpen) return;
        IsOpen = true;
        Action? chosen;
        try { chosen = PopupMenu.Choose(Entries(), _on, at, _draw); }
        finally { IsOpen = false; }
        chosen?.Invoke();
        _on.Invalidate();
    });

    public IReadOnlyList<MenuEntry> Entries()
    {
        const double isometric = 0.6154797086703874; // the pitch that shows three sides alike
        MenuEntry Direction(string name, double from, double pitch) => new(name, () => LookAlong(from * Math.PI / 180, pitch));
        return new[]
        {
            new MenuEntry("Go Home\tHome", GoHome),
            MenuEntry.Line,
            new MenuEntry("Save View"),
            MenuEntry.Line,
            new MenuEntry("Lock to Selection"),
            MenuEntry.Line,
            new MenuEntry("Perspective", () => Camera.Parallel = false, !Camera.Parallel),
            new MenuEntry("Orthographic", () => Camera.Parallel = true, Camera.Parallel),
            MenuEntry.Line,
            new MenuEntry("Set Current View as Home", SetHome),
            new MenuEntry("Set Front to View", Below: ByGroup(v =>
            {
                Cube.Front = (float)v.Yaw;
                LookAlong(v.Yaw, 0);
            })),
            new MenuEntry("Reset Front", () => Cube.Front = 0),
            new MenuEntry("Show Compass", () => Cube.ShowCompass = !Cube.ShowCompass, Cube.ShowCompass),
            MenuEntry.Line,
            new MenuEntry("Orient to View", Below: ByGroup(v => LookAlong(v.Yaw, v.Pitch))),
            // Named by where they look from: seen from the north, the camera looks south.
            new MenuEntry("Orient to a Direction", Below: new[]
            {
                Direction("North", 180, 0), Direction("South", 0, 0), Direction("East", -90, 0), Direction("West", 90, 0),
                Direction("Northeast Isometric", -135, isometric), Direction("Northwest Isometric", 135, isometric),
                Direction("Southeast Isometric", -45, isometric), Direction("Southwest Isometric", 45, isometric),
                Direction("Top", 0, Math.PI / 2),
            }),
            new MenuEntry("Orient to a Plane..."),
            MenuEntry.Line,
            new MenuEntry("Help...", Help),
            new MenuEntry("Options..."),
        };
    }

    private IReadOnlyList<MenuEntry> ByGroup(Action<NamedView> press) =>
        Views.GroupBy(v => v.Group).Select(g => new MenuEntry(g.Key, Below: g.Select(v => new MenuEntry(v.Name, () => press(v))).ToArray())).ToArray();

    /// <summary>Tests only: presses an entry, named with those above it: "Orient to a Direction/Top".</summary>
    public string Press(string path)
    {
        var entries = Entries();
        MenuEntry? found = null;
        foreach (var name in path.Split('/'))
        {
            found = entries.FirstOrDefault(e => e.Text.Split('\t')[0] == name);
            if (found == null) return "no such entry";
            entries = found.Below ?? Array.Empty<MenuEntry>();
        }
        if (found?.Press == null) return "greyed out";
        found.Press();
        _on.Invalidate();
        return "ok";
    }
}

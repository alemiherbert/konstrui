using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Konstrui.Viewer;

/// <summary>One entry of a menu. No text is a line between entries, no action (and nothing below it) is greyed out.</summary>
internal sealed record MenuEntry(string Text, Action? Press = null, bool Ticked = false, IReadOnlyList<MenuEntry>? Below = null)
{
    public static readonly MenuEntry Line = new("");
}

/// <summary>A menu drawn by Windows itself, so it looks the same as Revit's.</summary>
internal static class PopupMenu
{
    private const uint Disabled = 0x1, Ticked = 0x8, HasBelow = 0x10, Separator = 0x800;
    private const uint RightButton = 0x2, BottomAt = 0x20, ReturnChoice = 0x100;

    /// <summary>Shows it and waits for a choice. Returns what to do, or null.</summary>
    /// <param name="draw">Called often while it is open: messages are handled then, but the window's own drawing loop does not run.</param>
    /// <param name="above">Opens it upwards from the point.</param>
    public static Action? Choose(IReadOnlyList<MenuEntry> entries, Control on, Point at, Action? draw = null, bool above = false)
    {
        var actions = new List<Action>();
        var menu = Make(entries, actions);
        using var drawing = new System.Windows.Forms.Timer { Interval = 15 };
        drawing.Tick += (_, _) => draw?.Invoke();
        try
        {
            drawing.Start();
            var p = on.PointToScreen(at);
            var chosen = TrackPopupMenuEx(menu, RightButton | ReturnChoice | (above ? BottomAt : 0), p.X, p.Y, on.Handle, IntPtr.Zero);
            return chosen > 0 && chosen <= actions.Count ? actions[chosen - 1] : null;
        }
        finally { DestroyMenu(menu); } // and all below it
    }

    private static IntPtr Make(IReadOnlyList<MenuEntry> entries, List<Action> actions)
    {
        var menu = CreatePopupMenu();
        foreach (var e in entries)
        {
            var text = e.Text.Replace("&", "&&"); // a view may be called "Walls & Floors"
            if (e.Text.Length == 0) AppendMenuW(menu, Separator, 0, null);
            else if (e.Below is { Count: > 0 } below) AppendMenuW(menu, HasBelow, Make(below, actions), text);
            else if (e.Press is { } press)
            {
                actions.Add(press);
                AppendMenuW(menu, e.Ticked ? Ticked : 0, actions.Count, text);
            }
            else AppendMenuW(menu, Disabled, 0, text);
        }
        return menu;
    }

    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr menu, uint flags, nint id, string? text);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr leaveOut);
}

using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Konstrui.Revit.Window;

/// <summary>
/// Revit 2025 gives a pane docked below or above its views no height, whatever minimum it is asked for: only a line shows. Its
/// panes stand in AvalonDock, whose groups have a height that anyone may set, as a user does with the divider. So a pane that
/// has none is given some, once: from then on it is as the user leaves it.
/// </summary>
internal static class PaneRoom
{
    /// <param name="pane">What is in the pane.</param>
    /// <param name="revit">Revit's main window.</param>
    public static void Give(FrameworkElement pane, nint revit, double height)
    {
        if (PresentationSource.FromVisual(pane) is not HwndSource { Handle: var inner } || HwndSource.FromHwnd(revit)?.RootVisual is not { } root) return;
        // Between Revit's window and the pane there are windows of its older kind: the pane's place is the one that holds them.
        var around = new HashSet<nint>();
        for (var h = inner; h != 0 && around.Count < 20; h = GetParent(h)) around.Add(h);
        DependencyObject? at = HostOf(root, around);
        while (at != null && at.GetType().Name != "LayoutAnchorablePaneGroupControl") at = VisualTreeHelper.GetParent(at);
        if (at is not FrameworkElement { ActualHeight: < 60 } group) return; // beside the views, floating, or given room by the user
        dynamic model = ((dynamic)group).Model;
        if (((object)model.Parent).GetType().Name == "LayoutPanel" && model.Parent.Orientation.ToString() == "Vertical") model.DockHeight = new GridLength(height);
    }

    private static HwndHost? HostOf(DependencyObject e, HashSet<nint> around)
    {
        if (e is HwndHost h && around.Contains(h.Handle)) return h;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(e); i++)
            if (HostOf(VisualTreeHelper.GetChild(e, i), around) is { } found) return found;
        return null;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint GetParent(nint window);
}

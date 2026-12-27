using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// Konstrui's 3D window as a tab beside Revit's own views. Revit has no official way to do this
/// (its dockable panes cannot join the view tabs), but the tabs are ordinary AvalonDock documents,
/// so a document of our own fits among them. Everything goes through AvalonDock's public members,
/// found at run time because the version differs between Revit releases. When anything is not as
/// expected, <see cref="TryOpen"/> says so and the caller opens a separate window instead.
/// Runs on Revit's thread.
/// </summary>
internal sealed class ViewTab
{
    private readonly dynamic _document;
    private readonly dynamic _manager;
    private readonly Grid _inside = new();
    private readonly ViewerLook _look;
    private readonly string _fileName;
    private ViewerFrame? _frame;
    private bool _removed;
    private readonly DispatcherTimer _watch; // looks, twice a second, whether the tab is still among the views
    private bool _looking;    // a look at the arrangement is already on its way
    private Asked _asked;
    private int _putBack;     // times put back lately, so as not to fight whatever keeps taking it out
    private long _putBackAt;

    private enum Asked { Nothing, Tile, Tab }

    private ViewTab(object document, object manager, ViewerLook look, string fileName)
    {
        _fileName = fileName;
        _document = document;
        _manager = manager;
        _look = look;
        _watch = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _watch.Tick += (_, _) => Guard.Run("view arrangement", () =>
        {
            if (_removed) return;
            if (!Placed()) Arrange();
            // Revit names the window of a floating view for Windows too (Alt+Tab, screen readers).
            if ((bool)_document.IsFloating && System.Windows.Window.GetWindow(_inside) is { } w && w.Title != (string)_document.ToolTip) w.Title = (string)_document.ToolTip;
        });
    }

    /// <summary>Raised once when the tab has gone: closed by the user or removed by <see cref="Remove"/>.</summary>
    public event Action? Closed;

    public static ViewTab? TryOpen(IntPtr revitWindow, ViewerHost host, ViewerLook look, string title, string fileName, out string why)
    {
        why = "";
        try
        {
            if (HwndSource.FromHwnd(revitWindow)?.RootVisual is not DependencyObject root) { why = "Revit's main window was not found."; return null; }
            var manager = FindManager(root, 0);
            if (manager == null) { why = "Revit's view tabs were not found."; return null; }
            object? pane = FindPane(((dynamic)manager).Layout);
            if (pane == null) { why = "No view is open."; return null; }

            var type = manager.GetType().Assembly.GetType("Xceed.Wpf.AvalonDock.Layout.LayoutDocument");
            if (type == null) { why = "This Revit's tabs are of a kind Konstrui does not know."; return null; }
            dynamic doc = Activator.CreateInstance(type)!;
            var tab = new ViewTab(doc, manager, look, fileName);
            tab.Fill(host, revitWindow); // makes the inside first: if Windows refuses, no tab has appeared yet
            tab.SetTitle(title);
            doc.IconSource = Icon();
            doc.Content = tab._inside;
            doc.Closed += new EventHandler((_, _) => Guard.Run("tab closed", tab.OnGone));
            ((dynamic)pane).Children.Add(doc);
            doc.IsSelected = true;
            doc.IsActive = true; // as a click on it would: Revit's tab strip marks the active one, not the selected one
            tab._watch.Start();
            DockingNet.Hold();
            return tab;
        }
        catch (Exception ex)
        {
            ViewerLog.Write("no tab: " + ex);
            why = "Revit's view tabs could not be used: " + ex.Message;
            return null;
        }
    }

    /// <summary>Puts a fresh space for the window in the tab, with a line of text behind it until the window appears.</summary>
    public void Fill(ViewerHost host, IntPtr revitWindow)
    {
        LetGo();
        _frame = new ViewerFrame(host, revitWindow);
        _inside.Children.Clear();
        _inside.Children.Add(StoppedPage.Make(_look, "", "Starting Konstrui's 3D window…"));
        _inside.Children.Add(_frame);
    }

    /// <summary>After a crash: says so where the window was.</summary>
    public void ShowStopped(string text, Action again, Action close)
    {
        LetGo();
        _inside.Children.Clear();
        _inside.Children.Add(StoppedPage.Make(_look, "The 3D window stopped working", text, ("Open again", again), ("Close", close)));
    }

    public void Select()
    {
        if (_removed) return;
        try
        {
            _putBack = 0;
            if (!Placed()) Arrange();
            _document.IsSelected = true;
            _document.IsActive = true;
        }
        catch (Exception ex) { ViewerLog.Write("showing the tab: " + ex.Message); }
    }

    /// <summary>Goes to the view after this one, or before it, across all tiles; after the last comes the first.</summary>
    public void GoToNext(bool back)
    {
        if (_removed) return;
        try
        {
            var panes = new List<object>();
            Collect(_manager.Layout.RootPanel, panes);
            var views = new List<object>();
            foreach (dynamic pane in panes)
                foreach (var d in pane.Children) views.Add((object)d);
            var mine = views.IndexOf((object)_document); // -1 when floating
            if (views.Count == 0 || views.Count == 1 && mine == 0) return;
            dynamic next = views[mine < 0 ? 0 : (mine + (back ? views.Count - 1 : 1)) % views.Count];
            next.IsSelected = true;
            next.IsActive = true;
        }
        catch (Exception ex) { ViewerLog.Write("going to the next tab: " + ex.Message); }
    }

    // ---------- Tile Views and Tab Views ----------

    /// <summary>
    /// Revit is about to tile its views, or bring them back to tabs. It arranges only its own, so once
    /// it is done this tab takes a tile of its own, or a place among the tabs.
    /// </summary>
    public void RevitArranges(bool tile)
    {
        _asked = tile ? Asked.Tile : Asked.Tab;
        ViewerLog.Write($"{(tile ? "Tile" : "Tab")} Views, before: {Describe()}");
        LookSoon();
    }

    /// <summary>
    /// Whether the tab is really in the arrangement on show. Looked for from the top: a group that was
    /// thrown out as a whole still leads, from below, to where it used to be.
    /// </summary>
    private bool Placed()
    {
        if (_document.IsFloating) return true;
        var panes = new List<object>();
        Collect(_manager.Layout.RootPanel, panes);
        return panes.Any(HasMine);
    }

    private bool HasMine(object pane)
    {
        foreach (var d in ((dynamic)pane).Children)
            if (ReferenceEquals((object)d, (object)_document)) return true;
        return false;
    }

    /// <summary>After whatever Revit is doing now, and after its new arrangement has been laid out.</summary>
    private void LookSoon()
    {
        if (_looking) return;
        _looking = true;
        _inside.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Guard.Run("view arrangement", () => { _looking = false; Arrange(); }));
    }

    private void Arrange()
    {
        if (_removed) return;
        var asked = _asked;
        _asked = Asked.Nothing;
        var inLayout = Placed();
        if (inLayout && (asked == Asked.Nothing || _document.IsFloating)) return;

        // Revit's own views, by the group of tabs they are in now.
        var panes = new List<object>();
        Collect(_manager.Layout.RootPanel, panes);
        var others = panes.Where(HasOthers).ToList();
        var mine = panes.FirstOrDefault(HasMine);
        var alone = mine != null && !HasOthers(mine);
        if (asked != Asked.Nothing) ViewerLog.Write($"  as Revit arranged them: {Describe()}");
        if (asked == Asked.Tile && alone || asked == Asked.Tab && mine != null && !alone || others.Count == 0 && mine != null) return;
        if (asked == Asked.Nothing)
        {
            // Taken out unasked, again and again within moments: something insists, so let it be.
            _putBack = Environment.TickCount64 - _putBackAt < 1500 ? _putBack + 1 : 0;
            _putBackAt = Environment.TickCount64;
            if (_putBack > 5) { ViewerLog.Write("the tab keeps being taken out: left out"); return; }
        }
        TabGuard.Acting();

        if (mine != null)
        {
            ((dynamic)mine).RemoveChild(_document);
            if (alone && ((dynamic)mine).Parent is { } above) ((dynamic)above).RemoveChild((dynamic)mine); // the tile it leaves empty
        }
        if (others.Count == 0)
        {
            if (panes.Count == 0) { ViewerLog.Write("no place for the tab"); return; }
            ((dynamic)panes[0]).Children.Add(_document);
        }
        else if (asked == Asked.Tile || asked == Asked.Nothing && others.Count > 1) TakeTile(others);
        else ((dynamic)others[0]).Children.Add(_document);
        _document.IsSelected = true;
        ViewerLog.Write($"  with Konstrui's: {Describe()}");
    }

    /// <summary>Halves the largest tile, across its longer side, and takes one half.</summary>
    private void TakeTile(List<object> panes)
    {
        dynamic big = panes.MaxBy(p => (double)((dynamic)p).ActualWidth * (double)((dynamic)p).ActualHeight)!;
        dynamic group = big.Parent;
        var side = (double)big.ActualWidth >= (double)big.ActualHeight ? Orientation.Horizontal : Orientation.Vertical;
        dynamic pane = Activator.CreateInstance((Type)big.GetType(), (object)_document)!;
        if ((int)group.ChildrenCount == 1 || (Orientation)group.Orientation == side)
        {
            group.Orientation = side;
            pane.DockWidth = big.DockWidth;
            pane.DockHeight = big.DockHeight;
            group.InsertChildAt((int)group.IndexOfChild(big) + 1, pane);
            return;
        }
        dynamic split = Activator.CreateInstance((Type)group.GetType())!;
        split.Orientation = side;
        split.DockWidth = big.DockWidth;
        split.DockHeight = big.DockHeight;
        group.ReplaceChild(big, split);
        big.DockWidth = big.DockHeight = new GridLength(1, GridUnitType.Star);
        split.Children.Add(big);
        split.Children.Add(pane);
    }

    private bool HasOthers(object pane)
    {
        foreach (var d in ((dynamic)pane).Children)
            if (!ReferenceEquals((object)d, (object)_document)) return true;
        return false;
    }

    /// <summary>The arrangement in a line, for the log: [tabs together], a | b side by side, a / b one above the other.</summary>
    private string Describe()
    {
        try
        {
            string Of(dynamic e)
            {
                string kind = e.GetType().Name;
                var parts = new List<string>();
                if (kind == "LayoutDocumentPane")
                {
                    foreach (var d in e.Children) parts.Add(ReferenceEquals((object)d, (object)_document) ? "KONSTRUI" : (string)d.Title);
                    return $"[{string.Join(", ", parts)}]";
                }
                if (kind is not ("LayoutPanel" or "LayoutDocumentPaneGroup")) return "";
                foreach (var c in e.Children) if (Of(c) is string { Length: > 0 } p) parts.Add(p);
                var s = string.Join((Orientation)e.Orientation == Orientation.Horizontal ? " | " : " / ", parts);
                return parts.Count > 1 ? $"({s})" : s;
            }
            return Of(_manager.Layout.RootPanel) + (_document.IsFloating ? ", Konstrui's floating" : Placed() ? "" : ", Konstrui's left out");
        }
        catch (Exception ex) { return "unknown: " + ex.Message; }
    }

    /// <summary>Named as Revit names its own: a space, which keeps the text off the icon, and with the file in the tip, which is also the title of the window when floating.</summary>
    public void SetTitle(string title)
    {
        try
        {
            if (_removed) return;
            _document.Title = " " + title;
            _document.ToolTip = $"{_fileName} - {title}";
        }
        catch (Exception) { /* cosmetic */ }
    }

    /// <summary>Takes the tab away. The space inside it stays, unseen, until <see cref="LetGo"/>.</summary>
    public void Remove()
    {
        if (_removed) return;
        try { _document.Close(); }
        catch (Exception ex) { ViewerLog.Write("closing the tab: " + ex.Message); }
        OnGone();
    }

    /// <summary>Takes down the space the window sat in. Only when the window has left it or ended: otherwise Revit would wait for it.</summary>
    public void LetGo()
    {
        var f = _frame;
        _frame = null;
        if (f == null) return;
        _inside.Children.Remove(f);
        f.Dispose();
    }

    private void OnGone()
    {
        if (_removed) return;
        _removed = true;
        _watch.Stop();
        DockingNet.LetGoSoon();
        try { _document.Content = null; }
        catch (Exception) { /* it is gone */ }
        Closed?.Invoke();
    }

    private static DependencyObject? FindManager(DependencyObject o, int depth)
    {
        if (depth > 60) return null;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var c = VisualTreeHelper.GetChild(o, i);
            if (c.GetType().FullName == "Xceed.Wpf.AvalonDock.DockingManager") return c;
            if (FindManager(c, depth + 1) is { } found) return found;
        }
        return null;
    }

    /// <summary>The group of tabs the active view is in, else the first group that has any view.</summary>
    private static object? FindPane(dynamic layout)
    {
        var panes = new List<object>();
        Collect(layout.RootPanel, panes);
        return panes.FirstOrDefault(p => Any(p, active: true)) ?? panes.FirstOrDefault(p => Any(p, active: false));
    }

    private static void Collect(dynamic element, List<object> panes)
    {
        string name = element.GetType().Name;
        if (name == "LayoutDocumentPane") { panes.Add(element); return; }
        if (name is not ("LayoutPanel" or "LayoutDocumentPaneGroup")) return;
        foreach (var child in element.Children) Collect(child, panes);
    }

    private static bool Any(object pane, bool active)
    {
        foreach (var d in ((dynamic)pane).Children)
            if (!active || d.IsLastFocusedDocument || d.IsActive) return true;
        return false;
    }

    /// <summary>A small cube, drawn here so no picture file has to ship.</summary>
    private static ImageSource Icon()
    {
        static GeometryDrawing Face(string path, byte r, byte g, byte b) =>
            new(new SolidColorBrush(Color.FromRgb(r, g, b)), new Pen(new SolidColorBrush(Color.FromRgb(40, 60, 90)), 0.6), Geometry.Parse(path));
        var group = new DrawingGroup();
        group.Children.Add(Face("M8,1 L15,4.5 L8,8 L1,4.5 Z", 150, 190, 235));
        group.Children.Add(Face("M1,4.5 L8,8 L8,15.5 L1,12 Z", 70, 120, 185));
        group.Children.Add(Face("M15,4.5 L8,8 L8,15.5 L15,12 Z", 105, 155, 215));
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }
}

/// <summary>
/// AvalonDock can trip over its own bookkeeping when views are floated, tiled and closed in quick
/// succession, with or without Konstrui. Nobody catches that error, so it would end Revit. While
/// Konstrui has a tab, and for a moment after, it is caught here; the arrangement recovers by itself.
/// Only errors that start inside the docking library are touched.
/// </summary>
internal static class DockingNet
{
    private static int _tabs;

    public static void Hold()
    {
        if (_tabs++ == 0) Dispatcher.CurrentDispatcher.UnhandledException += Catch;
    }

    /// <summary>A little later: closing a tab has after-effects.</summary>
    public static void LetGoSoon()
    {
        var later = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        later.Tick += (_, _) =>
        {
            later.Stop();
            if (--_tabs == 0) Dispatcher.CurrentDispatcher.UnhandledException -= Catch;
        };
        later.Start();
    }

    private static void Catch(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (e.Handled || !StartsInDocking(e.Exception)) return;
        ViewerLog.Write("the docking library tripped, and Revit goes on: " + e.Exception);
        e.Handled = true;
    }

    private static bool StartsInDocking(Exception ex)
    {
        foreach (var f in new System.Diagnostics.StackTrace(ex).GetFrames())
        {
            var from = f.GetMethod()?.DeclaringType?.Assembly.GetName().Name ?? "";
            if (from.StartsWith("System") || from is "WindowsBase" or "PresentationCore" or "PresentationFramework" or "mscorlib") continue;
            return from == "Xceed.Wpf.AvalonDock";
        }
        return false;
    }
}

/// <summary>
/// The space inside the tab: a plain window of Revit's that the 3D window's program sits in. Every
/// message to that program is queued, so Revit never waits for it.
/// </summary>
internal sealed class ViewerFrame : HwndHost
{
    private readonly ViewerHost _host;
    private readonly IntPtr _box;

    public ViewerFrame(ViewerHost host, IntPtr revitWindow)
    {
        _host = host;
        // Made here, where failing is harmless, and not while Revit lays out its window, where it would not be.
        const int child = 0x40000000, clipChildren = 0x02000000, clipSiblings = 0x04000000;
        _box = CreateWindowExW(0, "Static", "", child | clipChildren | clipSiblings, 0, 0, 1, 1, revitWindow, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_box == IntPtr.Zero) throw new Win32Exception();
        // Stop drawing while another tab covers this one.
        IsVisibleChanged += (_, e) => Guard.Run("tab shown or hidden", () => _host.SetHidden(!(bool)e.NewValue));
    }

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        SetParent(_box, parent.Handle);
        Guard.Run("moving into the tab", () => _host.MoveInto(_box));
        return new HandleRef(this, _box);
    }

    protected override void OnWindowPositionChanged(Rect r)
    {
        base.OnWindowPositionChanged(r);
        Guard.Run("tab resized", () => _host.FillBox((int)Math.Round(r.Width), (int)Math.Round(r.Height))); // already in screen pixels
    }

    protected override void DestroyWindowCore(HandleRef hwnd) => DestroyWindow(_box);

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        // A tab that never came to show has not handed the window over to be destroyed above.
        if (IsWindow(_box)) DestroyWindow(_box);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")] private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
}

/// <summary>A page of text with buttons, in the look of Revit's views: shown while the window starts and after it stops.</summary>
internal static class StoppedPage
{
    public static FrameworkElement Make(ViewerLook look, string title, string text, params (string Label, Action Click)[] buttons)
    {
        var dark = 0.299 * look.R + 0.587 * look.G + 0.114 * look.B < 110;
        var ink = new SolidColorBrush(dark ? Color.FromRgb(230, 230, 230) : Color.FromRgb(50, 50, 50));
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 520 };
        if (title.Length > 0) stack.Children.Add(new TextBlock { Text = title, FontSize = 18, Foreground = ink, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 10) });
        stack.Children.Add(new TextBlock { Text = text, FontSize = 13, Foreground = ink, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
        if (buttons.Length > 0)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
            foreach (var (label, click) in buttons)
            {
                var b = new Button { Content = label, MinWidth = 96, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(6, 0, 6, 0) };
                b.Click += (_, _) => Guard.Run(label, click);
                row.Children.Add(b);
            }
            stack.Children.Add(row);
        }
        return new Border { Background = new SolidColorBrush(Color.FromRgb(look.R, look.G, look.B)), Child = stack };
    }

    /// <summary>The same for a separate window that stopped: a small window of Revit's, which waits for nobody.</summary>
    public static void ShowWindow(IntPtr revitWindow, ViewerLook look, string text, Action again, Action close)
    {
        var w = new System.Windows.Window { Title = "Konstrui 3D", Width = 560, Height = 240, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var pressed = false;
        w.Content = Make(look, "The 3D window stopped working", text, ("Open again", () => { pressed = true; w.Close(); again(); }), ("Close", w.Close));
        w.Closed += (_, _) => { if (!pressed) Guard.Run("closing", close); };
        _ = new WindowInteropHelper(w) { Owner = revitWindow };
        w.Show();
    }
}

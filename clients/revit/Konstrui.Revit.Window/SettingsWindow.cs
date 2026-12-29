using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// Analysis Settings: every setting that Konstrui follows, on four pages, with what it is for. Nothing is here that does nothing yet.
/// Knows nothing of Revit's own types: it is given settings, and gives them back.
/// </summary>
internal sealed class SettingsWindow : System.Windows.Window
{
    /// <param name="Choices">What to choose from; for a number, null.</param>
    /// <param name="Take">The settings with this value, or null when it makes no sense.</param>
    private sealed record Field(string Page, string Name, string Unit, string Note, string[]? Choices, Func<AnalysisSettings, string> Of, Func<AnalysisSettings, string, AnalysisSettings?> Take);

    private const string Yes = "True", No = "False";

    private static Field Number(string page, string name, string unit, string note, Func<AnalysisSettings, double> of, Func<AnalysisSettings, double, AnalysisSettings> with, bool whole = false) =>
        new(page, name, unit, note, null, s => Math.Round(of(s), 12).ToString(CultureInfo.CurrentCulture),
            (s, v) => double.TryParse(v, NumberStyles.Float, CultureInfo.CurrentCulture, out var n) && double.IsFinite(n) && (!whole || n == Math.Floor(n) && Math.Abs(n) < 1e6) && with(s, n) is { IsSound: true } t ? t : null);
    private static Field Choice(string page, string name, string note, Func<AnalysisSettings, bool> of, Func<AnalysisSettings, bool, AnalysisSettings> with, string yes, string no) =>
        new(page, name, "", note, new[] { yes, no }, s => of(s) ? yes : no, (s, v) => with(s, v == yes));
    private static Field Tick(string page, string name, string note, Func<AnalysisSettings, bool> of, Func<AnalysisSettings, bool, AnalysisSettings> with) => Choice(page, name, note, of, with, Yes, No);

    private static readonly Field[] Fields =
    {
        Number("General", "Joint merge tolerance", "mm", "Member ends closer than this count as one joint.", s => s.JoinWithin * 1000, (s, v) => s with { JoinWithin = v / 1000 }),
        Tick("General", "Rigid floor diaphragms", "Level floors keep their shape in plan and tie the columns together.", s => s.RigidFloors, (s, v) => s with { RigidFloors = v }),
        Number("General", "Concrete stiffness", "%", "Of the uncracked section, for cracking and creep. 100% is uncracked, 50% is usual for sway and drift.", s => s.ConcreteStiffness * 100, (s, v) => s with { ConcreteStiffness = v / 100 }),
        Choice("General", "Results after model change", "Running again by itself suits small models.", s => s.RunAfterChange, (s, v) => s with { RunAfterChange = v }, "Run again automatically", "Mark out of date"),

        Choice("Second-order effects", "Analysis theory", "Used for strength combinations. Load cases and serviceability are always first order.", s => s.SecondOrder, (s, v) => s with { SecondOrder = v }, "P-Delta", "First order (linear)"),
        Number("Second-order effects", "Initial sway imperfection, 1 /", "", "How far out of plumb the frame is taken to be. EN 1993-1-1, 5.3.2.", s => s.Imperfection, (s, v) => s with { Imperfection = v }),
        Number("Second-order effects", "Maximum iterations", "", "A stable frame needs only a few.", s => s.Iterations, (s, v) => s with { Iterations = (int)v }, whole: true),
        Number("Second-order effects", "Convergence tolerance", "", "The change between iterations that counts as settled.", s => s.Tolerance, (s, v) => s with { Tolerance = v }),

        Number("Dynamic analysis", "Number of modes", "", "How many natural modes are worked out.", s => s.Modes, (s, v) => s with { Modes = (int)v }, whole: true),
        Number("Dynamic analysis", "Live load in mass", "%", "The share of floor live load that moves with the frame. EN 1998-1, 3.2.4.", s => s.LiveInMass * 100, (s, v) => s with { LiveInMass = v / 100 }),

        Number("Design checks", "Live load deflection limit, L /", "", "UK National Annex, 2.23: 360 with brittle finishes, else 200. Cantilevers get half the number.", s => s.LiveDeflection, (s, v) => s with { LiveDeflection = v }),
        Number("Design checks", "Total deflection limit, L /", "", "Under dead and live load. 0 reports it without a check.", s => s.TotalDeflection, (s, v) => s with { TotalDeflection = v }),
        Number("Design checks", "Storey drift limit, h /", "", "UK National Annex, 2.24.", s => s.DriftLimit, (s, v) => s with { DriftLimit = v }),
        Tick("Design checks", "Lateral restraint from slabs", "Slabs hold the beams under them sideways.", s => s.SlabRestrains, (s, v) => s with { SlabRestrains = v }),
        Number("Design checks", "Warning level", "%", "Utilisation from here to 100% is shown in amber.", s => s.Warning * 100, (s, v) => s with { Warning = v / 100 }),
    };

    private readonly Dictionary<string, Control> _inputs = new();
    private readonly Dictionary<string, Panel> _pages = new();
    private readonly ListBox _which = new() { BorderThickness = new(0), Padding = new(0, 6, 0, 6), MinWidth = 170 };
    private readonly Button _ok = new() { Content = "OK", IsDefault = true, MinWidth = 84, Padding = new(10, 4, 10, 4), Margin = new(8, 0, 0, 0) };
    private readonly PaneLook _look;

    public SettingsWindow(AnalysisSettings now, bool dark, string engine = "Stabileo (built in)")
    {
        _look = PaneLook.Of(dark);
        (Title, FontFamily, FontSize) = ("Analysis Settings", new FontFamily("Segoe UI"), 13);
        (Width, Height, MinWidth, MinHeight) = (760, 440, 620, 360);
        (ShowInTaskbar, WindowStartupLocation) = (false, WindowStartupLocation.CenterOwner);
        _look.Dress(this);

        var body = new Grid();
        foreach (var page in Fields.GroupBy(f => f.Page))
        {
            var grid = new Grid { Margin = new(18, 14, 18, 8), ColumnDefinitions = { new() { Width = new(1.15, GridUnitType.Star) }, new() { Width = new(1, GridUnitType.Star) }, new() { Width = new(1.7, GridUnitType.Star) } } };
            void Put(UIElement e, int row, int column) { Grid.SetRow(e, row); Grid.SetColumn(e, column); grid.Children.Add(e); }
            TextBlock Label(string text, bool soft = false) => new() { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(soft ? 14 : 0, 6, 10, 6), Foreground = soft ? _look.Soft : _look.Ink, FontSize = soft ? 12 : 13 };
            var row = 0;
            if (page.Key == "General")
            {
                grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
                Put(Label("Solver"), row, 0);
                Put(Label(engine), row, 1);
                Put(Label("Other solvers come as plug-ins, for specialised work.", true), row++, 2);
            }
            foreach (var f in page)
            {
                grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
                Control input = f.Choices is [Yes, ..] ? new CheckBox { VerticalAlignment = VerticalAlignment.Center } : f.Choices is { } all ? new ComboBox { ItemsSource = all, VerticalAlignment = VerticalAlignment.Center }
                    : new TextBox { Width = 84, TextAlignment = TextAlignment.Right, Padding = new(3), VerticalAlignment = VerticalAlignment.Center };
                switch (input)
                {
                    case CheckBox c: c.Checked += (_, _) => Look(); c.Unchecked += (_, _) => Look(); break;
                    case ComboBox c: c.SelectionChanged += (_, _) => Look(); break;
                    case TextBox t: t.TextChanged += (_, _) => Look(); break;
                }
                System.Windows.Automation.AutomationProperties.SetName(input, f.Name);
                _inputs[f.Name] = input;
                Put(Label(f.Name), row, 0);
                Put(f.Unit.Length == 0 ? input : new StackPanel { Orientation = Orientation.Horizontal, Children = { input, new TextBlock { Text = f.Unit, Margin = new(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center } } }, row, 1);
                if (input is not ComboBox) input.HorizontalAlignment = HorizontalAlignment.Left;
                Put(Label(f.Note, true), row++, 2);
            }
            _pages[page.Key] = grid;
            body.Children.Add(grid);
            _which.Items.Add(new ListBoxItem { Content = page.Key, Padding = new(14, 7, 14, 7), Foreground = _look.Ink });
        }
        _which.Background = _look.Field;
        _which.SelectionChanged += (_, _) => { foreach (var (name, page) in _pages) page.Visibility = name == (string)((ListBoxItem)_which.SelectedItem).Content ? Visibility.Visible : Visibility.Collapsed; };
        _which.SelectedIndex = 0;

        var reset = new Button { Content = "Reset to defaults", Padding = new(10, 4, 10, 4) };
        reset.Click += (_, _) => Guard.Run("settings", Reset);
        _ok.Click += (_, _) => Guard.Run("settings", () => { if (Result != null) DialogResult = true; });
        var bottom = new DockPanel { Margin = new(14, 10, 14, 12), LastChildFill = false };
        DockPanel.SetDock(reset, Dock.Left);
        bottom.Children.Add(reset);
        foreach (var b in new[] { new Button { Content = "Cancel", IsCancel = true, MinWidth = 84, Padding = new(10, 4, 10, 4), Margin = new(8, 0, 0, 0) }, _ok }) { DockPanel.SetDock(b, Dock.Right); bottom.Children.Add(b); }
        var where = new TextBlock { Text = "Saved in this project. One step to undo.", Foreground = _look.Soft, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 0, 0) };
        DockPanel.SetDock(where, Dock.Left);
        bottom.Children.Add(where);

        var whole = new DockPanel();
        foreach (var (part, side) in new (UIElement, Dock)[] { (bottom, Dock.Bottom), (_which, Dock.Left) }) { DockPanel.SetDock(part, side); whole.Children.Add(part); }
        whole.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body });
        Content = whole;
        Fill(now);
    }

    /// <summary>The settings as they stand in the window, or null when one of them makes no sense.</summary>
    public AnalysisSettings? Result { get; private set; }

    /// <summary>Back to the values Konstrui uses when nothing is set. Nothing is saved until OK.</summary>
    public void Reset() => Fill(new());

    private void Fill(AnalysisSettings s)
    {
        foreach (var f in Fields) Set(f.Name, f.Of(s));
        Look();
    }

    private static string Text(Control c) => c switch { CheckBox b => b.IsChecked == true ? Yes : No, ComboBox b => b.SelectedItem as string ?? "", _ => ((TextBox)c).Text.Trim() };

    private void Look()
    {
        if (_inputs.Count < Fields.Length) return; // still being made
        AnalysisSettings? all = new();
        foreach (var f in Fields)
        {
            var input = _inputs[f.Name];
            var one = f.Take(new(), Text(input)); // by itself, so that each wrong one is marked
            if (input is TextBox t) (t.BorderBrush, t.ToolTip) = one == null ? (_look.Bad, "This value can't be used.") : (_look.Line, null);
            all = one == null || all == null ? null : f.Take(all, Text(input));
        }
        Result = all;
        _ok.IsEnabled = all != null;
    }

    // ---------- For tests ----------

    internal IEnumerable<string> Pages => _pages.Keys;
    internal string Value(string name) => Text(_inputs[name]);
    internal void Set(string name, string value)
    {
        switch (_inputs[name])
        {
            case CheckBox c: c.IsChecked = value == Yes; break;
            case ComboBox c: c.SelectedItem = value; break;
            case TextBox t: t.Text = value; break;
        }
    }
    internal void Turn(int page) => _which.SelectedIndex = page;
}

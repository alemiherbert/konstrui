using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>What of an analysis to show in a Revit view.</summary>
internal enum Shown { Use, Bending, Shear, Axial, SideBending, Movement }

/// <summary>
/// Konstrui's pane beside Revit's Properties: the answer, every member from the hardest worked, and what to show in
/// the view. Loads, combinations and supports are Revit's and are changed there; the pane opens Revit's own tools for
/// them. Only words and buttons: the work is done elsewhere, and this knows nothing of Revit's own types.
/// </summary>
internal sealed class AnalysisPane : UserControl
{
    /// <summary>The user wants something: "analyse", "stop", "keep", "clear", "explorer", "window", or "Loads", "LoadCombinations" and "BoundaryConditions" for Revit's own tools.</summary>
    public event Action<string>? Asked;
    /// <summary>Show this under these forces (their place in the report).</summary>
    public event Action<Shown, int>? ShowAsked;
    /// <summary>A member was picked in the list, by its place in the frame.</summary>
    public event Action<int>? Picked;
    /// <summary>Draw the loads the file lacks, of these sizes.</summary>
    public event Action<double[]>? LoadsAsked;

    private static readonly (string Name, double Usual)[] Amounts =
    {
        ("Finishes and services, kN/m\u00B2", 0.9), ("Live load on floors, kN/m\u00B2", 3.3), ("Live load on the roof, kN/m\u00B2", 1.5), ("Walls along floor edges, kN/m", 3.6), ("Wind, kN/m\u00B2", 1.2),
    };

    private readonly TextBlock _verdict = Words(15, true), _under = Words(12), _check = Words(12), _facts = Words(12), _notes = Words(11.5), _problems = Words(12), _lacks = Words(12), _said = Words(12);
    private readonly Button _analyse, _keep, _add;
    private readonly WrapPanel _show = new() { Margin = new(0, 2, 0, 0) };
    private readonly ComboBox _load = new() { Margin = new(6, 0, 0, 0), MinWidth = 90, VerticalAlignment = VerticalAlignment.Center };
    private readonly ListBox _list = new() { BorderThickness = new(0, 1, 0, 1), HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 90 };
    private readonly StackPanel _missing = new() { Margin = new(0, 4, 0, 6) }, _showing = new() { Margin = new(0, 6, 0, 0) };
    private readonly TextBox[] _amounts = Amounts.Select(a => new TextBox { Text = a.Usual.ToString("0.0", CultureInfo.CurrentCulture), Width = 44, TextAlignment = TextAlignment.Right }).ToArray();
    private readonly Border _card = new() { BorderThickness = new(0, 0, 0, 1), Padding = new(10, 7, 10, 8) };
    private readonly Dictionary<Shown, ToggleButton> _what = new();
    private readonly ToggleButton _numbers;
    private readonly List<Hyperlink> _links = new();
    private readonly Expander _more;
    private AnalysisState? _state;
    private FrameReport? _listed;
    private Shown? _shown;
    private bool _telling; // changing the controls ourselves: nobody asked for anything
    private Brush _ink = Brushes.Black, _soft = Brushes.Gray, _good = Brushes.Green, _warn = Brushes.DarkOrange, _bad = Brushes.Red;

    /// <summary>A member as the list shows it.</summary>
    public sealed record Row(int Member, string Name, string Section, double Bar, string Use, Brush Colour, Brush Ink);

    public AnalysisPane()
    {
        FontFamily = new FontFamily("Segoe UI");
        Button Small(string text, string tip, Action click)
        {
            var b = new Button { Content = text, ToolTip = tip, Padding = new(10, 3, 10, 3), Margin = new(0, 0, 6, 0), MinHeight = 24 };
            b.Click += (_, _) => Guard.Run(text, click);
            return b;
        }
        _analyse = Small("Analyse", "Reads the frame, its loads and combinations from Revit, and checks every steel member.", () => Asked?.Invoke(_state?.Stage == Stage.Working ? "stop" : "analyse"));
        _keep = Small("Keep results", "Writes these results into the file, for Results Explorer, schedules, tags and view filters. One step to undo.", () => Asked?.Invoke("keep"));
        _add = Small("Add to Revit", "Draws these as Revit's own loads and combinations. One step to undo.", () => LoadsAsked?.Invoke(_amounts.Select((a, i) => double.TryParse(a.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) && v is >= 0 and <= 1000 ? v : Amounts[i].Usual).ToArray()));

        foreach (var (what, name, tip) in new[]
        {
            (Shown.Use, "Use", "How much of its strength each member uses, in per cent."), (Shown.Bending, "Bending", "Bending moments, on the side they pull."), (Shown.Shear, "Shear", "Shear forces."),
            (Shown.Axial, "Axial", "Forces along members: tension red, compression blue."), (Shown.SideBending, "Side bending", "Bending moments sideways."), (Shown.Movement, "Sag", "How far everything moves down."),
        })
        {
            var b = new ToggleButton { Content = name, ToolTip = tip, Padding = new(8, 2, 8, 2), Margin = new(0, 0, 4, 4), MinHeight = 22 };
            b.Click += (_, _) => Guard.Run(name, () => { _shown = b.IsChecked == true ? what : null; Press(); if (_shown == null) Asked?.Invoke("clear"); else ShowAsked?.Invoke(what, Math.Max(_load.SelectedIndex, 0)); });
            _what[what] = b;
            _show.Children.Add(b);
        }
        _numbers = new ToggleButton { Content = "Numbers", ToolTip = "Writes the largest value at each member. That is a lot of small text in a big building, and slow to draw. Results Explorer follows this at the next Keep results.", Padding = new(8, 2, 8, 2), Margin = new(8, 0, 4, 4), MinHeight = 22 };
        _numbers.Click += (_, _) => Guard.Run("numbers", () => { if (_shown is { } s) ShowAsked?.Invoke(s, Math.Max(_load.SelectedIndex, 0)); });
        _show.Children.Add(_numbers);
        _load.SelectionChanged += (_, _) => Guard.Run("load to show", () => { if (!_telling && _shown is { } s && _load.SelectedIndex >= 0) ShowAsked?.Invoke(s, _load.SelectedIndex); });

        var top = new StackPanel { Margin = new(10, 8, 10, 8) };
        top.Children.Add(_verdict);
        top.Children.Add(_under);
        top.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 6, 0, 2), Children = { _analyse, _keep } });
        top.Children.Add(_said);
        top.Children.Add(_problems);
        _missing.Children.Add(_lacks);
        var sizes = new Grid { ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
        for (var i = 0; i < Amounts.Length; i++)
        {
            sizes.RowDefinitions.Add(new());
            var name = new TextBlock { Text = Amounts[i].Name, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 2, 6, 2) };
            Grid.SetRow(name, i);
            Grid.SetRow(_amounts[i], i);
            Grid.SetColumn(_amounts[i], 1);
            _amounts[i].Margin = new(0, 1, 0, 1);
            sizes.Children.Add(name);
            sizes.Children.Add(_amounts[i]);
        }
        _missing.Children.Add(sizes);
        _missing.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 4, 0, 0), Children = { _add } });
        top.Children.Add(_missing);
        _showing.Children.Add(new DockPanel { Margin = new(0, 0, 0, 4), Children = { new TextBlock { Text = "Show in the view, under", VerticalAlignment = VerticalAlignment.Center }, _load } });
        _showing.Children.Add(_show);
        top.Children.Add(_showing);

        _list.ItemTemplate = (DataTemplate)XamlReader.Parse("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><Grid Margin="4,3,6,3">
              <Grid.ColumnDefinitions><ColumnDefinition Width="5*"/><ColumnDefinition Width="6*"/><ColumnDefinition Width="4*"/><ColumnDefinition Width="42"/></Grid.ColumnDefinitions>
              <TextBlock Text="{Binding Name}" Foreground="{Binding Ink}" TextTrimming="CharacterEllipsis"/>
              <TextBlock Grid.Column="1" Text="{Binding Section}" Foreground="{Binding Ink}" Opacity="0.75" TextTrimming="CharacterEllipsis" Margin="4,0,4,0"/>
              <Grid Grid.Column="2" Height="7" VerticalAlignment="Center"><Border Background="#33808080" CornerRadius="3"/>
                <Border Background="{Binding Colour}" CornerRadius="3" HorizontalAlignment="Stretch" RenderTransformOrigin="0,0.5"><Border.RenderTransform><ScaleTransform ScaleX="{Binding Bar}"/></Border.RenderTransform></Border></Grid>
              <TextBlock Grid.Column="3" Text="{Binding Use}" Foreground="{Binding Colour}" FontWeight="SemiBold" TextAlignment="Right"/>
            </Grid></DataTemplate>
            """);
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.SelectionChanged += (_, _) => Guard.Run("member picked", () => { if (_list.SelectedItem is Row r) { Card(r.Member); if (!_telling) Picked?.Invoke(r.Member); } });

        var about = new StackPanel { Margin = new(10, 4, 10, 8) };
        about.Children.Add(_facts);
        about.Children.Add(_notes);
        var links = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(10, 6, 10, 6) };
        links.Inlines.Add(new Run("In Revit: "));
        foreach (var (name, ask) in new[] { ("Loads", "Loads"), ("Combinations", "LoadCombinations"), ("Supports", "BoundaryConditions"), ("Results Explorer", "explorer") })
        {
            var link = new Hyperlink(new Run(name));
            link.Click += (_, _) => Guard.Run(name, () => Asked?.Invoke(ask));
            _links.Add(link);
            links.Inlines.Add(link);
            links.Inlines.Add(new Run("   "));
        }
        _card.Child = _check;
        _more = new Expander { Header = "About this check", Margin = new(6, 4, 6, 0), Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 220, Content = about } };
        // The list takes the room that is left.
        var all = new DockPanel { LastChildFill = true };
        foreach (var (part, side) in new (UIElement, Dock)[] { (top, Dock.Top), (links, Dock.Bottom), (_more, Dock.Bottom), (_card, Dock.Bottom) }) { DockPanel.SetDock(part, side); all.Children.Add(part); }
        all.Children.Add(_list);
        Content = all;
        Dress(false);
        Tell();
    }

    private static TextBlock Words(double size, bool strong = false) => new() { FontSize = size, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 3) };

    /// <summary>Revit's light or dark look.</summary>
    public void Dress(bool dark)
    {
        static SolidColorBrush Of(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
        (_ink, _soft) = dark ? (Of(235, 235, 235), Of(185, 190, 200)) : (Of(30, 30, 30), Of(100, 100, 100));
        (_good, _warn, _bad) = dark ? (Of(105, 205, 140), Of(245, 190, 80), Of(255, 125, 110)) : (Of(38, 128, 76), Of(176, 108, 0), Of(200, 42, 30));
        Background = dark ? Of(59, 68, 83) : Of(245, 245, 245);
        Foreground = _ink;
        _list.Background = _card.Background = dark ? Of(48, 55, 68) : Brushes.White;
        _list.Foreground = _card.BorderBrush = _list.BorderBrush = dark ? Of(90, 100, 118) : Of(215, 215, 215);
        TextElement.SetForeground(this, _ink);
        _more.Foreground = _ink;
        foreach (var l in _links) l.Foreground = dark ? Of(140, 190, 255) : Of(0, 90, 170);
        _listed = null;
        if (_verdict.Text.Length > 0) Tell();
    }

    /// <summary>The file in front changed: show what is held about it (null when no file is open).</summary>
    public void Follow(AnalysisState? state)
    {
        if (_state != null) _state.Changed -= Tell;
        _state = state;
        if (_state != null) _state.Changed += Tell;
        _listed = null;
        Tell();
    }

    /// <summary>Picks a member that was selected in Revit; -1 for none.</summary>
    public void Pick(int member)
    {
        _telling = true;
        try
        {
            _list.SelectedItem = (_list.ItemsSource as IEnumerable<Row>)?.FirstOrDefault(r => r.Member == member);
            if (_list.SelectedItem != null) _list.ScrollIntoView(_list.SelectedItem);
        }
        finally { _telling = false; }
    }

    /// <summary>Whether drawings have their values written on them. Off until asked for.</summary>
    public bool Numbers => _numbers.IsChecked == true;

    /// <summary>What is on show in the view, when it changed otherwise than by the buttons here.</summary>
    public void Showing(Shown? what)
    {
        _shown = what;
        Press();
    }

    internal string Message => _said.Text;

    /// <summary>Tells the user something, until the next thing happens.</summary>
    public void Say(string message, bool wrong)
    {
        (_said.Text, _said.Foreground, _said.Visibility) = (message, wrong ? _bad : _soft, message.Length > 0 ? Visibility.Visible : Visibility.Collapsed);
    }

    private void Press() { foreach (var (what, b) in _what) b.IsChecked = what == _shown; }

    private void Tell()
    {
        var (stage, report) = (_state?.Stage ?? Stage.Nothing, _state?.Report);
        Say("", false);
        void See(UIElement e, bool on) => e.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        var there = report != null && stage is Stage.Done or Stage.OutOfDate or Stage.Working && report != null;
        (_verdict.Text, _verdict.Foreground) = stage switch
        {
            Stage.Nothing => (_state == null ? "Open a Revit model to analyse." : "Press Analyse to check the steel frame.", _ink),
            Stage.Working when report == null => ("Analysing\u2026", _ink),
            Stage.Problem => (_state!.Words, _bad),
            _ => (report!.Headline, stage == Stage.OutOfDate ? _soft : report.State switch { ReportState.Passes => _good, ReportState.Fails => _bad, _ => _warn }),
        };
        (_under.Text, _under.Foreground) = stage switch
        {
            Stage.Working => (_state!.Words, _soft),
            Stage.Done => ($"Up to date. Worked out by Stabileo in {report!.Seconds.ToString("0.0", CultureInfo.CurrentCulture)} s.", _soft),
            Stage.OutOfDate => ("Out of date: the frame has changed since. Analyse again.", _bad),
            _ => ("", _soft),
        };
        _analyse.Content = stage switch { Stage.Working => "Stop", Stage.Nothing or Stage.Problem => "Analyse", _ => "Analyse again" };
        _analyse.IsEnabled = _state != null;
        _keep.IsEnabled = stage == Stage.Done;
        // Old results stay to be read, but do not look like new ones.
        _list.Opacity = _card.Opacity = stage == Stage.OutOfDate ? 0.45 : 1;
        See(_under, _under.Text.Length > 0);
        See(_keep, report != null);
        See(_showing, there);
        _showing.IsEnabled = stage == Stage.Done;
        See(_list, there);
        See(_card, there);
        _problems.Text = there ? string.Join("\n", report!.Problems.Select(p => "\u26A0 " + p)) : "";
        _problems.Foreground = _warn;
        See(_problems, _problems.Text.Length > 0);
        See(_missing, there && stage == Stage.Done && report!.Lacks.Count > 0);
        if (_listed == report) return;
        _listed = report;
        _telling = true;
        try
        {
            if (report == null || _state?.Frame is not { } frame) { _list.ItemsSource = null; _check.Text = _facts.Text = _notes.Text = ""; return; }
            var l = report.Lacks;
            _lacks.Text = l.Count == 0 ? "" : $"This file has no {(l.Count > 1 ? string.Join(", ", l.SkipLast(1)) + " or " : "")}{l[^1]}. Konstrui can draw the usual ones as Revit's own:";
            var was = _load.SelectedItem as string;
            _load.ItemsSource = report.Forces.Select(f => f.Name + (f.WithOwnWeight && f.Element != 0 ? " with own weight" : "")).ToArray();
            _load.SelectedItem = was;
            if (_load.SelectedIndex < 0) _load.SelectedIndex = 0;
            _facts.Text = string.Join("\n", report.Facts.Prepend(report.Acts));
            _notes.Text = string.Join("\n", report.Notes);
            _list.ItemsSource = Enumerable.Range(0, frame.Members.Count).OrderByDescending(i => report.Members[i].Checked ? report.Members[i].Use : -1).ThenBy(i => frame.Members[i].Name, StringComparer.Ordinal).Select(i =>
            {
                var m = report.Members[i];
                return new Row(i, frame.Members[i].Name, frame.Sections[frame.Members[i].Section].Name, m.Checked ? Math.Clamp(m.Use, 0, 1) : 0, m.Checked ? Percent(m.Use) : "\u2013", !m.Checked ? _soft : m.Use > 1 ? _bad : m.Use >= 0.9 ? _warn : _good, _ink);
            }).ToArray();
            _check.Text = "Pick a member to see its check. It is selected in Revit as well.";
        }
        finally { _telling = false; }
    }

    private void Card(int member)
    {
        if (_state is not { Report: { } report, Frame: { } frame }) return;
        var m = report.Members[member];
        _check.Inlines.Clear();
        _check.Inlines.Add(new Bold(new Run(frame.Members[member].Name)));
        _check.Inlines.Add(new Run(m.Checked ? $"  {Percent(m.Use)} in {m.Check}.\n{(m.Forces.Length > 0 ? char.ToUpper(m.Forces[0], CultureInfo.CurrentCulture) + m.Forces[1..] + ". " : "")}{(m.Combination.Length > 0 ? $"Under {m.Combination}." : "")}" : $"  Not checked: {m.NotChecked}."));
    }

    /// <summary>Just over the limit reads as over it.</summary>
    private static string Percent(double use) => $"{(use > 1 ? Math.Max(101, Math.Round(use * 100)) : Math.Min(100, Math.Round(use * 100))).ToString("0", CultureInfo.CurrentCulture)}%";

    // ---------- For tests ----------

    internal IReadOnlyList<Row> Rows => (_list.ItemsSource as IReadOnlyList<Row>) ?? Array.Empty<Row>();
    internal (string Verdict, string Under, string Check, string Button) Said => (_verdict.Text, _under.Text, string.Concat(_check.Inlines.Select(i => i is Bold b ? ((Run)b.Inlines.FirstInline).Text : i is Run r ? r.Text : "")), (string)_analyse.Content);
    internal bool CanKeep => _keep is { IsEnabled: true, Visibility: Visibility.Visible };
    internal bool OffersLoads => _missing.Visibility == Visibility.Visible;
    internal void Click(string name)
    {
        var b = new ButtonBase[] { _analyse, _keep, _add }.Concat(_what.Values).Append(_numbers).First(b => (string)b.Content == name);
        if (b is ToggleButton t) t.IsChecked = !t.IsChecked;
        b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }
    internal void Choose(int row) => _list.SelectedIndex = row;
    internal void Under(int load) => _load.SelectedIndex = load;
}

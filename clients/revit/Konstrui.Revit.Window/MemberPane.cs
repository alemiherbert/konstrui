using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>A section of the file that a member could have, and what it would do for it by the forces it has now.</summary>
/// <param name="Type">Revit's type, or a number below zero for a size that is not loaded yet.</param>
/// <param name="Use">The part used of its hardest check, or null when it can't be checked.</param>
internal sealed record SectionChoice(long Type, string Name, double KgPerM, double? Use, string Check)
{
    public string Utilised => Use is { } u ? AnalysisPane.Percent(u) : "\u2013";
    public string Weight => $"{KgPerM.ToString("0.#", CultureInfo.CurrentCulture)} kg/m";
}

/// <summary>
/// Member Detail: one member's bending, shear and axial force along its length, every check with its clause, and other
/// sections to try and apply. Only words, lines and buttons: it knows nothing of Revit's own types.
/// </summary>
internal sealed class MemberPane : UserControl
{
    /// <summary>The sections this member could have are wanted.</summary>
    public event Action<int>? SectionsAsked;
    /// <summary>Give the member this type, or it and all like it.</summary>
    public event Action<int, long, bool>? ApplyAsked;

    private static readonly Shown[] Drawn = { Shown.Bending, Shown.Shear, Shown.Axial };
    private readonly TextBlock _title = PaneLook.Words(13), _trial = PaneLook.Words(12), _tableHeading = PaneLook.Words(12, true);
    private readonly ComboBox _sections = new() { MinWidth = 150, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Every size of the families in this project, with the utilisation it would give by the forces of the last analysis. A size that is not loaded yet is loaded when you apply it." };
    private readonly Button _one = new() { Content = "Apply to Model" }, _all = new() { Content = "Apply to All" };
    private readonly ForceChart[] _charts = Drawn.Select(w => new ForceChart(w)).ToArray();
    private readonly Grid _table = new() { ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto } } };
    private readonly WrapPanel _head = new() { Margin = new(10, 6, 10, 2) };
    private readonly WrapPanel _choose = new();
    private readonly Grid _body = new() { Margin = new(6, 0, 6, 6) };
    private readonly ScrollViewer _around = new() { VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly List<(string, string, string, string)> _rows = new();
    private PaneLook _look = PaneLook.Light;
    private AnalysisState? _state;
    private FrameReport? _of;
    private int _member = -1, _under;
    private long _now;
    private bool _telling;

    public MemberPane()
    {
        FontFamily = new FontFamily("Segoe UI");
        (MinWidth, MinHeight) = (240, 120);
        foreach (var (b, all) in new[] { (_one, false), (_all, true) })
        {
            (b.Padding, b.Margin, b.MinHeight) = (new(10, 2, 10, 2), new(6, 0, 0, 0), 24);
            b.Click += (_, _) => Guard.Run("apply section", () => { if (_member >= 0 && _sections.SelectedItem is SectionChoice c && CanApply) ApplyAsked?.Invoke(_member, c.Type, all); });
        }
        (_one.ToolTip, _all.ToolTip) = ("Changes the type of this member in Revit, and of its analytical member. One step to undo. Run the analysis again to confirm.", "The same for every member of this kind that has this section now.");
        _sections.ItemTemplateSelector = new Lines();
        System.Windows.Controls.TextSearch.SetTextPath(_sections, "Name");
        _sections.SelectionChanged += (_, _) => Guard.Run("section", () => { if (!_telling) Estimate(); });
        _choose.Children.Add(new TextBlock { Text = "Section", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 6, 0) });
        foreach (var e in new UIElement[] { _sections, _trial, _one, _all }) _choose.Children.Add(e);
        (_title.VerticalAlignment, _title.Margin) = (VerticalAlignment.Center, new(0, 0, 18, 3));
        (_trial.VerticalAlignment, _trial.Margin, _trial.TextWrapping) = (VerticalAlignment.Center, new(8, 0, 2, 0), TextWrapping.NoWrap);
        _head.Children.Add(_title);
        _head.Children.Add(_choose);

        foreach (var c in _charts)
        {
            c.Margin = new(4, 0, 8, 0);
            c.Pointed += at => { foreach (var o in _charts) o.Point(at); };
            _body.Children.Add(c);
        }
        var checks = new StackPanel { Margin = new(6, 0, 4, 0), Children = { _tableHeading, _table } };
        _body.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = checks });
        // Docked at the side it is narrow: one below the other.
        SizeChanged += (_, e) => Lay(e.NewSize.Width >= 760);
        Lay(true);

        var all2 = new DockPanel();
        DockPanel.SetDock(_head, Dock.Top);
        all2.Children.Add(_head);
        _around.Content = _body;
        all2.Children.Add(_around);
        Content = all2;
        Dress(false);
        Fill();
    }

    /// <summary>In the open list each section with its utilisation and weight; closed, its name.</summary>
    private sealed class Lines : DataTemplateSelector
    {
        private static DataTemplate Of(string inside) => (DataTemplate)XamlReader.Parse($"<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">{inside}</DataTemplate>");
        private readonly DataTemplate _name = Of("<TextBlock Text=\"{Binding Name}\"/>"),
            _whole = Of("<StackPanel Orientation=\"Horizontal\"><TextBlock Text=\"{Binding Name}\" Width=\"140\"/><TextBlock Text=\"{Binding Utilised}\" FontWeight=\"SemiBold\" Width=\"44\" TextAlignment=\"Right\"/><TextBlock Text=\"{Binding Weight}\" Opacity=\"0.7\" Width=\"80\" TextAlignment=\"Right\"/></StackPanel>");
        public override DataTemplate SelectTemplate(object item, DependencyObject container)
        {
            for (var e = container; e != null; e = VisualTreeHelper.GetParent(e)) if (e is ComboBoxItem) return _whole;
            return _name;
        }
    }

    /// <summary>Side by side, or one below the other.</summary>
    private void Lay(bool wide)
    {
        _around.VerticalScrollBarVisibility = wide ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto; // side by side they share the height there is
        _body.ColumnDefinitions.Clear();
        _body.RowDefinitions.Clear();
        for (var i = 0; i < _body.Children.Count; i++)
        {
            if (wide) _body.ColumnDefinitions.Add(new() { Width = new(i < _charts.Length ? 1 : 1.45, GridUnitType.Star) });
            else _body.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Grid.SetColumn(_body.Children[i], wide ? i : 0);
            Grid.SetRow(_body.Children[i], wide ? 0 : i);
        }
        foreach (var c in _charts) c.Height = wide ? double.NaN : 120;
    }

    /// <summary>Revit's light or dark look.</summary>
    public void Dress(bool dark)
    {
        _look = PaneLook.Of(dark);
        _look.Dress(this);
        foreach (var c in _charts) c.Dress(_look);
        Fill();
    }

    /// <summary>The file in front changed: show what is held about it (null when no file is open).</summary>
    public void Follow(AnalysisState? state)
    {
        if (_state == state) return;
        if (_state != null) _state.Changed -= Tell;
        _state = state;
        if (_state != null) _state.Changed += Tell;
        (_member, _of) = (-1, null);
        Tell();
    }

    /// <summary>Shows a member, by its place in the frame, under one of the report's loads.</summary>
    public void Show(int member, int under)
    {
        var other = member != _member;
        (_member, _under) = (member, under);
        if (other) Forget();
        Fill();
        if (other) Ask();
    }

    /// <summary>The same member under another load.</summary>
    public void Under(int load)
    {
        _under = load;
        Fill();
    }

    /// <summary>The sections a member could have, and the type it has. An answer about another member than the one on show is passed over.</summary>
    public void Offer(int member, long now, IReadOnlyList<SectionChoice> choices)
    {
        if (member != _member) return;
        _telling = true;
        try
        {
            _now = now;
            _sections.ItemsSource = choices;
            _sections.SelectedItem = choices.FirstOrDefault(c => c.Type == now);
        }
        finally { _telling = false; }
        Estimate();
    }

    private void Ask() { if (Whole(out _, out var report) && report.Members[_member].Checked) SectionsAsked?.Invoke(_member); }

    private void Forget()
    {
        _telling = true;
        try { _sections.ItemsSource = null; }
        finally { _telling = false; }
    }

    private bool Whole(out FrameInput frame, out FrameReport report)
    {
        (frame, report) = (_state?.Frame!, _state?.Report!);
        return frame != null && report != null && _member >= 0 && _member < report.Members.Count;
    }

    private void Tell()
    {
        if (_state?.Report is { } r && _of != r)
        {
            _of = r;
            // The one that was looked at, or to begin with the critical one.
            if (_member < 0 || _member >= r.Members.Count) (_member, _under) = (Enumerable.Range(0, r.Members.Count).Where(i => r.Members[i].Checked).DefaultIfEmpty(-1).MaxBy(i => i < 0 ? 0 : r.Members[i].Use), 0);
            _under = Math.Min(_under, Math.Max(0, r.Forces.Count - 1));
            Forget();
            Fill();
            Ask();
        }
        else { if (_state?.Report == null) _of = null; Fill(); }
    }

    private void Fill()
    {
        _rows.Clear();
        _table.Children.Clear();
        _table.RowDefinitions.Clear();
        _title.Inlines.Clear();
        var whole = Whole(out var frame, out var report);
        _choose.Visibility = _body.Visibility = whole ? Visibility.Visible : Visibility.Collapsed;
        if (!whole)
        {
            _title.Inlines.Add(new Run(_state?.Report == null ? "Run the analysis, then: Pick a member in the Konstrui pane or in the view." : "Pick a member in the Konstrui pane or in the view.") { Foreground = _look.Soft });
            return;
        }
        var (m, checks) = (frame.Members[_member], report.Members[_member]);
        _title.Inlines.Add(new Bold(new Run(m.Name)));
        _title.Inlines.Add(new Run($"  {m.Role switch { MemberRole.Column => "Column", MemberRole.Beam => "Beam", MemberRole.Brace => "Brace", MemberRole.Wall => "Wall", _ => "Member" }}, {(m.End - m.Start).Length.ToString("0.0#", CultureInfo.CurrentCulture)} m  ") { Foreground = _look.Soft });
        _title.Inlines.Add(checks.Checked ? new Run(AnalysisPane.Percent(checks.Use)) { Foreground = _look.For(checks.Use, Warning), FontWeight = FontWeights.SemiBold } : new Run($"Not checked: {checks.NotChecked}") { Foreground = _look.Soft });
        Opacity = _state!.Stage == Stage.OutOfDate ? 0.55 : 1;

        var under = report.Forces.Count > 0 ? report.Forces[Math.Min(_under, report.Forces.Count - 1)] : null;
        foreach (var c in _charts) c.Show(m, under?.Along[_member] ?? Array.Empty<float>());
        _tableHeading.Text = "Design checks, EN 1993-1-1, UK annex";
        foreach (var c in checks.Checks)
        {
            // What rounds to nothing, and a sum of parts that is no more than the largest of them, tell nothing new.
            if (c.Part < 0.005 || c.Unit.Length == 0 && checks.Checks.Any(o => o.Unit.Length > 0 && o.Part >= 0.98 * c.Part)) continue;
            var row = _table.RowDefinitions.Count;
            _table.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var sizes = c.Unit.Length > 0 ? $"{AnalysisPane.Size(c.Demand)} / {AnalysisPane.Size(c.Capacity)} {c.Unit}" : "";
            var part = c.Part.ToString("0.00", CultureInfo.CurrentCulture);
            _rows.Add((c.Name, sizes, part, c.Clause));
            foreach (var (text, column, ink) in new[] { (c.Name, 0, _look.Ink), (sizes, 1, _look.Soft), (part, 2, _look.For(c.Part, Warning)), (c.Clause, 3, _look.Soft) })
            {
                var t = new TextBlock { Text = text, Foreground = ink, FontSize = 12, FontWeight = column == 2 ? FontWeights.SemiBold : FontWeights.Normal, Margin = new(column == 0 ? 0 : 10, 2, 0, 2), TextWrapping = column == 0 ? TextWrapping.Wrap : TextWrapping.NoWrap, TextAlignment = column is 1 or 2 ? TextAlignment.Right : TextAlignment.Left, ToolTip = $"{c.Name}, {c.Combination}" };
                Grid.SetRow(t, row);
                Grid.SetColumn(t, column);
                _table.Children.Add(t);
            }
        }
        var same = frame.Members.Count(x => x.Section == m.Section && x.Role == m.Role);
        _all.Content = $"Apply to All {same}";
        Estimate();
    }

    private double Warning => _state?.Settings.Warning ?? 0.9;

    /// <summary>What the chosen section would do, by the forces the member has now.</summary>
    private void Estimate()
    {
        _trial.Inlines.Clear();
        var c = _sections.SelectedItem as SectionChoice;
        var other = c != null && c.Type != _now;
        if (c != null && other)
        {
            var had = (_sections.ItemsSource as IEnumerable<SectionChoice>)?.FirstOrDefault(x => x.Type == _now);
            if (c.Use is { } use)
            {
                _trial.Inlines.Add(new Run(AnalysisPane.Percent(use)) { Foreground = _look.For(use, Warning), FontWeight = FontWeights.SemiBold });
                _trial.Inlines.Add(new Run($" estimate{(had == null ? "" : $", {(c.KgPerM - had.KgPerM).ToString("+0.#;-0.#;0", CultureInfo.CurrentCulture)} kg/m")}") { Foreground = _look.Soft });
            }
            else _trial.Inlines.Add(new Run("This section can't be checked.") { Foreground = _look.Warn });
        }
        CanApply = other && _state?.Stage == Stage.Done;
        _one.Visibility = _all.Visibility = other ? Visibility.Visible : Visibility.Collapsed;
        _one.IsEnabled = _all.IsEnabled = CanApply;
    }

    // ---------- For tests ----------

    internal bool CanApply { get; private set; }
    internal string Title => string.Concat(_title.Inlines.Select(i => i is Bold b ? ((Run)b.Inlines.FirstInline).Text : ((Run)i).Text));
    internal string Trial => string.Concat(_trial.Inlines.OfType<Run>().Select(r => r.Text));
    internal IReadOnlyList<(string Name, string Sizes, string Part, string Clause)> Checks => _rows;
    internal string[] Peaks => _charts.Select(c => c.Peak).ToArray();
    internal string[] Values => _charts.Select(c => c.Value).ToArray();
    internal IReadOnlyList<SectionChoice> Sections => (_sections.ItemsSource as IReadOnlyList<SectionChoice>) ?? Array.Empty<SectionChoice>();
    internal void Point(double at) { foreach (var c in _charts) c.Point(at); }
    internal void Try(long type) => _sections.SelectedItem = Sections.First(s => s.Type == type);
    internal void Click(string name) => new[] { _one, _all }.First(b => (string)b.Content == name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
}

/// <summary>One force along a member: its shape, its largest value, and its value where the pointer is.</summary>
internal sealed class ForceChart : FrameworkElement
{
    /// <summary>The pointer is this part of the way along.</summary>
    public event Action<double>? Pointed;

    private readonly Shown _what;
    private (double At, double V)[] _line = Array.Empty<(double, double)>();
    private double _most, _at = 0.5;
    private PaneLook _look = PaneLook.Light;

    public ForceChart(Shown what)
    {
        _what = what;
        (MinHeight, ClipToBounds) = (84, true);
    }

    public string Peak { get; private set; } = "";
    public string Value { get; private set; } = "";

    public void Dress(PaneLook look) { _look = look; InvalidateVisual(); }

    public void Show(FrameMember member, float[] rows)
    {
        _line = Enumerable.Range(0, rows.Length / ForcesUnder.Numbers).Select(i => ((double)rows[i * ForcesUnder.Numbers], ShownValues.At(_what, member, rows, i * ForcesUnder.Numbers))).ToArray();
        var peak = ShownValues.Peak(_what, member, rows);
        _most = Math.Abs(peak);
        Peak = $"{AnalysisPane.Size(peak)} {ShownValues.Unit(_what)}";
        Point(_at);
    }

    public void Point(double at)
    {
        _at = Math.Clamp(at, 0, 1);
        if (_line.Length < 2) { Value = ""; InvalidateVisual(); return; }
        var x = _at * _line[^1].At;
        var i = Math.Clamp(Array.FindIndex(_line, p => p.At >= x - 1e-9), 1, _line.Length - 1);
        var (a, b) = (_line[i - 1], _line[i]);
        var v = b.At - a.At > 1e-9 ? a.V + (b.V - a.V) * Math.Clamp((x - a.At) / (b.At - a.At), 0, 1) : b.V;
        Value = $"{AnalysisPane.Size(v)} {ShownValues.Unit(_what)} at {x.ToString("0.0", CultureInfo.CurrentCulture)} m";
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e) { if (ActualWidth > 0) Pointed?.Invoke(e.GetPosition(this).X / ActualWidth); }

    protected override void OnRender(DrawingContext g)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 40) return;
        g.DrawRectangle(Brushes.Transparent, null, new(0, 0, w, h)); // so the pointer is felt all over it
        FormattedText Text(string s, Brush ink, double size, bool strong = false) => new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, strong ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, ink, 1.25) { MaxTextWidth = Math.Max(10, w), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        g.DrawText(Text(ShownValues.Name(_what), _look.Soft, 12), new(0, 0));
        var peak = Text(Peak, _look.Ink, 12, true);
        g.DrawText(peak, new(Math.Max(0, w - peak.WidthIncludingTrailingWhitespace), 0));
        g.DrawText(Text(Value, _look.Soft, 11), new(0, h - 16));
        double top = 20, low = h - 20, axis = (top + low) / 2, deep = (low - top) / 2 - 2;
        if (_line.Length > 1 && _line[^1].At > 0)
        {
            // Moments on the tension side, below the line for a beam that sags; the rest upwards when positive.
            var way = _what == Shown.Bending ? 1 : -1;
            Point P((double At, double V) p) => new(p.At / _line[^1].At * w, axis + (_most > 0.05 ? way * p.V / _most * deep : 0));
            var ink = (SolidColorBrush)(_what == Shown.Axial && _line[0].V < 0 ? _look.Accent : _look.Bad);
            var shape = new StreamGeometry();
            using (var s = shape.Open()) { s.BeginFigure(new(0, axis), true, true); s.PolyLineTo(_line.Select(P).Append(new(w, axis)).ToArray(), true, true); }
            g.DrawGeometry(new SolidColorBrush(Color.FromArgb(70, ink.Color.R, ink.Color.G, ink.Color.B)), new Pen(ink, 1.2), shape);
        }
        g.DrawLine(new Pen(_look.Soft, 2), new(0, axis), new(w, axis));
        g.DrawLine(new Pen(_look.Accent, 1), new(_at * w, top), new(_at * w, low));
    }
}

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>
/// Konstrui's pane beside Revit's Properties: what still holds, the answer, and under two tabs the results under one
/// load at a time and the members by utilisation. Loads, combinations and supports are Revit's and are changed there; the
/// pane opens Revit's own tools for them. Only words and buttons: the work is done elsewhere, and this knows nothing of
/// Revit's own types.
/// </summary>
internal sealed class AnalysisPane : UserControl
{
    /// <summary>The user wants something: "analyse", "stop", "keep", "clear", "member", "explorer", or "Loads", "LoadCombinations" and "BoundaryConditions" for Revit's own tools.</summary>
    public event Action<string>? Asked;
    /// <summary>Show this under these forces (their place in the report).</summary>
    public event Action<Shown, int>? ShowAsked;
    /// <summary>Another load was chosen, whether or not anything is on show.</summary>
    public event Action<int>? LoadChosen;
    /// <summary>A member was picked in the list, by its place in the frame.</summary>
    public event Action<int>? Picked;
    /// <summary>Draw the loads the file lacks, of these sizes.</summary>
    public event Action<double[]>? LoadsAsked;

    private static readonly (string Name, double Usual)[] Amounts =
    {
        ("Finishes and services, kN/m\u00B2", 0.9), ("Live load on floors, kN/m\u00B2", 3.3), ("Live load on the roof, kN/m\u00B2", 1.5), ("Walls along floor edges, kN/m", 3.6), ("Wind, kN/m\u00B2", 1.2),
    };
    private const string Every = "All members";

    private readonly TextBlock _verdict = PaneLook.Words(15, true), _under = PaneLook.Words(12), _check = PaneLook.Words(12), _facts = PaneLook.Words(12), _notes = PaneLook.Words(11.5), _problems = PaneLook.Words(12), _lacks = PaneLook.Words(12), _said = PaneLook.Words(12), _heading = PaneLook.Words(12);
    private readonly Button _analyse, _keep, _add, _before, _after;
    private readonly ComboBox _load = new() { VerticalAlignment = VerticalAlignment.Center, DisplayMemberPath = "Name" };
    private readonly Slider _scale = new() { Minimum = 0.2, Maximum = 3, Value = 1, SmallChange = 0.1, LargeChange = 0.5, VerticalAlignment = VerticalAlignment.Center, ToolTip = "How large diagrams are drawn." };
    private readonly ListBox _list = new() { BorderThickness = new(0, 1, 0, 1), HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 90 }, _filters = new() { BorderThickness = new(0, 1, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _missing = new() { Margin = new(0, 4, 0, 6) }, _results = new() { Margin = new(10, 6, 10, 4) }, _design = new() { Margin = new(10, 6, 10, 0) };
    private readonly DockPanel _tabs = new() { Margin = new(10, 2, 10, 0), LastChildFill = false };
    private readonly TextBox[] _amounts = Amounts.Select(a => new TextBox { Text = a.Usual.ToString("0.0", CultureInfo.CurrentCulture), Width = 44, TextAlignment = TextAlignment.Right }).ToArray();
    private readonly Border _card = new() { BorderThickness = new(0, 0, 0, 1), Padding = new(10, 7, 10, 8) };
    private readonly Dictionary<Shown, ToggleButton> _what = new();
    private readonly Dictionary<string, (Ellipse Dot, Button Button)> _lights = new();
    private readonly ToggleButton _numbers, _toResults, _toDesign, _animate, _printable;
    private readonly WrapPanel _legend = new() { Margin = new(10, 2, 10, 2) };
    private readonly List<Hyperlink> _links = new();
    private readonly Expander _more;
    private readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private AnalysisState? _state;
    private FrameReport? _listed;
    private double _warned; // the warning level the list was coloured by
    private Shown? _shown;
    private bool _telling, _designing = true; // changing the controls ourselves: nobody asked for anything
    private int? _own; // the load the user had, when another was taken because it suits better
    private PaneLook _look = PaneLook.Light;

    /// <summary>A line of the list: a member, a support or a storey.</summary>
    public sealed record Row(int Member, string Name, string Section, double Bar, string Use, Brush Colour, Brush Ink);

    /// <summary>A kind of member to look at by itself.</summary>
    public sealed record Kind(string Name, int Count, string Worst, Brush Colour, Brush Ink, IReadOnlyList<int> Members);

    private sealed record LoadItem(int Place, string Name, string Group);

    public AnalysisPane()
    {
        FontFamily = new FontFamily("Segoe UI");
        Button Small(string text, string tip, Action click)
        {
            var b = new Button { Content = text, ToolTip = tip, Padding = new(10, 3, 10, 3), Margin = new(0, 0, 6, 0), MinHeight = 24 };
            b.Click += (_, _) => Guard.Run(text, click);
            return b;
        }
        ToggleButton Toggle(string text, string tip, Action<ToggleButton> click)
        {
            var b = new ToggleButton { Content = text, ToolTip = tip, Padding = new(8, 2, 8, 2), Margin = new(0, 0, 4, 4), MinHeight = 22 };
            b.Click += (_, _) => Guard.Run(text, () => click(b));
            return b;
        }
        _analyse = Small("Run Analysis", "Reads the frame, its loads and combinations from Revit, and checks every steel member.", () => Asked?.Invoke(_state?.Stage == Stage.Working ? "stop" : "analyse"));
        _keep = Small("Store Results", "Writes these results into the project, for Results Explorer, schedules, tags and view filters. One step to undo.", () => Asked?.Invoke("keep"));
        _add = Small("Add to Revit", "Draws these as Revit's own loads and combinations. One step to undo.", () => LoadsAsked?.Invoke(_amounts.Select((a, i) => double.TryParse(a.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) && v is >= 0 and <= 1000 ? v : Amounts[i].Usual).ToArray()));

        // What still holds, at a glance; pressing one goes to where it is put right.
        var lights = new UniformGrid { Rows = 1, Margin = new(6, 6, 6, 0) };
        foreach (var (name, tip, act) in new (string, string, Action)[]
        {
            ("Model", "Whether the analytical model could be used as it is. Opens About this check.", () => _more!.IsExpanded = true), ("Loads", "Whether there are loads and combinations. Opens Revit's Loads.", () => Asked?.Invoke("Loads")),
            ("Analysis", "Whether the results are of the model as it is now. Runs the analysis.", () => Asked?.Invoke("analyse")), ("Design", "Whether every member passes. Opens the Design tab.", () => Turn(true)),
        })
        {
            var dot = new Ellipse { Width = 9, Height = 9, Margin = new(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
            var b = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, new TextBlock { Text = name } } }, ToolTip = tip, Background = Brushes.Transparent, BorderThickness = new(0), Padding = new(2, 3, 2, 3), HorizontalContentAlignment = HorizontalAlignment.Left };
            b.Click += (_, _) => Guard.Run(name, act);
            _lights[name] = (dot, b);
            lights.Children.Add(b);
        }

        var top = new StackPanel { Margin = new(10, 4, 10, 6) };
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

        // Results: one load at a time, and what to draw of it.
        _toResults = Toggle("Results", "Forces, deflection, reactions and drift under one load.", _ => Turn(false));
        _toDesign = Toggle("Design", "Members by utilisation, one kind at a time.", _ => Turn(true));
        foreach (var b in new[] { _toResults, _toDesign }) { b.Padding = new(16, 3, 16, 3); DockPanel.SetDock(b, Dock.Left); _tabs.Children.Add(b); }
        _before = Small("\u25C0", "The load before.", () => Step(-1));
        _after = Small("\u25B6", "The next load.", () => Step(1));
        (_before.Padding, _after.Padding, _after.Margin, _before.Margin) = (new(7, 2, 7, 2), new(7, 2, 7, 2), new(4, 0, 0, 0), new(0, 0, 4, 0));
        _load.GroupStyle.Add((GroupStyle)XamlReader.Parse("""
            <GroupStyle xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><GroupStyle.HeaderTemplate><DataTemplate><TextBlock Text="{Binding Name}" FontWeight="SemiBold" Opacity="0.7" Margin="4,5,4,2"/></DataTemplate></GroupStyle.HeaderTemplate></GroupStyle>
            """));
        var choose = new DockPanel { Margin = new(0, 0, 0, 5) };
        DockPanel.SetDock(_before, Dock.Left);
        DockPanel.SetDock(_after, Dock.Right);
        foreach (var e in new UIElement[] { _before, _after, _load }) choose.Children.Add(e);
        _results.Children.Add(choose);
        var show = new WrapPanel();
        foreach (var (what, tip) in new[]
        {
            (Shown.Bending, "Bending about the major axis, drawn on the tension side."), (Shown.Shear, "Shear along the web."), (Shown.Axial, "Tension positive and red, compression blue."), (Shown.MinorBending, "Bending about the minor axis."),
            (Shown.Deflection, "The deflected shape, magnified and coloured by how far it moves."), (Shown.Reactions, "What each support carries."), (Shown.Drift, "How far columns lean between floors, coloured by how much of the limit they use."),
        }) show.Children.Add(_what[what] = Toggle(ShownValues.Name(what), tip, _ => Press(what)));
        _results.Children.Add(show);
        _numbers = Toggle("Value labels", "Writes the 100 largest values. Text is slow to draw in Revit. Results Explorer follows this at the next Store Results.", _ => { if (_shown is { } s) ShowAsked?.Invoke(s, Load); });
        var sizing = new DockPanel { Margin = new(0, 1, 0, 0) };
        DockPanel.SetDock(_numbers, Dock.Right);
        _numbers.Margin = new(8, 0, 0, 0);
        var scale = new TextBlock { Text = "Diagram scale", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 6, 0) };
        DockPanel.SetDock(scale, Dock.Left);
        foreach (var e in new UIElement[] { scale, _numbers, _scale }) sizing.Children.Add(e);
        _results.Children.Add(sizing);
        // Drawn by the graphics card, a result can move; drawn by Revit itself, it can go on paper. Not both.
        _animate = Toggle("Animate", "Moves the deflected shape or the storey drift there and back. You can zoom and pan while it moves.", b =>
        {
            if (b.IsChecked == true) _printable!.IsChecked = false;
            if (_shown is Shown.Deflection or Shown.Drift) ShowAsked?.Invoke(_shown.Value, Load);
            else if (b.IsChecked == true) Press(Shown.Deflection);
        });
        _printable = Toggle("Printable", "Draws with Revit's own diagrams, which print and go into PDFs. Slower, and nothing moves. The usual drawing shows on the screen and in exported pictures only.", b =>
        {
            if (b.IsChecked == true) _animate.IsChecked = false;
            if (_shown is { } s) ShowAsked?.Invoke(s, Load);
        });
        _results.Children.Add(new WrapPanel { Margin = new(0, 5, 0, 0), Children = { _animate, _printable } });
        // Drawing takes Revit a moment: when the slider comes to rest, not at every step of it.
        _rest.Tick += (_, _) => { _rest.Stop(); Guard.Run("scale", () => { if (_shown is { } s && !ShownValues.IsDesign(s)) ShowAsked?.Invoke(s, Load); }); };
        _scale.ValueChanged += (_, _) => { _rest.Stop(); _rest.Start(); };
        _load.SelectionChanged += (_, _) => Guard.Run("load to show", () =>
        {
            if (_telling || _load.SelectedIndex < 0) return;
            _own = null;
            Chosen();
            if (_shown is { } s && !ShownValues.IsDesign(s)) ShowAsked?.Invoke(s, Load);
        });

        // Design: which kind of member, and how hard each works.
        var looks = new WrapPanel();
        foreach (var (what, tip) in new[]
        {
            (Shown.Utilisation, "Colours the chosen members by how much of their hardest check is used up."), (Shown.Status, "Colours the chosen members by pass, warning and fail."), (Shown.Sections, "Gives each section a colour of its own."),
        }) looks.Children.Add(_what[what] = Toggle(ShownValues.Name(what), tip, _ => Press(what)));
        _design.Children.Add(looks);
        _design.Children.Add(_filters);
        const string bar = """<Border Background="#33808080" CornerRadius="3"/><Border Background="{Binding Colour}" CornerRadius="3" HorizontalAlignment="Stretch" RenderTransformOrigin="0,0.5"><Border.RenderTransform><ScaleTransform ScaleX="{Binding Bar}"/></Border.RenderTransform></Border>""";
        _list.ItemTemplate = (DataTemplate)XamlReader.Parse($$$"""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><Grid Margin="4,3,6,3">
              <Grid.ColumnDefinitions><ColumnDefinition Width="3.7*"/><ColumnDefinition Width="6.6*"/><ColumnDefinition Width="1.6*"/><ColumnDefinition Width="58"/></Grid.ColumnDefinitions>
              <TextBlock Text="{Binding Name}" Foreground="{Binding Ink}" TextTrimming="CharacterEllipsis"/>
              <TextBlock Grid.Column="1" Text="{Binding Section}" ToolTip="{Binding Section}" Foreground="{Binding Ink}" Opacity="0.75" TextTrimming="CharacterEllipsis" Margin="4,0,4,0"/>
              <Grid Grid.Column="2" Height="7" VerticalAlignment="Center">{{{bar}}}</Grid>
              <TextBlock Grid.Column="3" Text="{Binding Use}" Foreground="{Binding Colour}" FontWeight="SemiBold" TextAlignment="Right"/>
            </Grid></DataTemplate>
            """);
        _filters.ItemTemplate = (DataTemplate)XamlReader.Parse("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><Grid Margin="4,2,6,2">
              <Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition Width="50"/><ColumnDefinition Width="50"/></Grid.ColumnDefinitions>
              <TextBlock Text="{Binding Name}" Foreground="{Binding Ink}"/><TextBlock Grid.Column="1" Text="{Binding Count}" Foreground="{Binding Ink}" Opacity="0.75" TextAlignment="Right"/>
              <TextBlock Grid.Column="2" Text="{Binding Worst}" Foreground="{Binding Colour}" FontWeight="SemiBold" TextAlignment="Right"/>
            </Grid></DataTemplate>
            """);
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        foreach (var l in new[] { _list, _filters }) ScrollViewer.SetHorizontalScrollBarVisibility(l, ScrollBarVisibility.Disabled);
        _list.SelectionChanged += (_, _) => Guard.Run("member picked", () => { if (_list.SelectedItem is Row { Member: >= 0 } r) { Card(r.Member); if (!_telling) Picked?.Invoke(r.Member); } });
        _filters.SelectionChanged += (_, _) => Guard.Run("kind of member", () =>
        {
            if (_telling) return;
            List();
            if (_shown is { } s && ShownValues.IsDesign(s)) ShowAsked?.Invoke(s, Load);
        });

        var about = new StackPanel { Margin = new(10, 4, 10, 8) };
        about.Children.Add(_facts);
        about.Children.Add(_notes);
        var links = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(10, 6, 10, 6) };
        links.Inlines.Add(new Run("In Revit: "));
        foreach (var (name, ask) in new[] { ("Loads", "Loads"), ("Combinations", "LoadCombinations"), ("Supports", "BoundaryConditions"), ("Results Explorer", "explorer") })
        {
            links.Inlines.Add(Link(name, ask));
            links.Inlines.Add(new Run("   "));
        }
        _card.Child = _check;
        _heading.Margin = new(10, 4, 10, 4);
        _more = new Expander { Header = "About this check", Margin = new(6, 4, 6, 0), Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 220, Content = about } };
        // The list takes the room that is left.
        var all = new DockPanel { LastChildFill = true };
        foreach (var (part, side) in new (UIElement, Dock)[] { (lights, Dock.Top), (top, Dock.Top), (_tabs, Dock.Top), (_results, Dock.Top), (_design, Dock.Top), (_legend, Dock.Top), (_heading, Dock.Top), (links, Dock.Bottom), (_more, Dock.Bottom), (_card, Dock.Bottom) }) { DockPanel.SetDock(part, side); all.Children.Add(part); }
        all.Children.Add(_list);
        Content = all;
        Dress(false);
        Tell();
    }

    private Hyperlink Link(string name, string ask)
    {
        var link = new Hyperlink(new Run(name)) { Foreground = _look.Link };
        link.Click += (_, _) => Guard.Run(name, () => Asked?.Invoke(ask));
        _links.Add(link);
        return link;
    }

    /// <summary>Revit's light or dark look.</summary>
    public void Dress(bool dark)
    {
        _look = PaneLook.Of(dark);
        _look.Dress(this);
        _list.Background = _filters.Background = _card.Background = _look.Field;
        _list.Foreground = _filters.Foreground = _look.Ink;
        _list.BorderBrush = _filters.BorderBrush = _card.BorderBrush = _look.Line;
        _more.Foreground = _look.Ink;
        foreach (var (_, b) in _lights.Values) b.Foreground = _look.Ink;
        foreach (var l in _links) l.Foreground = _look.Link;
        _listed = null;
        if (_verdict.Text.Length > 0) Tell();
    }

    /// <summary>The file in front changed: show what is held about it (null when no file is open).</summary>
    public void Follow(AnalysisState? state)
    {
        if (_state == state) return; // another view of the same file
        if (_state != null) _state.Changed -= Tell;
        _state = state;
        if (_state != null) _state.Changed += Tell;
        _listed = null;
        Tell();
    }

    /// <summary>Picks a member that was selected in Revit; -1 for none.</summary>
    public void Pick(int member)
    {
        if (member >= 0) Card(member);
        _telling = true;
        try
        {
            _list.SelectedItem = Rows.FirstOrDefault(r => r.Member == member && member >= 0);
            if (_list.SelectedItem != null) _list.ScrollIntoView(_list.SelectedItem);
        }
        finally { _telling = false; }
    }

    /// <summary>Whether drawings have their values written on them. Off until asked for.</summary>
    public bool Numbers => _numbers.IsChecked == true;
    /// <summary>How large diagrams are drawn: 1 is the usual size.</summary>
    public double Scale => Math.Round(_scale.Value, 2);
    /// <summary>Whether what can move does.</summary>
    public bool Animate => _animate.IsChecked == true;
    /// <summary>Whether Revit's own displays are used, which go on paper.</summary>
    public bool Printable => _printable.IsChecked == true;
    /// <summary>The load that is chosen, by its place in the report.</summary>
    public int Load => Math.Max(_load.SelectedIndex, 0);
    /// <summary>The members to mark by utilisation: those of the chosen kind, or null for all.</summary>
    public IReadOnlyCollection<int>? Only => _filters.SelectedItem is Kind { Name: not Every } k ? k.Members : null;

    /// <summary>Shows this in the view, or takes it off when it is there: a button of the pane or of the ribbon was pressed.</summary>
    public void Press(Shown what)
    {
        if (_state is not { Stage: Stage.Done, Report: { } report }) { Hold(); return; }
        if (_shown == what)
        {
            _shown = null;
            Explain(Array.Empty<LegendItem>(), "");
            Hold();
            List();
            Asked?.Invoke("clear");
            return;
        }
        _shown = what;
        var own = _own ?? Load;
        var load = ShownValues.Suited(report, what, own);
        _own = load == own ? null : own;
        if (load != Load)
        {
            _telling = true;
            try { _load.SelectedIndex = load; }
            finally { _telling = false; }
            Chosen();
        }
        Turn(ShownValues.IsDesign(what));
        ShowAsked?.Invoke(what, load);
    }

    /// <summary>What the colours in the view are.</summary>
    public void Explain(IReadOnlyList<LegendItem> legend, string note)
    {
        _legend.Children.Clear();
        foreach (var l in legend)
        {
            var one = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 1, l.Words.Length > 0 ? 10 : 2, 1) };
            one.Children.Add(new Border { Width = 13, Height = 11, CornerRadius = new(2), Margin = new(0, 0, l.Words.Length > 0 ? 4 : 0, 0), VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(Color.FromRgb(l.Colour.R, l.Colour.G, l.Colour.B)) });
            if (l.Words.Length > 0) one.Children.Add(new TextBlock { Text = l.Words, FontSize = 12 });
            _legend.Children.Add(one);
        }
        if (note.Length > 0) _legend.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = _look.Soft, Margin = new(0, 1, 0, 1) });
        See(_legend, _legend.Children.Count > 0);
    }

    /// <summary>What is on show in the view, when it changed otherwise than by the buttons here.</summary>
    public void Showing(Shown? what)
    {
        if (what == null) Explain(Array.Empty<LegendItem>(), "");
        if (_shown == what) { Hold(); return; }
        _shown = what;
        Hold();
        List();
    }

    internal string Message => _said.Text;

    /// <summary>Tells the user something, until the next thing happens.</summary>
    public void Say(string message, bool wrong)
    {
        (_said.Text, _said.Foreground, _said.Visibility) = (message, wrong ? _look.Bad : _look.Soft, message.Length > 0 ? Visibility.Visible : Visibility.Collapsed);
    }

    private void Hold()
    {
        foreach (var (what, b) in _what) b.IsChecked = what == _shown;
        (_toResults.IsChecked, _toDesign.IsChecked) = (!_designing, _designing);
    }

    private void Turn(bool design)
    {
        _designing = design;
        Hold();
        Room();
        List();
    }

    private void Step(int by)
    {
        if (_load.Items.Count > 0) _load.SelectedIndex = (Load + by + _load.Items.Count) % _load.Items.Count;
    }

    private void Chosen()
    {
        LoadChosen?.Invoke(Load);
        List();
    }

    private static void See(UIElement e, bool on) => e.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    private bool There => _state is { Report: not null, Stage: Stage.Done or Stage.OutOfDate or Stage.Working };

    private void Room()
    {
        See(_results, There && !_designing);
        See(_design, There && _designing);
    }

    private void Tell()
    {
        var (stage, report) = (_state?.Stage ?? Stage.Nothing, _state?.Report);
        Say("", false);
        (_verdict.Text, _verdict.Foreground) = stage switch
        {
            Stage.Nothing => (_state == null ? "Open a Revit model to analyse." : "Press Run Analysis to check the steel frame.", _look.Ink),
            Stage.Working when report == null => ("Analysing\u2026", _look.Ink),
            Stage.Problem => (_state!.Words, _look.Bad),
            _ => (report!.Headline, stage == Stage.OutOfDate ? _look.Soft : report.State switch { ReportState.Passes => _look.Good, ReportState.Fails => _look.Bad, _ => _look.Warn }),
        };
        (_under.Text, _under.Foreground) = stage switch
        {
            Stage.Working => (_state!.Words, _look.Soft),
            Stage.Done => ($"Up to date. Analysed by {report!.Engine} in {report.Seconds.ToString("0.0", CultureInfo.CurrentCulture)} s.", _look.Soft),
            Stage.OutOfDate => ("Out of date: the model has changed since. Run the analysis again.", _look.Bad),
            _ => ("", _look.Soft),
        };
        _analyse.Content = stage == Stage.Working ? "Stop" : "Run Analysis";
        _analyse.IsEnabled = _state != null;
        _keep.IsEnabled = stage == Stage.Done;
        // Old results stay to be read, but do not look like new ones.
        _list.Opacity = _card.Opacity = stage == Stage.OutOfDate ? 0.45 : 1;
        See(_under, _under.Text.Length > 0);
        See(_keep, report != null);
        foreach (var e in new UIElement[] { _tabs, _list, _card, _heading }) See(e, There);
        See(_legend, There && _legend.Children.Count > 0);
        _results.IsEnabled = _design.IsEnabled = stage == Stage.Done;
        _problems.Text = There ? string.Join("\n", report!.Problems.Select(p => "\u26A0 " + p)) : "";
        _problems.Foreground = _look.Warn;
        See(_problems, _problems.Text.Length > 0);
        See(_missing, There && stage == Stage.Done && report!.Lacks.Count > 0);
        Shine(stage, report);
        Hold();
        Room();
        if (_listed == report && _warned == Warning) return;
        (_listed, _warned) = (report, Warning);
        _telling = true;
        try
        {
            if (report == null || _state?.Frame is not { } frame) { _list.ItemsSource = _filters.ItemsSource = _load.ItemsSource = null; _check.Text = _facts.Text = _notes.Text = ""; return; }
            var l = report.Lacks;
            _lacks.Text = l.Count == 0 ? "" : $"This file has no {(l.Count > 1 ? string.Join(", ", l.SkipLast(1)) + " or " : "")}{l[^1]}. Konstrui can draw the usual ones as Revit's own:";
            var was = (_load.SelectedItem as LoadItem)?.Name;
            var items = report.Forces.Select((f, i) => new LoadItem(i, f.Name + (f.WithOwnWeight && f.Element != 0 ? " with self-weight" : ""), GroupOf(f.Kind))).ToArray();
            var view = new ListCollectionView(items);
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(LoadItem.Group)));
            _load.ItemsSource = view;
            _load.SelectedIndex = Math.Max(0, Array.FindIndex(items, i => i.Name == was));
            _facts.Text = string.Join("\n", report.Facts.Prepend(report.Acts));
            _notes.Text = string.Join("\n", report.Notes);
            Sort(report, frame);
            Hint();
        }
        finally { _telling = false; }
        Chosen();
    }

    private static string GroupOf(UnderKind k) => k switch { UnderKind.Ultimate => "ULS", UnderKind.Serviceability => "SLS", UnderKind.Case => "Load cases", _ => "Combined" };

    private void Shine(Stage stage, FrameReport? r)
    {
        void Set(string name, Brush b) => _lights[name].Dot.Fill = b;
        Brush none = _look.Line;
        var known = There ? r : null;
        Set("Model", known == null ? none : known.Problems.Count > 0 ? _look.Warn : _look.Good);
        Set("Loads", known == null ? none : known.Lacks.Count > 0 ? _look.Warn : _look.Good);
        Set("Analysis", stage switch { Stage.Working => _look.Warn, Stage.Done => _look.Good, Stage.Nothing => none, _ => _look.Bad });
        Set("Design", stage != Stage.Done ? none : r!.State switch { ReportState.Passes => _look.Good, ReportState.Fails => _look.Bad, _ => _look.Warn });
    }

    private double Warning => _state?.Settings.Warning ?? 0.9;

    /// <summary>The kinds of member there are, each with how many and the hardest worked.</summary>
    private void Sort(FrameReport report, FrameInput frame)
    {
        var was = (_filters.SelectedItem as Kind)?.Name;
        var all = Enumerable.Range(0, frame.Members.Count).ToArray();
        Kind Of(string name, IEnumerable<int> which)
        {
            var m = which.ToArray();
            var worst = m.Where(i => report.Members[i].Checked).Select(i => report.Members[i].Use).DefaultIfEmpty(double.NaN).Max();
            return new(name, m.Length, double.IsNaN(worst) ? "\u2013" : Percent(worst), double.IsNaN(worst) ? _look.Soft : _look.For(worst, Warning), _look.Ink, m);
        }
        var kinds = new List<Kind> { Of(Every, all), Of($"Utilisation over {Warning * 100:0.#}%", all.Where(i => report.Members[i].Use >= Warning)) };
        foreach (var (name, role) in new[] { ("Beams", MemberRole.Beam), ("Columns", MemberRole.Column), ("Walls", MemberRole.Wall), ("Braces", MemberRole.Brace), ("Other members", MemberRole.Other) })
            if (all.Where(i => frame.Members[i].Role == role).ToArray() is { Length: > 0 } of) kinds.Add(Of(name, of));
        _filters.ItemsSource = kinds;
        _filters.SelectedItem = kinds.FirstOrDefault(k => k.Name == was) ?? kinds[0];
    }

    /// <summary>Fills the list with what is looked at: members by utilisation or by a force, supports, or storeys.</summary>
    private void List()
    {
        if (_state is not { Report: { } report, Frame: { } frame }) return;
        var picked = (_list.SelectedItem as Row)?.Member ?? -1;
        var under = report.Forces.Count > 0 ? report.Forces[Math.Min(Load, report.Forces.Count - 1)] : null;
        string N(double v) => Size(v);
        IEnumerable<Row> rows;
        if (_designing || under == null || _shown is not { } on || ShownValues.IsDesign(on))
        {
            _heading.Text = _designing ? "Members by utilisation" : "Members by utilisation. Press one of the buttons above to draw a result.";
            var of = _designing && _filters.SelectedItem is Kind k ? k.Members : Enumerable.Range(0, frame.Members.Count);
            rows = of.OrderByDescending(i => report.Members[i].Checked ? report.Members[i].Use : -1).ThenBy(i => frame.Members[i].Name, StringComparer.Ordinal).Select(i =>
            {
                var m = report.Members[i];
                return new Row(i, frame.Members[i].Name, SectionOf(frame, i), m.Checked ? Math.Clamp(m.Use, 0, 1) : 0, m.Checked ? Percent(m.Use) : "\u2013", m.Checked ? _look.For(m.Use, Warning) : _look.Soft, _look.Ink);
            });
        }
        else if (_shown == Shown.Reactions)
        {
            var combined = under.Kind is UnderKind.Governing or UnderKind.Envelope;
            _heading.Text = combined ? "Largest vertical reaction of any strength combination" : $"Reactions under {under.Name}";
            var each = report.Supports.Select((s, i) => (Support: s, Up: combined ? s.Most : under.Reactions[6 * i + 2], Words: combined ? s.Least < -0.5 ? $"uplift {N(-s.Least)} kN" : $"min {N(s.Least)} kN" : $"x {N(under.Reactions[6 * i])}, y {N(under.Reactions[6 * i + 1])} kN")).ToArray();
            var most = each.Select(e => Math.Abs(e.Up)).DefaultIfEmpty(0).Max();
            rows = each.OrderByDescending(e => e.Up).Select(e => new Row(Enumerable.Range(0, frame.Members.Count).FirstOrDefault(m => frame.Members[m].Name == e.Support.Name, -1), e.Support.Name, e.Words, most > 0 ? Math.Abs(e.Up) / most : 0, $"{N(e.Up)} kN", e.Up < -0.5 || combined && e.Support.Least < -0.5 ? _look.Warn : _look.Accent, _look.Ink));
        }
        else if (_shown == Shown.Drift)
        {
            var limit = _state.Settings.DriftLimit;
            _heading.Text = under.Drift.Length == 0 ? "Storey drift needs a serviceability combination or a load case." : $"Storey drift under {under.Name}. Limit h / {limit:0}";
            rows = Enumerable.Range(0, Math.Min(under.Drift.Length / 2, report.Storeys.Count)).Select(i =>
            {
                double move = under.Drift[2 * i], height = under.Drift[2 * i + 1], part = height > 0 ? move * limit / height : 0;
                return new Row(-1, $"To {report.Storeys[i]:0.0##} m", $"{move * 1000:0.0} mm in {height:0.0#} m", Math.Clamp(part, 0, 1), move > 1e-6 ? $"h / {height / move:N0}" : "\u2013", _look.For(part, Warning), _look.Ink);
            });
        }
        else
        {
            var what = _shown!.Value;
            _heading.Text = $"{ShownValues.Name(what)} under {under.Name}";
            var each = Enumerable.Range(0, frame.Members.Count).Select(i => (Member: i, Peak: ShownValues.Peak(what, frame.Members[i], under.Along[i]))).ToArray();
            var most = each.Select(e => Math.Abs(e.Peak)).DefaultIfEmpty(0).Max();
            rows = each.OrderByDescending(e => Math.Abs(e.Peak)).Select(e => new Row(e.Member, frame.Members[e.Member].Name, SectionOf(frame, e.Member), most > 0 ? Math.Abs(e.Peak) / most : 0, $"{N(e.Peak)} {ShownValues.Unit(what)}", _look.Accent, _look.Ink));
        }
        var telling = _telling;
        _telling = true;
        try
        {
            _list.ItemsSource = rows.ToArray();
            if (picked >= 0) _list.SelectedItem = Rows.FirstOrDefault(r => r.Member == picked);
        }
        finally { _telling = telling; }
    }

    private static string SectionOf(FrameInput frame, int member) => frame.Sections[frame.Members[member].Section].Name;

    private void Hint() => _check.Text = "Pick a member to see its check. It is selected in Revit as well.";

    private void Card(int member)
    {
        if (_state is not { Report: { } report, Frame: { } frame } || member >= report.Members.Count) return;
        var m = report.Members[member];
        _check.Inlines.Clear();
        _check.Inlines.Add(new Bold(new Run(frame.Members[member].Name)));
        string Lower(string s) => s.Length > 0 ? char.ToLower(s[0], CultureInfo.CurrentCulture) + s[1..] : s;
        _check.Inlines.Add(new Run(m.Checked ? $"  {Percent(m.Use)}, {Lower(m.Check)}{(m.Combination.Length > 0 ? $", {m.Combination}" : "")}.  " : $"  Not checked: {m.NotChecked}.  "));
        _links.RemoveAll(l => l.Tag as string == "member");
        var link = Link("Member Detail", "member");
        link.Tag = "member";
        _check.Inlines.Add(link);
    }

    /// <summary>Just over the limit reads as over it.</summary>
    internal static string Percent(double use) => $"{(use > 1 ? Math.Max(101, Math.Round(use * 100)) : Math.Min(100, Math.Round(use * 100))).ToString("0", CultureInfo.CurrentCulture)}%";

    /// <summary>A force to read: whole numbers, and one decimal where they are small.</summary>
    internal static string Size(double v) => Math.Abs(v) < 0.05 ? "0" : v.ToString(Math.Abs(v) < 9.95 ? "0.#" : "N0", CultureInfo.CurrentCulture);

    // ---------- For tests ----------

    internal IReadOnlyList<Row> Rows => (_list.ItemsSource as IReadOnlyList<Row>) ?? Array.Empty<Row>();
    internal IReadOnlyList<Kind> Filters => (_filters.ItemsSource as IReadOnlyList<Kind>) ?? Array.Empty<Kind>();
    internal (string Verdict, string Under, string Check, string Button) Said => (_verdict.Text, _under.Text, string.Concat(_check.Inlines.Select(i => i is Bold b ? ((Run)b.Inlines.FirstInline).Text : i is Run r ? r.Text : "")), (string)_analyse.Content);
    internal bool CanKeep => _keep is { IsEnabled: true, Visibility: Visibility.Visible };
    internal bool OffersLoads => _missing.Visibility == Visibility.Visible;
    internal string Tab => _designing ? "Design" : "Results";
    internal string Lights => string.Concat(new[] { "Model", "Loads", "Analysis", "Design" }.Select(n => _lights[n].Dot.Fill is var f && f == _look.Good ? 'g' : f == _look.Warn ? 'w' : f == _look.Bad ? 'b' : '-'));
    internal string[] LegendWords => _legend.Children.Cast<UIElement>().Select(e => e is TextBlock t ? t.Text : ((StackPanel)e).Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? "").ToArray();
    internal string[] LoadGroups => _load.Items.Cast<LoadItem>().Select(i => i.Group).ToArray();
    internal void Click(string name)
    {
        var b = new ButtonBase[] { _analyse, _keep, _add, _before, _after, _toResults, _toDesign, _numbers, _animate, _printable }.Concat(_what.Values).First(b => (string)b.Content == name);
        if (b is ToggleButton t) t.IsChecked = !t.IsChecked;
        b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }
    internal void Choose(int row) => _list.SelectedIndex = row;
    internal void Under(int load) => _load.SelectedIndex = load;
    internal void Slide(double to) => _scale.Value = to;
    /// <summary>As a click on a kind of member; on the one that is chosen it goes back to all.</summary>
    internal void Filter(string name) => _filters.SelectedItem = (_filters.SelectedItem as Kind)?.Name == name ? Filters[0] : Filters.First(k => k.Name == name);
}

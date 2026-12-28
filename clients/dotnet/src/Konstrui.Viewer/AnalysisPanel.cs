using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using Konstrui.Analysis;
using Konstrui.Scene;

namespace Konstrui.Viewer;

/// <summary>
/// Beside the view: what the analysis found, member by member. Loads, combinations and supports are Revit's
/// and are changed there; the panel names them and opens Revit's own dialogs. What a Revit file has none of,
/// it offers to have drawn there. Not a dialog: one of those could hold up Revit while this sits inside it.
/// </summary>
internal sealed class AnalysisPanel : Panel
{
    private static readonly Font Plain = new("Segoe UI", 9f), Bold = new("Segoe UI", 9f, FontStyle.Bold), Title = new("Segoe UI", 10f, FontStyle.Bold);
    private readonly Label _title = new() { Text = "Analysis", Font = Title, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
    private readonly FlatButton _close = new("\u00D7"), _run = new("Analyse again"), _add = new("Add to Revit");
    private readonly FlowLayoutPanel _content = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
    private readonly Label _headline = Words(Bold), _acts = Words(), _lacks = Words(), _facts = Words(), _problems = Words(), _notes = Words(), _details = new() { AutoSize = false, Font = Plain, Padding = new Padding(6, 4, 6, 4) };
    private readonly FlowLayoutPanel _links = new() { AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 4) };
    private readonly TableLayoutPanel _amounts = new() { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 2) };
    private readonly NumericUpDown[] _numbers;
    private readonly LegendBar _legend = new();
    private readonly RowList _list = new();
    private FrameResults? _results;
    private int[] _order = Array.Empty<int>();
    private Color _fail = Color.FromArgb(190, 40, 40), _warn = Color.FromArgb(160, 95, 0), _pass = Color.FromArgb(30, 115, 60), _dim = Color.FromArgb(105, 105, 105);

    private static readonly UsualAmounts Usual = new();
    private static readonly (string Name, double Usual)[] Amounts =
    {
        ("Finishes and services, kN/m\u00B2", Usual.Finishes), ("Live load on floors, kN/m\u00B2", Usual.Floors), ("Live load on the roof, kN/m\u00B2", Usual.Roof),
        ("Walls along floor edges, kN/m", Usual.Walls), ("Wind, kN/m\u00B2", Usual.Wind),
    };

    /// <summary>Works the frame out again.</summary>
    public event Action? Run;
    /// <summary>The user wants the missing loads drawn in Revit.</summary>
    public event Action? AddLoads;
    /// <summary>Opens one of Revit's own dialogs.</summary>
    public event Action<string>? OpenInRevit;
    /// <summary>A member was picked in the list.</summary>
    public event Action<int>? Picked;

    /// <summary>closed, working, done, problem, or stale after the model was read again.</summary>
    public string State { get; private set; } = "stale";
    public string Headline => _headline.Text;
    public string Lacks { get; private set; } = "";
    public string AllText => string.Join(' ', new[] { _acts, _facts, _problems, _notes, _details }.Select(l => l.Text));
    public int Rows => _order.Length;

    public AnalysisPanel(bool inRevit)
    {
        Font = Plain;
        _numbers = Amounts.Select(a => new NumericUpDown { DecimalPlaces = 1, Increment = 0.1m, Maximum = 100, Value = (decimal)a.Usual, Width = 58, TextAlign = HorizontalAlignment.Right, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 1, 0, 1) }).ToArray();
        for (var i = 0; i < Amounts.Length; i++)
        {
            _amounts.Controls.Add(new Label { Text = Amounts[i].Name, AutoSize = true, Font = Plain, Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 4, 0) }, 0, i);
            _amounts.Controls.Add(_numbers[i], 1, i);
        }
        _links.Controls.Add(new Label { Text = "In Revit:", AutoSize = true, Font = Plain, Margin = new Padding(0, 0, 2, 0) });
        foreach (var (name, command) in new[] { ("Loads", "Loads"), ("Combinations", "LoadCombinations"), ("Supports", "BoundaryConditions") })
        {
            var link = new LinkLabel { Text = name, AutoSize = true, Font = Plain, Margin = new Padding(0, 0, 4, 0), LinkBehavior = LinkBehavior.HoverUnderline };
            link.LinkClicked += (_, _) => OpenInRevit?.Invoke(command);
            _links.Controls.Add(link);
        }
        _links.Visible = inRevit;
        _content.Controls.AddRange(new Control[] { _headline, _run, _acts, _links, _lacks, _amounts, _add, _facts, _problems, _notes, _legend });
        Controls.AddRange(new Control[] { _title, _close, _content, _list, _details });
        _run.Click += (_, _) => Run?.Invoke();
        _add.Click += (_, _) => AddLoads?.Invoke();
        _close.Click += (_, _) => Visible = false;
        _list.Row = i => Row(_order[i]);
        _list.Chosen += i => Choose(_order[i]);
        ShowStale("Press Analyse to work out the frame.");
    }

    private static Label Words(Font? font = null) => new() { AutoSize = true, Font = font ?? Plain, Margin = new Padding(0, 0, 0, 6), UseMnemonic = false };

    public UsualAmounts AmountsToAdd => new((double)_numbers[0].Value, (double)_numbers[1].Value, (double)_numbers[2].Value, (double)_numbers[3].Value, (double)_numbers[4].Value);

    public void ShowWorking(string what)
    {
        if (State != "working") Clear();
        State = "working";
        Say(what, _dim);
        _run.Visible = false;
    }

    public void ShowProblem(string message)
    {
        Clear();
        State = "problem";
        Say(message, _fail);
    }

    public void ShowStale(string message)
    {
        Clear();
        State = "stale";
        Say(message, _dim);
    }

    /// <param name="lacks">What the Revit file has none of, in words.</param>
    public void ShowResults(FrameResults r, IReadOnlyList<string> lacks)
    {
        Clear();
        State = "done";
        _results = r;
        Say(r.Headline, r.Failing > 0 ? _fail : r.Complete ? _pass : _warn);
        _acts.Text = FrameReports.Acts(r);
        Lacks = string.Join(", ", lacks);
        _lacks.Text = $"The Revit file has no {(lacks.Count > 1 ? string.Join(", ", lacks.SkipLast(1)) + " or " : "")}{lacks.LastOrDefault()}. Konstrui can draw the usual ones there, where you can change them like any other:";
        _lacks.Visible = _add.Visible = lacks.Count > 0 && _links.Visible;
        _amounts.Visible = _add.Visible && lacks.Any(l => l != "load combinations");
        _facts.Text = string.Join(Environment.NewLine, FrameReports.Facts(r));
        _problems.Text = string.Join(Environment.NewLine, r.Problems.Select(p => "\u26A0 " + p));
        _notes.Text = string.Join(Environment.NewLine, r.Notes);
        (_legend.Visible, _legend.Unchecked) = (r.Checked > 0, r.Checked < r.Members.Count);
        foreach (var l in new[] { _acts, _facts, _problems, _notes }) l.Visible = l.Text.Length > 0;
        _order = r.Members.OrderByDescending(m => m.Use ?? -1).ThenBy(r.NameOf, StringComparer.Ordinal).Select(m => m.Member).ToArray();
        _list.Count = _order.Length;
        _details.Text = "Click a member to see its forces, and to select it in Revit.";
        PerformLayout();
    }

    private (string Name, string Section, string Use, Color? Colour) Row(int member)
    {
        var r = _results!;
        var m = r.Members[member];
        var section = r.Structure.Input.Sections[r.Structure.Input.Members[member].Section].Name;
        return (r.NameOf(m), section, m.Use is { } u ? FrameResults.Percent(u) : "not checked", m.Use > 1 ? _fail : m.Use == null ? _dim : null);
    }

    /// <summary>As a click on a row does.</summary>
    public void Pick(int row) { if (row >= 0 && row < Rows) _list.Choose(row); }

    private void Choose(int member)
    {
        if (_results == null) return;
        var m = _results.Members[member];
        _details.Text = m.NotChecked is { } why ? $"{_results.NameOf(m)}: not checked, {why}."
            : $"{_results.NameOf(m)}: {FrameResults.Percent(m.Use!.Value)} in {m.Check}. {(m.Forces.Length > 0 ? char.ToUpperInvariant(m.Forces[0]) + m.Forces[1..] + "." : "")} {(m.Combination.Length > 0 ? $"Under {m.Combination}." : "")}".Trim();
        Picked?.Invoke(member);
    }

    /// <summary>Tests only: presses what has this text, or sets an amount as if typed.</summary>
    public bool Press(string text)
    {
        if (_links.Controls.OfType<LinkLabel>().FirstOrDefault(l => l.Text == text) is { } link) { OpenInRevit?.Invoke(text switch { "Loads" => "Loads", "Combinations" => "LoadCombinations", _ => "BoundaryConditions" }); return link.Visible; }
        var b = new[] { _run, _add, _close }.FirstOrDefault(b => b.Text == text && b.Visible);
        b?.PerformClick();
        return b != null;
    }

    public void Type(int amount, decimal value)
    {
        _numbers[amount].Focus();
        _numbers[amount].Value = value;
    }

    private void Clear()
    {
        _results = null;
        _order = Array.Empty<int>();
        _list.Count = 0;
        Lacks = "";
        foreach (var l in new Control[] { _acts, _lacks, _amounts, _add, _facts, _problems, _notes, _legend }) l.Visible = false;
        foreach (var l in new[] { _acts, _facts, _problems, _notes, _details }) l.Text = "";
        _run.Visible = true;
    }

    private void Say(string text, Color colour)
    {
        _headline.Text = text;
        _headline.ForeColor = colour;
        PerformLayout();
    }

    public void Dress(bool dark, Color back, Color fore)
    {
        BackColor = back;
        ForeColor = fore;
        (_fail, _warn, _pass, _dim) = dark
            ? (Color.FromArgb(255, 130, 120), Color.FromArgb(255, 200, 110), Color.FromArgb(130, 220, 150), Color.FromArgb(190, 195, 205))
            : (Color.FromArgb(190, 40, 40), Color.FromArgb(160, 95, 0), Color.FromArgb(30, 115, 60), Color.FromArgb(105, 105, 105));
        var field = dark ? Color.FromArgb(48, 55, 68) : Color.White;
        foreach (var c in _numbers) (c.BackColor, c.ForeColor) = (field, fore);
        foreach (var l in _links.Controls.OfType<LinkLabel>()) l.LinkColor = l.ActiveLinkColor = l.VisitedLinkColor = dark ? Color.FromArgb(140, 190, 255) : Color.FromArgb(0, 90, 170);
        foreach (var b in new[] { _close, _run, _add }) b.Dress(dark, back, fore);
        _list.Dress(dark, field, fore);
        (_problems.ForeColor, _notes.ForeColor, _details.BackColor, _legend.ForeColor) = (_fail, _dim, field, fore);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_list == null || ClientSize.Width < 40) return;
        int S(int v) => LogicalToDeviceUnits(v);
        int w = ClientSize.Width, h = ClientSize.Height, bar = S(28), pad = S(8);
        _title.SetBounds(pad, 0, w - bar - pad, bar);
        _close.SetBounds(w - bar, 0, bar, bar);
        var inner = w - 2 * pad - SystemInformation.VerticalScrollBarWidth;
        foreach (var l in new[] { _headline, _acts, _lacks, _facts, _problems, _notes }) l.MaximumSize = new Size(inner, 0);
        _links.MaximumSize = new Size(inner, 0);
        _legend.Size = new Size(inner, S(30));
        foreach (var b in new[] { _run, _add }) b.Size = new Size(S(110), S(24));
        var rows = _order.Length > 0;
        _list.Visible = _details.Visible = rows;
        var foot = rows ? S(82) : 0;
        var wanted = _content.Controls.Cast<Control>().Where(c => c.Visible).Sum(c => c.GetPreferredSize(new Size(inner, 0)).Height + c.Margin.Vertical) + S(6);
        // What there is to say, but always room for a handful of members; it scrolls if there is more.
        var top = rows ? Math.Min(wanted, Math.Max(h - bar - foot - S(150), S(90))) : h - bar;
        _content.SetBounds(pad, bar, w - pad, Math.Max(top, 0));
        _list.SetBounds(0, bar + top, w, Math.Max(h - bar - top - foot, 0));
        _details.SetBounds(0, h - foot, w, foot);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var line = new Pen(Color.FromArgb(90, 128, 128, 128));
        e.Graphics.DrawLine(line, 0, 0, 0, Height); // apart from the view
    }

    /// <summary>A quiet button in the window's own colours.</summary>
    private sealed class FlatButton : Button
    {
        public FlatButton(string text)
        {
            Text = text;
            Font = Plain;
            FlatStyle = FlatStyle.Flat;
            UseMnemonic = false;
            Margin = new Padding(0, 0, 0, 8);
        }

        public void Dress(bool dark, Color back, Color fore)
        {
            BackColor = Text.Length > 1 ? dark ? Color.FromArgb(75, 88, 110) : Color.FromArgb(225, 232, 240) : back;
            ForeColor = fore;
            FlatAppearance.BorderColor = dark ? Color.FromArgb(110, 125, 150) : Color.FromArgb(170, 185, 200);
            FlatAppearance.BorderSize = Text.Length > 1 ? 1 : 0;
        }
    }

    /// <summary>What the colours stand for.</summary>
    private sealed class LegendBar : Control
    {
        public LegendBar() => (DoubleBuffered, Margin) = (true, new Padding(0, 2, 0, 6));

        /// <summary>Some members are grey: say what that means.</summary>
        public bool Unchecked { get; set; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var map = FrameDrawing.UseColours;
            float bar = Width * (Unchecked ? 0.62f : 0.82f), step = bar / 10, high = Height * 0.4f, over = bar + 0.05f * Width;
            for (var i = Unchecked ? 0 : 1; i < 12; i++)
            {
                var c = map.BandColor(i);
                using var fill = new SolidBrush(Color.FromArgb(c.R, c.G, c.B));
                // Red for over the limit stands a little apart, and so does grey.
                e.Graphics.FillRectangle(fill, i == 0 ? Width * 0.8f : i == 11 ? over : (i - 1) * step, 0, i == 0 ? Width * 0.2f : i == 11 ? Width * 0.1f : step + 0.5f, high);
            }
            using var ink = new SolidBrush(ForeColor);
            void Say(string text, float x, float align) { var s = e.Graphics.MeasureString(text, Font); e.Graphics.DrawString(text, Font, ink, Math.Clamp(x - align * s.Width, 0, Width - s.Width), high); }
            Say("0%", 0, 0);
            Say("50%", bar / 2, 0.5f);
            Say("100%", bar, 0.9f);
            Say("over", over, 0);
            if (Unchecked) Say("unchecked", Width, 1);
        }
    }

    /// <summary>A long list of members, drawn row by row as it is looked at.</summary>
    private sealed class RowList : ListView
    {
        private static readonly double[] Shares = { 0.36, 0.40, 0.24 };

        public Func<int, (string Name, string Section, string Use, Color? Colour)>? Row { get; set; }
        public event Action<int>? Chosen;

        public RowList()
        {
            (View, FullRowSelect, MultiSelect, HideSelection, HeaderStyle, BorderStyle, VirtualMode, DoubleBuffered) = (View.Details, true, false, false, ColumnHeaderStyle.None, BorderStyle.None, true, true);
            foreach (var _ in Shares) Columns.Add("");
            Columns[2].TextAlign = HorizontalAlignment.Right;
            RetrieveVirtualItem += (_, e) =>
            {
                var r = Row!(e.ItemIndex);
                e.Item = new ListViewItem(new[] { r.Name, r.Section, r.Use }) { ForeColor = r.Colour ?? ForeColor, BackColor = BackColor };
            };
            // Once for each click or arrow key, also on the row that is chosen already.
            ItemSelectionChanged += (_, e) => { if (e.IsSelected) Chosen?.Invoke(e.ItemIndex); };
        }

        public int Count { get => VirtualListSize; set { SelectedIndices.Clear(); VirtualListSize = value; Invalidate(); } }

        public void Choose(int row)
        {
            SelectedIndices.Clear();
            SelectedIndices.Add(row);
            EnsureVisible(row);
        }

        public void Dress(bool dark, Color back, Color fore) => (BackColor, ForeColor) = (back, fore);

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Columns.Count < Shares.Length) return;
            var room = ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
            for (var i = 0; i < Shares.Length; i++) Columns[i].Width = Math.Max((int)(Shares[i] * room), 10);
        }
    }
}

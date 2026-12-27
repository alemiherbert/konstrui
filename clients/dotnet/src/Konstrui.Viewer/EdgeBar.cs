using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Konstrui.Viewer;

/// <summary>The colours of the strips around the view, light as Revit's own or dark.</summary>
internal sealed record EdgeColours(Color Track, Color Line, Color Mark, Color Lit, Color LitCell, Color Corner)
{
    public static EdgeColours Light { get; } = new(Grey(233), Grey(218), Grey(140), Grey(105), Grey(218), Grey(238));
    public static EdgeColours Dark { get; } = new(Color.FromArgb(50, 58, 71), Color.FromArgb(68, 78, 95), Color.FromArgb(134, 146, 165), Color.FromArgb(178, 189, 206), Color.FromArgb(68, 78, 95), Color.FromArgb(56, 65, 79));

    private static Color Grey(int g) => Color.FromArgb(g, g, g);
}

/// <summary>
/// A scroll bar like those along Revit's views. A view has no end to scroll to, so the thumb rests in
/// the middle: it reaches one and a half views either way, stays where it is put, and goes back to the
/// middle when the view is moved by other means.
/// </summary>
internal sealed class EdgeBar : Control
{
    private enum Part { None, Less, Before, Thumb, After, More }

    private const double Reach = 1.5;
    private readonly bool _upright;
    private readonly System.Windows.Forms.Timer _repeat = new();
    private Part _over, _held;
    private double _at;   // how far the view was moved with this bar, pixels
    private int _grip;    // where on the thumb it was taken

    public EdgeBar(bool upright)
    {
        _upright = upright;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        _repeat.Tick += (_, _) =>
        {
            _repeat.Interval = 50;
            Step();
        };
    }

    /// <summary>How wide such a bar is on this screen.</summary>
    public static int Thickness => SystemInformation.VerticalScrollBarWidth;

    /// <summary>The length of the view beside it, pixels.</summary>
    public int View { get; set; } = 1;

    public EdgeColours Colours { get; set; } = EdgeColours.Light;

    /// <summary>The view is to show what lies this many pixels further on.</summary>
    public event Action<double>? Moved;

    public bool InMiddle => _at == 0;

    /// <summary>The view was moved by other means: from here on, this is the middle.</summary>
    public void Rest()
    {
        if (_held == Part.Thumb || _at == 0) return;
        _at = 0;
        Invalidate();
    }

    private int Length => _upright ? Height : Width;
    private float Unit => Thickness / 26f; // drawn from Revit's at 150 %, where it is 26 wide
    private int Travel => Math.Max(Length - 3 * Thickness, 1);
    private int ThumbAt => Thickness + (int)Math.Round(Travel * (_at / (2 * Reach * View) + 0.5));

    private Part PartAt(Point p)
    {
        if (!ClientRectangle.Contains(p)) return Part.None;
        var x = _upright ? p.Y : p.X;
        if (x < Thickness) return Part.Less;
        if (x >= Length - Thickness) return Part.More;
        return x < ThumbAt ? Part.Before : x >= ThumbAt + Thickness ? Part.After : Part.Thumb;
    }

    private void MoveTo(double at)
    {
        at = Math.Clamp(at, -Reach * View, Reach * View);
        var by = at - _at;
        if (by == 0) return;
        _at = at;
        Invalidate();
        Update(); // now, not when the view has been drawn
        Moved?.Invoke(by);
    }

    /// <summary>One step of an arrow or of the space beside the thumb, as long as the mouse is still on it.</summary>
    private void Step()
    {
        if (PartAt(PointToClient(MousePosition)) != _held) return;
        MoveBy(_held);
    }

    private void MoveBy(Part part) => MoveTo(_at + part switch
    {
        Part.Less => -View * ArrowStep, Part.More => View * ArrowStep, Part.Before => -View * PageStep, Part.After => View * PageStep, _ => 0,
    });

    // Of the view's length, as measured in Revit 2025.
    private const double ArrowStep = 0.12, PageStep = 1;

    /// <summary>Tests only: one press on an arrow, or on the space beside the thumb.</summary>
    public void Press(bool on, bool page) => MoveBy(page ? on ? Part.After : Part.Before : on ? Part.More : Part.Less);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _held = PartAt(e.Location);
        if (_held == Part.Thumb) _grip = (_upright ? e.Y : e.X) - ThumbAt;
        else
        {
            MoveBy(_held);
            _repeat.Interval = 400;
            _repeat.Start();
        }
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_held == Part.Thumb)
        {
            MoveTo((((_upright ? e.Y : e.X) - _grip - Thickness) / (double)Travel - 0.5) * 2 * Reach * View);
            return;
        }
        var over = PartAt(e.Location);
        if (over == _over) return;
        _over = over;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        LetGo();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) LetGo(); // the button came up somewhere else
    }

    private void LetGo()
    {
        _repeat.Stop();
        if (_held == Part.None) return;
        _held = Part.None;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _over = Part.None;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Colours.Track);
        if (!_upright)
        {
            // Drawn as if it stood upright, then laid on its side: up becomes left.
            g.Transform = new Matrix(0, 1, 1, 0, 0, 0);
        }
        int wide = Thickness, thin = Math.Max((int)Math.Round(Unit), 1);
        Part lit = _held != Part.None ? _held : _over;
        using var line = new SolidBrush(Colours.Line);
        using var cell = new SolidBrush(Colours.LitCell);
        if (lit == Part.Less) g.FillRectangle(cell, 0, 0, wide, wide);
        if (lit == Part.More) g.FillRectangle(cell, 0, Length - wide, wide, wide);
        g.FillRectangle(line, 0, wide - 2 * thin, wide, 2 * thin);
        g.FillRectangle(line, 0, Length - wide, wide, 2 * thin);

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        void Chevron(float middle, int way, bool on)
        {
            using var pen = new Pen(on ? Colours.Lit : Colours.Mark, 2.4f * Unit);
            var x = wide / 2f;
            g.DrawLines(pen, new[] { new PointF(x - 5.6f * Unit, middle - way * 2.8f * Unit), new PointF(x, middle + way * 2.8f * Unit), new PointF(x + 5.6f * Unit, middle - way * 2.8f * Unit) });
        }
        Chevron(12.6f * Unit, -1, lit == Part.Less);
        Chevron(Length - 12.6f * Unit, 1, lit == Part.More);

        using var thumb = new SolidBrush(lit == Part.Thumb ? Colours.Lit : Colours.Mark);
        using var pill = new GraphicsPath();
        float round = 12 * Unit, left = (wide - round) / 2, top = ThumbAt;
        pill.AddArc(left, top, round, round, 180, 180);
        pill.AddArc(left, top + wide - round, round, round, 0, 180);
        pill.CloseFigure();
        g.FillPath(thumb, pill);
    }
}

/// <summary>The corner between the two bars, with its three dots.</summary>
internal sealed class EdgeCorner : Control
{
    public EdgeCorner()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
    }

    public EdgeColours Colours { get; set; } = EdgeColours.Light;

    protected override void OnPaint(PaintEventArgs e)
    {
        var unit = EdgeBar.Thickness / 26f;
        e.Graphics.Clear(Colours.Corner);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var dot = new SolidBrush(Colours.Mark);
        foreach (var (x, y) in new[] { (19.5f, 13f), (13f, 19.5f), (19.5f, 19.5f) }) e.Graphics.FillRectangle(dot, (x - 1.8f) * unit, (y - 1.8f) * unit, 3.6f * unit, 3.6f * unit);
    }
}

using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Konstrui.Analysis;
using Konstrui.Display;
using Konstrui.Render;
using Konstrui.Scene;
using SharpGen.Runtime;

namespace Konstrui.Viewer;

/// <summary>
/// Konstrui's 3D window. Everything on the graphics card is created, used and released on this
/// window's own thread. The models it shows are kept in memory so a lost graphics device (driver
/// update, sleep, a hung card) can be rebuilt without asking Revit again.
/// </summary>
internal sealed class ViewerForm : Form
{
    private enum Results { None, Sway, Engine, Frame }

    private readonly RenderPanel _panel = new() { Dock = DockStyle.Fill };
    private readonly ToolStrip _tools = new() { GripStyle = ToolStripGripStyle.Hidden };
    private readonly StatusStrip _status = new();
    private readonly ToolStripStatusLabel _adapterLabel = new(), _fpsLabel = new(), _countLabel = new(), _memLabel = new();
    private readonly ToolStripStatusLabel _messageLabel = new() { Spring = true, TextAlign = System.Drawing.ContentAlignment.MiddleLeft };
    private readonly ToolStripButton _building, _analytical, _ghost, _play, _colour, _place;
    private readonly ToolStripLabel _info = new() { Alignment = ToolStripItemAlignment.Right, Overflow = ToolStripItemOverflow.Never, Visible = false, AutoSize = false, TextAlign = System.Drawing.ContentAlignment.MiddleRight };
    private readonly ToolStripButton _check;
    private const string CheckTip = "Moves the analytical model on the graphics card and checks every point against the same sum done on the processor.";
    private bool _layingOut, _stripWaits;
    private readonly ToolStripLabel _scaleLabel = new("Scale");
    private readonly ToolStripButton _reload;
    private IntPtr _box;      // the tab's inside, or zero as a separate window
    private bool _hidden;     // another tab covers this one
    private int _windowStyle; // to go back to a separate window
    private long _messageUntil;
    private static readonly float[] ScaleSteps = { 0.25f, 0.5f, 1f, 2f, 5f, 10f, 20f };
    private readonly Choice _results = new("None", "Sway test (made up, on this model)", "Engine modes (test building)", "Analysis (this model)");
    private readonly Choice _shape = new();
    private readonly Choice _scale = new(ScaleSteps.Select(s => $"\u00D7 {s:0.##}").ToArray());

    // Around the view when it is a tab, as around Revit's: a bar at the right, and one in the strip below.
    private readonly EdgeBar _down = new(upright: true) { Dock = DockStyle.Right, Visible = false }, _across = new(upright: false);
    private readonly EdgeCorner _corner = new();
    private readonly Panel _strip = new() { Dock = DockStyle.Bottom, Visible = false };
    private (Vector3, float, float, float, float) _scrolledTo; // where the bars left the camera

    // Graphics card (this thread only).
    private GpuDevice? _gpu;
    private SceneRenderer? _renderer;
    private SwapChainTarget? _target;
    private GpuScene? _scene;
    private GpuAnalysis? _analysis;
    private int _lostDevices;
    private readonly HashSet<string> _failedCards; // cards that would not start or kept stopping

    // What is shown, kept in memory.
    private ViewerModel? _snapshot;
    private AnalysisLayer? _layer;
    private ResultPlayer? _player;
    private Results _source;
    private CancellationTokenSource? _engineRun;

    // The analysis of the frame on show.
    private readonly AnalysisPanel _side;
    private readonly ToolStripButton _analyse;
    private FrameResults? _frame;
    private DrawnFrame? _shownFrame;
    private CancellationTokenSource? _frameRun;
    private bool _aside; // the building was put aside to show the frame

    private readonly OrbitCamera _camera = NewCamera();
    private readonly DrawSettings _settings = new();
    private readonly Stopwatch _clock = new();
    private bool _dirty = true;
    private FrameStats _last;
    private int _frames;
    private long _drawn;
    private readonly Stopwatch _fpsClock = Stopwatch.StartNew();
    private Point _mouse;
    private MouseButtons _drag;

    // The view cube, and the smooth turn a click on it starts.
    private readonly ViewCube _cube = new() { LetterOutlines = CubeLabels.LetterOutlines };
    private readonly List<OverlayVertex> _cubeCorners = new();
    private readonly CubeMenu _cubeMenu;
    private OverlayRenderer? _overlay;
    private CubeSpot _over, _pressed;
    private bool _nearCube, _turned;
    private float _awake;           // 0 while the mouse is elsewhere, 1 when the cube has come to full strength
    private long _awakeAt;
    private Point _pressedAt;
    private OrbitCamera _home = NewCamera();
    private CameraMove? _move;
    private readonly Stopwatch _moveClock = new();
    private SceneBounds _layerBounds = SceneBounds.Empty;

    /// <param name="link">The link to Revit; null when opened without it.</param>
    /// <param name="avoid">Graphics cards not to use, because the window crashed on them.</param>
    public ViewerForm(RevitLink? link, ViewerLook look, IEnumerable<string> avoid)
    {
        Link = link;
        _failedCards = new HashSet<string>(avoid);
        Icon = CubeIcon();
        Text = "Konstrui 3D";
        Width = 1280;
        Height = 820;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;

        ToolStripButton Button(string text, string tip, EventHandler click, bool toggle = false, bool on = false)
        {
            var b = new ToolStripButton(text) { ToolTipText = tip, CheckOnClick = toggle, Checked = on, DisplayStyle = ToolStripItemDisplayStyle.Text };
            b.Click += click;
            _tools.Items.Add(b);
            return b;
        }

        _reload = Button("Reload from Revit", "Reads the active 3D view and the analytical model again.", (_, _) => Reload());
        Button("Fit", "Shows the whole model (F).", (_, _) => Fit());
        _tools.Items.Add(new ToolStripSeparator());
        _building = Button("Building", "Shows the Revit model.", (_, _) => { _settings.ShowBuilding = _building!.Checked; Redraw(); }, true, true);
        _analytical = Button("Analytical", "Shows the analytical model.", (_, _) => { _settings.ShowAnalysisLines = _settings.ShowAnalysisSurfaces = _analytical!.Checked; Redraw(); }, true, true);
        _ghost = Button("See through", "Makes the building see-through so the analytical model shows inside it.", (_, _) => { _settings.Ghost = _ghost!.Checked ? 0.25f : 1f; Redraw(); }, true);
        _tools.Items.Add(new ToolStripSeparator());
        _analyse = Button("Analyse", "Works out the forces in the analytical model under Revit's loads, and how hard each steel member works.", (_, _) => AskToAnalyse());
        _tools.Items.Add(new ToolStripLabel("Results"));
        _results.SelectedIndex = 0;
        _results.SelectedIndexChanged += (_, _) => ChooseResults((Results)_results.SelectedIndex);
        _tools.Items.Add(_results);
        _shape.SelectedIndexChanged += (_, _) =>
        {
            if (_player == null || _shape.SelectedIndex < 0) return;
            if (_source == Results.Frame) PlaySet(_shape.SelectedIndex); // each result of a frame is a set of its own, with its own scale
            else _player.ShapeInSet = _shape.SelectedIndex;
            Redraw();
        };
        _tools.Items.Add(_shape);
        _tools.Items.Add(_scaleLabel);
        _scale.SelectedIndex = Array.IndexOf(ScaleSteps, 1f);
        _scale.SelectedIndexChanged += (_, _) => ApplyScale();
        _tools.Items.Add(_scale);
        _play = Button("Pause", "Plays or pauses the movement (Space).", (_, _) => TogglePlay());
        _check = new ToolStripButton("Check card") { Alignment = ToolStripItemAlignment.Right, DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = CheckTip };
        _check.Click += (_, _) => CheckCard();
        _tools.Items.Add(_check);
        _colour = Button("Colour by movement", "Colours the analytical model by how far each point moves.", (_, _) => { Colour(); Redraw(); }, true);

        _place = new ToolStripButton("Separate window") { Alignment = ToolStripItemAlignment.Right, Overflow = ToolStripItemOverflow.Never, DisplayStyle = ToolStripItemDisplayStyle.Text,
            ToolTipText = "Changes between a tab beside Revit's views and a separate window." };
        _place.Click += (_, _) => Link?.SwitchPlace();
        _place.Available = _reload.Available = Link != null;
        _tools.Items.Add(_place);
        _tools.Items.Add(_info);

        _status.Items.AddRange(new ToolStripItem[] { _messageLabel, _countLabel, _memLabel, _fpsLabel, _adapterLabel });
        Controls.Add(_panel);
        Controls.Add(_down);
        _side = new AnalysisPanel(inRevit: link != null) { Dock = DockStyle.Right, Visible = false };
        _side.Width = LogicalToDeviceUnits(310);
        _side.Run += AskToAnalyse;
        _side.OpenInRevit += command => Link?.Open(command);
        _side.AddLoads += AddLoads;
        _side.Picked += Pick;
        Controls.Add(_side); // beyond the bar at the right, which belongs to the view
        _strip.Controls.Add(_across);
        _strip.Controls.Add(_corner);
        Controls.Add(_strip);
        Controls.Add(_tools);
        Controls.Add(_status);
        UpdateResultControls();
        Dress(look);
        _cubeMenu = new CubeMenu(_panel, DrawIfNeeded)
        {
            Camera = _camera, Cube = _cube, GoHome = GoHome, SetHome = () => _home = _camera.Copy(),
            LookAlong = (yaw, pitch) =>
            {
                var view = _camera.Copy();
                (view.Yaw, view.Pitch, view.Roll) = ((float)yaw, (float)pitch, 0);
                TurnTo(view);
            },
            Help = () => Link?.Help(),
        };

        _panel.HandleCreated += (_, _) =>
        {
            // A model that arrived before the window was shown is uploaded now.
            if (_gpu == null && EnsureGpu() && _snapshot != null) { UploadBuilding(); BuildAnalysis(); FitAllRound(); }
        };
        _panel.Paint += (_, _) => Redraw();
        _panel.Resize += (_, _) => OnPanelResize();
        _panel.MouseDown += OnMouseDown;
        _panel.MouseUp += OnMouseUp;
        _panel.MouseMove += OnMouseMove;
        _panel.MouseLeave += (_, _) => PointAt(default, false);
        _panel.MouseCaptureChanged += (_, _) => { if (!_panel.Capture) StopDragging(); }; // the button came up somewhere else
        _panel.MouseWheel += OnMouseWheel;
        _panel.MouseEnter += (_, _) => { if (!_side.ContainsFocus) _panel.Focus(); }; // not while a number is being typed
        _down.Moved += by => MoveView(0, by);
        _across.Moved += by => MoveView(by, 0);
        _strip.Layout += (_, _) => LayOutStrip();
        // What is on it changed. Just after, not now: Windows ignores a new size given while it is laying out.
        _tools.LayoutCompleted += (_, _) =>
        {
            if (_layingOut || _stripWaits || !IsHandleCreated) return;
            _stripWaits = true;
            BeginInvoke(() => { _stripWaits = false; LayOutStrip(); });
        };
        foreach (var c in new[] { _results, _shape, _scale }) c.Draw = DrawIfNeeded;
        KeyDown += OnKeyDown;
        Application.Idle += OnIdle;
    }

    public RevitLink? Link { get; }

    // ---------- Messages from Revit ----------

    public void ShowOnTop()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    public void SetMessage(string message)
    {
        _messageLabel.Text = message;
        _messageUntil = Environment.TickCount64 + 10_000;
        UpdateInfo();
    }

    // ---------- A tab beside Revit's views, or a separate window ----------

    /// <summary>Moves the window into the tab: no frame of its own, controls along the bottom like Revit's view control bar.</summary>
    public void ShowInside(IntPtr box)
    {
        if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
        if (_box == IntPtr.Zero) _windowStyle = GetWindowLongW(Handle, GwlStyle);
        _box = box;
        _hidden = false;
        SetWindowLongW(Handle, GwlStyle, WsChild | WsClipChildren | WsClipSiblings | (Visible ? WsVisible : 0));
        SetWindowLongW(Handle, GwlExStyle, WsExControlParent | WsExNoParentNotify);
        if (SetParent(Handle, box) == IntPtr.Zero && Marshal.GetLastWin32Error() is var error and not 0)
        {
            // Stay a window of its own, and say so: Revit's side then takes the empty tab away.
            _box = IntPtr.Zero;
            SetWindowLongW(Handle, GwlStyle, _windowStyle);
            SetWindowLongW(Handle, GwlExStyle, WsExControlParent | WsExAppWindow);
            Link?.NotInside(new System.ComponentModel.Win32Exception(error).Message);
            return;
        }
        _tools.AutoSize = false;
        _tools.Dock = DockStyle.None;
        _strip.Height = _down.Width = EdgeBar.Thickness; // as thick as Revit's
        _strip.Controls.Add(_tools);
        _strip.Visible = _down.Visible = true;
        _status.Visible = false;
        _info.Visible = true;
        _place.Text = "Separate window";
        Compact(true);
        Stack();
        GetClientRect(box, out var r);
        FillBox(r.Right, r.Bottom);
        if (!Visible) Show();
        UpdateInfo();
        Redraw();
    }

    /// <summary>Shows as a window of its own.</summary>
    public void ShowSeparately()
    {
        var was = _box;
        _box = IntPtr.Zero;
        _hidden = false;
        _strip.Visible = _down.Visible = false;
        Controls.Add(_tools);
        Controls.SetChildIndex(_tools, Controls.IndexOf(_status)); // above the view, not over it
        _tools.AutoSize = true;
        _tools.Dock = DockStyle.Top;
        _status.Visible = true;
        _info.Visible = false;
        _place.Text = "Tab in Revit";
        Compact(false);
        Stack();
        if (was != IntPtr.Zero)
        {
            SetParent(Handle, IntPtr.Zero);
            SetWindowLongW(Handle, GwlStyle, _windowStyle | WsVisible);
            SetWindowLongW(Handle, GwlExStyle, WsExControlParent | WsExAppWindow);
            var area = Screen.FromHandle(was).WorkingArea; // the screen Revit is on
            SetWindowPos(Handle, IntPtr.Zero, area.X + (area.Width - 1280) / 2, area.Y + (area.Height - 820) / 2, 1280, 820, SwpNoZOrder | SwpFrameChanged | SwpShowWindow);
            Link?.Left();
        }
        if (!Visible) Show();
        Activate();
        Redraw();
    }

    // The size of the text under Revit's views, and Windows' usual one.
    private static readonly System.Drawing.Font SmallFont = new("Segoe UI", 8.25f), WindowFont = new("Segoe UI", 9f);

    /// <summary>In a tab everything shares one strip, so names are shorter. The tips say the rest.</summary>
    private void Compact(bool on)
    {
        _reload.Text = on ? "Reload" : "Reload from Revit";
        _colour.Text = on ? "Colour" : "Colour by movement";
        foreach (ToolStripItem i in _tools.Items) i.Margin = on ? Padding.Empty : new Padding(0, 1, 0, 2);
        _tools.Padding = on ? Padding.Empty : new Padding(0, 0, 1, 0);
        _tools.Font = on ? SmallFont : WindowFont;
    }

    /// <summary>In a tab: the buttons, then the bar across in the room that is left, then the corner. Without room for a bar there is none, as in Revit.</summary>
    private void LayOutStrip()
    {
        if (_tools.Parent != _strip || _layingOut) return;
        _layingOut = true;
        try
        {
            int high = _strip.ClientSize.Height, room = _strip.ClientSize.Width - high, least = 6 * high;
            // Added up here: Windows leaves out what does not fit at the moment.
            int Wanted() => _tools.Padding.Horizontal + _tools.Items.Cast<ToolStripItem>().Where(i => i.Available)
                .Sum(i => (i.AutoSize ? i.GetPreferredSize(Size.Empty).Width : i.Width) + i.Margin.Horizontal);
            var tall = _tools.GetPreferredSize(new Size(int.MaxValue, high)).Height; // Windows makes buttons taller than Revit's strip: centred on it, their text shows whole
            _info.Width = TextRenderer.MeasureText("9,999,999 triangles, 99,999 lines   999 fps", _info.Font).Width; // the same whatever it says, so the bar stays put
            _info.Available = true;
            var wanted = Wanted();
            if (wanted + least > room)
            {
                _info.Available = false; // all it says is in the tip of "Check card" too
                wanted = Wanted();
            }
            var bar = room - wanted >= least;
            _tools.SetBounds(0, (high - tall) / 2 - 1, bar ? wanted : room, tall); // the text sits a little low in Windows' buttons
            _across.Visible = bar;
            _across.SetBounds(wanted, 0, Math.Max(room - wanted, 0), high);
            _corner.SetBounds(room, 0, high, high);
        }
        finally { _layingOut = false; }
    }

    /// <summary>What takes its place first: the buttons and the strip run over the whole width, then the panel, then the view's own bar. Windows changes the order as things come and go.</summary>
    private void Stack()
    {
        var order = new Control[] { _panel, _down, _side };
        for (var i = 0; i < order.Length; i++) Controls.SetChildIndex(order[i], i);
    }

    /// <summary>The bars move the view as they are moved.</summary>
    private void MoveView(double across, double down)
    {
        _move = null;
        _camera.Pan((float)-across, (float)-down, Math.Max(_panel.ClientSize.Height, 1));
        _scrolledTo = Where();
        Redraw();
    }

    private (Vector3, float, float, float, float) Where() => (_camera.Target, _camera.Distance, _camera.Yaw, _camera.Pitch, _camera.Roll);

    /// <summary>The tab changed size.</summary>
    public void FillBox(int width, int height)
    {
        if (_box == IntPtr.Zero || width <= 0 || height <= 0) return;
        SetWindowPos(Handle, IntPtr.Zero, 0, 0, width, height, SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        Redraw();
    }

    /// <summary>Another tab covers this one (no drawing until it shows again).</summary>
    public void SetHidden(bool hidden)
    {
        _hidden = hidden && _box != IntPtr.Zero;
        Redraw();
    }

    /// <summary>In a tab there is no status bar: the strip shows the latest message, then size and speed. The rest is in its tip.</summary>
    private void UpdateInfo()
    {
        if (_box == IntPtr.Zero) return;
        var message = _messageLabel.Text ?? "";
        var all = string.Join(Environment.NewLine, new[] { message, _countLabel.Text, _memLabel.Text, _fpsLabel.Text, _adapterLabel.Text }.Where(s => !string.IsNullOrEmpty(s)));
        _info.ToolTipText = all;
        _check.ToolTipText = CheckTip + Environment.NewLine + Environment.NewLine + all;
        if (!_info.Available) return;
        var text = message.Length > 0 && Environment.TickCount64 < _messageUntil ? message : $"{_countLabel.Text}   {_fpsLabel.Text}";
        var shown = text;
        while (shown.Length > 1 && TextRenderer.MeasureText(shown, _info.Font).Width > _info.Width) shown = text[..(shown.Length - 2)] + "\u2026";
        if (_info.Text != shown) _info.Text = shown;
    }

    /// <summary>Revit's background and theme.</summary>
    private void Dress(ViewerLook look)
    {
        _settings.Background = new Vortice.Mathematics.Color4(look.R / 255f, look.G / 255f, look.B / 255f, 1f);
        // Lines are dark blue; on a dark background they would not show.
        if (0.299 * look.R + 0.587 * look.G + 0.114 * look.B < 110) _settings.LineColor = new Vector4(0.75f, 0.82f, 0.95f, 1f);
        var back = look.Dark ? System.Drawing.Color.FromArgb(59, 68, 83) : System.Drawing.Color.FromArgb(245, 245, 245);
        var fore = look.Dark ? System.Drawing.Color.FromArgb(235, 235, 235) : System.Drawing.Color.FromArgb(30, 30, 30);
        _down.Colours = _across.Colours = _corner.Colours = look.Dark ? EdgeColours.Dark : EdgeColours.Light;
        _strip.BackColor = back;
        _side.Dress(look.Dark, back, fore);
        foreach (var strip in new ToolStrip[] { _tools, _status })
        {
            strip.Renderer = new FlatRenderer(new FlatColours(back, look.Dark)) { RoundedEdges = false };
            strip.BackColor = back;
            strip.ForeColor = fore;
            foreach (ToolStripItem i in strip.Items)
            {
                i.ForeColor = fore;
            }
        }
    }

    private sealed class FlatRenderer(ProfessionalColorTable colours) : ToolStripProfessionalRenderer(colours)
    {
        /// <summary>A button that is on, or under the mouse: marked inside the part of it that shows.</summary>
        protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
        {
            if (e.Item is not ToolStripButton { Enabled: true } b || !(b.Checked || b.Selected || b.Pressed)) return;
            var high = e.ToolStrip?.Parent is Panel strip ? Math.Min(strip.ClientSize.Height, b.Height) : b.Height;
            var r = new Rectangle(0, (b.Height - high) / 2 + 2, b.Width - 1, high - 4);
            using var fill = new SolidBrush(b.Checked || b.Pressed ? ColorTable.ButtonCheckedHighlight : System.Drawing.Color.FromArgb(120, ColorTable.ButtonCheckedHighlight));
            e.Graphics.FillRectangle(fill, r);
            if (!b.Checked) return;
            using var edge = new Pen(System.Drawing.SystemColors.Highlight);
            e.Graphics.DrawRectangle(edge, r);
        }
    }

    private sealed class FlatColours(System.Drawing.Color back, bool dark) : ProfessionalColorTable
    {
        private readonly System.Drawing.Color _on = dark ? System.Drawing.Color.FromArgb(85, 105, 135) : System.Drawing.Color.FromArgb(204, 228, 247);
        public override System.Drawing.Color ToolStripGradientBegin => back;
        public override System.Drawing.Color ToolStripGradientMiddle => back;
        public override System.Drawing.Color ToolStripGradientEnd => back;
        public override System.Drawing.Color ToolStripBorder => back;
        public override System.Drawing.Color StatusStripGradientBegin => back;
        public override System.Drawing.Color StatusStripGradientEnd => back;
        public override System.Drawing.Color OverflowButtonGradientBegin => back;
        public override System.Drawing.Color OverflowButtonGradientMiddle => back;
        public override System.Drawing.Color OverflowButtonGradientEnd => back;
        // The first three are used when Windows' own colours are on, the rest when not.
        public override System.Drawing.Color ButtonCheckedHighlight => _on;
        public override System.Drawing.Color ButtonSelectedHighlight => _on;
        public override System.Drawing.Color ButtonPressedHighlight => _on;
        public override System.Drawing.Color ButtonCheckedGradientBegin => _on;
        public override System.Drawing.Color ButtonCheckedGradientMiddle => _on;
        public override System.Drawing.Color ButtonCheckedGradientEnd => _on;
        public override System.Drawing.Color ButtonSelectedGradientBegin => _on;
        public override System.Drawing.Color ButtonSelectedGradientMiddle => _on;
        public override System.Drawing.Color ButtonSelectedGradientEnd => _on;
    }

    public void ReadFailed(string message)
    {
        SetMessage(message);
        if (_snapshot == null && _box == IntPtr.Zero) MessageBox.Show(this, message, "Konstrui 3D", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    public void ShowModel(ViewerModel snapshot)
    {
        var first = _snapshot == null;
        _snapshot = snapshot;
        Text = snapshot.File.Length > 0 ? $"{snapshot.File} - Konstrui 3D: {snapshot.Title}" : $"Konstrui 3D: {snapshot.Title}"; // as Revit titles its own
        _cubeMenu.Views = snapshot.Views;
        _frameRun?.Cancel();
        (_frame, _shownFrame) = (null, null); // of the model as it was
        if (_source is Results.Engine or Results.Frame) _results.SelectedIndex = 0;
        _side.ShowStale("The model was read again. Press Analyse to work it out as it is now.");
        if (!EnsureGpu()) return;
        UploadBuilding();
        BuildAnalysis();
        if (snapshot.View is { } view)
        {
            _cube.TrueNorth = (float)view.TrueNorth;
            if (first)
            {
                // Look at it as Revit's own view does. That is also where the house on the cube leads.
                (_camera.Yaw, _camera.Pitch, _camera.Parallel) = ((float)view.Yaw, (float)view.Pitch, view.Parallel);
                _home = _camera.Copy();
            }
        }
        if (first) FitAllRound();
        SetMessage($"Read in {snapshot.Took.TotalSeconds:0.0} s. {snapshot.Notes}".Trim());
        Redraw();
    }

    // ---------- Graphics card ----------

    private bool EnsureGpu()
    {
        if (_gpu != null) return true;
        if (!_panel.IsHandleCreated) return false;
        while (true)
        {
            try
            {
                _gpu = GpuDevice.Create(Environment.GetEnvironmentVariable("KONSTRUI_GPU"), avoid: _failedCards);
                _renderer = new SceneRenderer(_gpu);
                _overlay = new OverlayRenderer(_gpu, _renderer.Pipeline);
                _overlay.SetLabels(CubeLabels.Pixels, CubeLabels.Width, CubeLabels.Height);
                // Smoothing makes the software renderer up to three times slower, so it goes without.
                _target = new SwapChainTarget(_gpu, _panel.Handle, _panel.ClientSize.Width, _panel.ClientSize.Height, _gpu.Adapter.IsSoftware ? 1 : 4);
                _adapterLabel.Text = AdapterChoice.Describe(_gpu.Adapter, _gpu.SharesMemory) + (_target.Samples > 1 ? $", {_target.Samples}× smoothing" : "");
                Link?.Card(_gpu.Adapter.Description);
                return true;
            }
            catch (Exception ex) when (ex is SharpGenException or InvalidOperationException or NotSupportedException)
            {
                // Try the next card, and the software renderer last.
                var failed = _gpu?.Adapter;
                ReleaseGpu();
                if (failed is { IsSoftware: false } && _failedCards.Add(failed.Description)) continue;
                SetMessage("Konstrui could not start Direct3D 11 on this computer: " + ex.Message);
                return false;
            }
        }
    }

    private void ReleaseGpu()
    {
        _analysis?.Dispose(); _analysis = null;
        _scene?.Dispose(); _scene = null;
        _target?.Dispose(); _target = null;
        _overlay?.Dispose(); _overlay = null;
        _renderer?.Dispose(); _renderer = null;
        _gpu?.Dispose(); _gpu = null;
    }

    private void UploadBuilding()
    {
        _scene?.Dispose();
        _scene = null;
        if (_gpu == null || _snapshot == null || _snapshot.Scene.Static.TriangleCount == 0 && _snapshot.Scene.Definitions.Count == 0) { UpdateCounts(); return; }
        try { _scene = new GpuScene(_gpu, _snapshot.Scene); }
        catch (Exception ex) when (ex is InsufficientGraphicsMemoryException or OutOfMemoryException or SharpGenException)
        {
            SetMessage("The building does not fit on the graphics card: " + ex.Message);
        }
        UpdateCounts();
    }

    private void UploadAnalysis()
    {
        _analysis?.Dispose();
        _analysis = null;
        if (_gpu == null || _layer == null || _layer.NodeCount == 0) { UpdateCounts(); return; }
        try { _analysis = new GpuAnalysis(_gpu, _layer); Mark(_marked); }
        catch (Exception ex) when (ex is InsufficientGraphicsMemoryException or OutOfMemoryException or SharpGenException)
        {
            SetMessage(ex.Message);
        }
        UpdateCounts();
    }

    /// <summary>The device was lost: make a new one and upload everything again from memory.</summary>
    private void RecoverDevice(string why)
    {
        Link?.Busy(true); // uploading everything again can take seconds
        try { Recover(why); }
        finally { Link?.Busy(false); }
    }

    private void Recover(string why)
    {
        ViewerLog.Write($"graphics card reset ({why}): {_gpu?.Adapter.Description}");
        var card = _gpu?.Adapter;
        ReleaseGpu();
        if (++_lostDevices > 3)
        {
            if (card is not { IsSoftware: false } || !_failedCards.Add(card.Description))
            {
                SetMessage($"The graphics card stopped responding {_lostDevices} times ({why}). Close and reopen the window to try again.");
                return;
            }
            _lostDevices = 0; // give up on this card and carry on with the next one
        }
        if (!EnsureGpu()) return;
        UploadBuilding();
        UploadAnalysis();
        SetMessage($"The graphics card was reset ({why}); the window recovered.");
        Redraw();
    }

    // ---------- Results ----------

    private void ChooseResults(Results source)
    {
        _engineRun?.Cancel();
        _source = source;
        if (source != Results.Frame && _aside) (_aside, _building.Checked, _settings.ShowBuilding) = (false, true, true);
        if (source == Results.Engine) { RunEngine(); return; }
        if (source == Results.Frame && _shownFrame == null) { AskToAnalyse(); return; }
        BuildAnalysis();
        Redraw();
    }

    private void BuildAnalysis()
    {
        if (_source == Results.Engine) return;
        if (_source == Results.Frame) { ShowFrame(); return; }
        var mesh = _snapshot?.Analytical;
        if (mesh == null) { SetLayer(null); return; }
        var origin = _snapshot!.Scene.Origin;
        IReadOnlyList<ShapeSetInput>? sets = null;
        if (_source == Results.Sway && mesh.NodeCount > 0)
        {
            var (x, y) = TestShapes.Sway(mesh);
            sets = new[] { new ShapeSetInput("Sway test", ShapeKind.Mode, new[] { x, y }) };
        }
        SetLayer(AnalysisLayer.Build(mesh, origin, sets, ShapeBudget()), "Sway along x (test)", "Sway along y (test)");
        if (_source == Results.Sway && mesh.NodeCount == 0) SetMessage("This model has no analytical members or panels to move.");
    }

    private async void RunEngine()
    {
        var exe = EngineTest.FindEngine();
        if (exe == null)
        {
            SetMessage("Konstrui's engine was not found. Put konstrui-engine.exe next to the add-in, or set KONSTRUI_ENGINE_EXE to its path.");
            return;
        }
        using var run = new CancellationTokenSource();
        _engineRun = run;
        SetMessage("Konstrui's engine is working out the test building's modes…");
        try
        {
            var (mesh, modes) = await Task.Run(() => EngineTest.RunAsync(exe, run.Token), run.Token);
            if (run.IsCancellationRequested || IsDisposed || _source != Results.Engine) return;
            if (modes.Count == 0) { SetMessage("The engine found no modes."); return; }
            var set = new ShapeSetInput("Engine modes", ShapeKind.Mode, modes.Select(m => m.Shape).ToArray());
            SetLayer(AnalysisLayer.Build(mesh, SceneOrigin.Zero, new[] { set }, ShapeBudget()),
                modes.Select(m => $"Mode {m.Number}: {m.Period:0.000} s").ToArray());
            // The test building is not the Revit model: hide the Revit model and look at the test building.
            _building.Checked = _settings.ShowBuilding = false;
            Fit();
            SetMessage($"Engine modes of a generated 3 × 3 bay, 5 storey building ({mesh.TriangleCount:N0} shell triangles). Press Analyse to check your Revit frame.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!IsDisposed) SetMessage("The engine could not run: " + ex.Message);
        }
        finally
        {
            if (_engineRun == run) _engineRun = null;
        }
        Redraw();
    }

    // ---------- The frame's analysis ----------

    public void FrameChanged()
    {
        _frameRun?.Cancel();
        (_frame, _shownFrame) = (null, null);
        if (_source == Results.Frame) _results.SelectedIndex = 0;
        _side.ShowStale("The Revit file changed. Press Analyse to check the current frame.");
    }

    private void ShowSide()
    {
        _side.Visible = true;
        Stack();
    }

    /// <summary>Asks Revit for the frame as it is now, with its loads; it is worked out when it comes.</summary>
    private void AskToAnalyse()
    {
        ShowSide();
        if (Link == null) { _side.ShowProblem("Open this window from Revit to analyse a model."); return; }
        _frameRun?.Cancel();
        _side.ShowWorking("Waiting for Revit to be free\u2026");
        Link.Analyse();
    }

    /// <summary>Works out a frame from Revit. The engine is a program of its own, so the window goes on meanwhile.</summary>
    public async void Analyse(FrameInput frame)
    {
        ShowSide();
        _frameRun?.Cancel();
        using var run = new CancellationTokenSource();
        _frameRun = run;
        _side.ShowWorking("Starting\u2026");
        try
        {
            var amounts = _side.AmountsToAdd;
            var words = new Progress<string>(w => { if (_frameRun == run && !run.IsCancellationRequested && !IsDisposed) _side.ShowWorking(w); });
            var (results, drawn, lacks) = await Task.Run(async () =>
            {
                var r = await FrameAnalysis.RunAsync(frame, EngineTest.FindEngine() ?? "konstrui-engine.exe, beside the add-in", words, run.Token).ConfigureAwait(false);
                return (r, FrameDrawing.Of(r), UsualLoads.Describe(UsualLoads.For(r.Structure, amounts)));
            }, run.Token);
            if (run.IsCancellationRequested || IsDisposed) return;
            _frameRun = null;
            (_frame, _shownFrame) = (results, drawn);
            _side.ShowResults(results, lacks);
            if (_results.SelectedIndex == (int)Results.Frame) ChooseResults(Results.Frame);
            else _results.SelectedIndex = (int)Results.Frame;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (run.IsCancellationRequested || IsDisposed) return;
            if (ex is not FrameProblemException) ViewerLog.Write("analysing the frame: " + ex);
            (_frame, _shownFrame) = (null, null);
            _side.ShowProblem(ex is FrameProblemException ? ex.Message : "The analysis stopped: " + ex.Message);
            if (_source == Results.Frame) _results.SelectedIndex = 0;
        }
        finally { if (_frameRun == run) _frameRun = null; }
    }

    /// <summary>Draws the analysed frame in place of the model, coloured by how hard each member works.</summary>
    private void ShowFrame()
    {
        if (_shownFrame == null) return;
        if (_settings.ShowBuilding) (_aside, _building.Checked, _settings.ShowBuilding) = (true, false, false);
        SetLayer(AnalysisLayer.Build(_shownFrame.Mesh, _snapshot?.Scene.Origin ?? SceneOrigin.Zero, _shownFrame.Sets, ShapeBudget()), _shownFrame.Names.ToArray());
    }

    private void PlaySet(int set)
    {
        if (_layer == null) return;
        _player = new ResultPlayer(_layer, set) { AnimateStatic = true };
        _settings.ColorMap = _player.Set.Kind == ShapeKind.Values ? FrameDrawing.UseColours : new ColorMap(0, Math.Max(_player.Set.MaxMagnitude, 1e-6f), 12);
        Colour();
        ApplyScale();
        UpdateResultControls();
    }

    private void Colour() => _settings.ColorByMovement = _colour.Checked || _player?.Set.Kind == ShapeKind.Values;

    /// <summary>Has what the Revit file lacks drawn there. Revit then sends the frame again, and it is worked out with them.</summary>
    private void AddLoads()
    {
        if (_frame == null || Link == null) return;
        var loads = UsualLoads.For(_frame.Structure, _side.AmountsToAdd);
        _side.ShowWorking("Revit is drawing the loads\u2026");
        Link.DrawLoads(loads);
    }

    private int _marked = -1; // the member that stands out, or -1

    private void Mark(int member)
    {
        _marked = member;
        _analysis?.Mark(member < 0 || _layer == null ? null : _layer.TrianglesOf(member));
        Redraw();
    }

    /// <summary>A member picked in the list: selects it in Revit, and turns to it here.</summary>
    private void Pick(int member)
    {
        if (_frame == null || _snapshot == null) return;
        var m = _frame.Structure.Input.Members[member];
        if (_source == Results.Frame) Mark(member);
        Link?.Select(m.Physical != 0 ? m.Physical : m.Element);
        var o = _snapshot.Scene.Origin;
        var b = SceneBounds.Empty.With(o.ToScene(m.Start.X, m.Start.Y, m.Start.Z)).With(o.ToScene(m.End.X, m.End.Y, m.End.Z));
        var room = new Vector3(Math.Max(b.Radius, 2f)); // with what is around it
        var view = _camera.Copy();
        view.FitAllRound(new SceneBounds(b.Center - room, b.Center + room), _target?.Aspect ?? 1.5f);
        _move = new CameraMove(_camera, view);
        _moveClock.Restart();
        Redraw();
    }

    private long ShapeBudget() =>
        _gpu == null ? 256L << 20 : Math.Max(16L << 20, Math.Min(_gpu.Budget - (_scene?.Bytes ?? 0) - (_target?.Bytes ?? 0), _gpu.MaxShapeBytes));

    private void SetLayer(AnalysisLayer? layer, params string[] shapeNames)
    {
        _layer = layer;
        _marked = -1;
        _layerBounds = SceneBounds.Empty;
        foreach (var v in layer?.Vertices ?? Array.Empty<AnalysisVertex>()) _layerBounds = _layerBounds.With(v.Position);
        _player = layer is { Sets.Count: > 0 } ? new ResultPlayer(layer, 0) : null;
        _shape.Fill(Enumerable.Range(0, _source == Results.Frame ? layer!.Sets.Count : _player?.Set.ShapeCount ?? 0).Select(i => i < shapeNames.Length ? shapeNames[i] : $"Shape {i + 1}"));
        if (_player != null)
        {
            _settings.ColorMap = new ColorMap(0, Math.Max(_player.Set.MaxMagnitude, 1e-6f), 12);
            _shape.SelectedIndex = 0;
            ApplyScale();
            if (!_clock.IsRunning && _play.Text == "Pause") _clock.Start();
        }
        else _settings.ColorMap = null;
        Colour();
        foreach (var n in layer?.Notes ?? Array.Empty<string>()) SetMessage(n);
        UpdateResultControls();
        UploadAnalysis();
    }

    private void ApplyScale()
    {
        if (_player == null) return;
        var step = ScaleSteps[Math.Max(_scale.SelectedIndex, 0)];
        _player.Scale = _player.Set.SuggestedScale * step;
        Redraw();
    }

    private void TogglePlay()
    {
        if (_clock.IsRunning) { _clock.Stop(); _play.Text = "Play"; }
        else { _clock.Start(); _play.Text = "Pause"; }
        Redraw();
    }

    private void UpdateResultControls()
    {
        var has = _player != null;
        _shape.Visible = has;
        _scale.Visible = _scaleLabel.Visible = _play.Visible = _colour.Visible = has && _player!.Set.Kind != ShapeKind.Values; // colours alone do not move
    }

    /// <summary>
    /// Runs the analytical model's vertex shader on this card for a few shapes and times, reads back
    /// where it put every point and compares with <see cref="ShaderMirror"/>. Uses the model on show,
    /// or a generated building when there is none.
    /// </summary>
    private void CheckCard()
    {
        if (!EnsureGpu() || _renderer == null) return;
        var mesh = _layer is { NodeCount: > 0 } ? _layer.Mesh : new SyntheticBuilding(4, 3, 6, 4).Mesh;
        var (x, y) = TestShapes.Sway(mesh);
        var layer = AnalysisLayer.Build(mesh, _layer != null && _snapshot != null && _source != Results.Engine ? _snapshot.Scene.Origin : SceneOrigin.Zero,
            new[] { new ShapeSetInput("check", ShapeKind.Mode, new[] { x, y }) });
        try
        {
            using var gpu = new GpuAnalysis(_gpu!, layer);
            using var probe = new ShapeProbe(_gpu!, _renderer.Pipeline);
            var player = new ResultPlayer(layer, 0) { Scale = layer.Sets[0].SuggestedScale };
            float worst = 0;
            var clock = Stopwatch.StartNew();
            for (var shape = 0; shape < 2; shape++)
                foreach (var t in new[] { 0.1, 0.35, 0.8 })
                {
                    player.ShapeInSet = shape;
                    var frame = SceneRenderer.Constants(_camera, 1, player.At(t), _settings, layer.NodeCount);
                    var got = probe.Run(gpu, frame);
                    for (uint i = 0; i < got.Length; i++)
                        worst = MathF.Max(worst, (got[i] - ShaderMirror.Position(layer, i, frame)).Length());
                }
            var ok = worst < 1e-4f;
            SetMessage($"{(ok ? "Card check passed" : "Card check FAILED")}: {layer.NodeCount:N0} points × 6 frames, largest difference {worst * 1000:0.####} mm ({clock.ElapsedMilliseconds} ms).");
        }
        catch (Exception ex) when (ex is SharpGenException or InsufficientGraphicsMemoryException or InvalidOperationException)
        {
            SetMessage("Card check could not run: " + ex.Message);
        }
        Redraw();
    }

    // ---------- Drawing ----------

    private bool Animating => _player is { IsAnimated: true } && _clock.IsRunning && _settings.ShowAnalysisLines;

    private bool NeedsDrawing => WindowState != FormWindowState.Minimized && !_hidden && (_dirty || Animating || _move != null);

    private void Redraw() => _dirty = true;

    private void DrawIfNeeded() { if (NeedsDrawing) DrawFrame(); }

    private void OnIdle(object? sender, EventArgs e)
    {
        while (IsApplicationIdle())
        {
            if (!NeedsDrawing) return;
            var start = Stopwatch.GetTimestamp();
            DrawFrame();
            var rest = GpuBudget.RestAfterFrame(_gpu?.Adapter.IsSoftware == true, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            if (rest > 0) Thread.Sleep(rest);
        }
    }

    private void DrawFrame()
    {
        _dirty = false;
        if (_gpu == null || _renderer == null || _target == null) return;
        try
        {
            if (_move != null && _move.Apply(_camera, _moveClock.Elapsed.TotalSeconds)) _move = null;
            if (_scrolledTo != Where())
            {
                _down.Rest(); // moved by other means
                _across.Rest();
            }
            var all = InView();
            _camera.Reach = all.IsEmpty ? 0 : 1.5f * all.Radius + Vector3.Distance(all.Center, _camera.Target) + 1; // with room for what moves
            var shape = _player?.At(_clock.Elapsed.TotalSeconds) ?? ShapeFrame.None;
            _last = _renderer.Draw(_target, _camera, _scene, _analysis, shape, _settings);
            DrawCube();
            var r = _target.Present();
            if (GpuDevice.IsDeviceLost(r)) { RecoverDevice(r.ToString()); return; }
            if (r.Code == DxgiStatusOccluded) Thread.Sleep(30);
        }
        catch (SharpGenException ex) when (GpuDevice.IsDeviceLost(ex.ResultCode) || _gpu?.IsRemoved == true)
        {
            RecoverDevice(ex.ResultCode.ToString());
            return;
        }
        _frames++;
        _drawn++;
        if (_fpsClock.ElapsedMilliseconds >= 500)
        {
            _fpsLabel.Text = $"{_frames * 1000.0 / _fpsClock.ElapsedMilliseconds:0} fps";
            _frames = 0;
            _fpsClock.Restart();
            UpdateCounts();
        }
    }

    private const int DxgiStatusOccluded = 0x087A0001;

    private void UpdateCounts()
    {
        var tris = (_snapshot?.Scene.DrawnTriangles ?? 0) + (_layer?.Triangles.Length ?? 0) / 3;
        var lines = (_layer?.Lines.Length ?? 0) / 2;
        _countLabel.Text = $"{tris:N0} triangles, {lines:N0} lines";
        var bytes = (_scene?.Bytes ?? 0) + (_analysis?.Layer.GpuBytes ?? 0) + (_target?.Bytes ?? 0);
        UpdateInfo();
        _memLabel.Text = $"{bytes / (1024.0 * 1024.0):N0} MB {(_gpu?.SharesMemory == true ? "of graphics memory" : "on the card")}";
    }

    private void PlaceCube() => _cube.Place(_panel.ClientSize.Width, _panel.ClientSize.Height, DeviceDpi / 96f);

    private void DrawCube()
    {
        if (_overlay == null || _target == null) return;
        PlaceCube();
        if (_cube.Side == 0) return;
        // It comes to full strength quickly when the mouse is near, and falls back more slowly.
        var goal = _nearCube || _pressed.Part != CubePart.None || _cubeMenu.IsOpen ? 1f : 0f;
        var step = (float)Math.Min(Stopwatch.GetElapsedTime(_awakeAt).TotalSeconds, 0.034);
        _awakeAt = Stopwatch.GetTimestamp();
        _awake = goal > _awake ? Math.Min(goal, _awake + step / 0.2f) : Math.Max(goal, _awake - step / 0.4f);
        if (_awake != goal) Redraw();
        _cube.Build(_camera, _over, _awake, _cubeCorners);
        _overlay.Draw(_target, _cube.Left, 0, _cube.Side, CollectionsMarshal.AsSpan(_cubeCorners), ViewCube.Opacity(_awake));
    }

    /// <summary>As Revit's own 3D views begin: in parallel projection.</summary>
    private static OrbitCamera NewCamera() => new() { Parallel = true };

    private void OnPanelResize()
    {
        PlaceCube();
        (_down.View, _across.View) = (Math.Max(_panel.ClientSize.Height, 1), Math.Max(_panel.ClientSize.Width, 1));
        if (_target == null || _panel.ClientSize.Width <= 0 || _panel.ClientSize.Height <= 0) return;
        try { _target.Resize(_panel.ClientSize.Width, _panel.ClientSize.Height); }
        catch (SharpGenException ex) { RecoverDevice(ex.ResultCode.ToString()); }
        Redraw();
    }

    private void Fit()
    {
        var b = ToShow();
        if (b.IsEmpty) return;
        _move = null;
        _camera.Fit(b, _target?.Aspect ?? 1.5f);
        Redraw();
    }

    /// <summary>Shows everything with room to turn it, as the view cube does.</summary>
    private void FitAllRound()
    {
        _move = null;
        _camera.FitAllRound(ToShow(), _target?.Aspect ?? 1.5f);
        Redraw();
    }

    /// <summary>What to centre the view on and make room for: what is on show, and the levels around it, as in Revit.</summary>
    private SceneBounds ToShow()
    {
        var b = InView();
        return _settings.ShowBuilding && _snapshot != null ? b.With(_snapshot.Around) : b;
    }

    /// <summary>What is on show, as a box.</summary>
    private SceneBounds InView()
    {
        var b = SceneBounds.Empty;
        if (_settings.ShowBuilding && _snapshot != null && !_snapshot.Scene.Bounds.IsEmpty) b = _snapshot.Scene.Bounds;
        return b.With(_layerBounds);
    }

    /// <summary>Turns smoothly to another direction and out or in to all of the model, as Revit does from its view cube.</summary>
    private void TurnTo(OrbitCamera view)
    {
        if (ToShow() is { IsEmpty: false } b) view.FitAllRound(b, _target?.Aspect ?? 1.5f);
        _move = new CameraMove(_camera, view);
        _moveClock.Restart();
        Redraw();
    }

    // ---------- Input ----------

    // As in Revit's 3D views: the middle button pans, Shift with it turns about the middle of the model,
    // a double click with it shows everything, and the wheel zooms towards the pointer. The left button
    // is for the view cube only (in Revit it selects, and there is nothing to select here yet).

    private void OnMouseDown(object? sender, MouseEventArgs e)
    {
        _panel.Focus();
        if (_drag != MouseButtons.None) return; // a second button during a drag
        _mouse = e.Location;
        if (e.Button == MouseButtons.Left)
        {
            _pressed = _cube.At(_camera, e.X, e.Y);
            if (_pressed.Part == CubePart.None) return;
            _pressedAt = e.Location;
            _turned = false;
            _drag = MouseButtons.Left;
        }
        else if (e.Button == MouseButtons.Middle)
        {
            if (e.Clicks == 2) { Fit(); return; }
            _move = null;
            _turned = false;
            _drag = MouseButtons.Middle;
            if ((ModifierKeys & Keys.Shift) == 0) _panel.Cursor = Cursors.SizeAll;
        }
        else if (e.Button == MouseButtons.Right && _cube.Near(e.X, e.Y)) _cubeMenu.Open(e.Location);
    }

    private void OnMouseUp(object? sender, MouseEventArgs e)
    {
        if (e.Button != _drag) return;
        var pressed = _drag == MouseButtons.Left ? _pressed : default;
        StopDragging();
        if (!_turned) { Press(pressed, e.Location); return; }
        if (pressed.Part is not (CubePart.Cube or CubePart.Compass)) return;
        // Let go close to one of the cube's views, it settles there.
        var (yaw, pitch) = _cube.Settle(_camera);
        if (pressed.Part == CubePart.Compass) pitch = 0;
        if (yaw == 0 && pitch == 0) return;
        var view = _camera.Copy();
        view.OrbitAround(ToShow().Center, yaw, pitch, 1);
        _move = new CameraMove(_camera, view, 0.15);
        _moveClock.Restart();
        Redraw();
    }

    /// <summary>What a click on the cube does.</summary>
    private void Press(CubeSpot spot, Point at)
    {
        var view = _camera.Copy();
        switch (spot.Part)
        {
            case CubePart.Home: GoHome(); break;
            case CubePart.Menu: _cubeMenu.Open(at); break;
            case CubePart.RollLeft or CubePart.RollRight:
                ViewCube.Turn(view, spot.Part);
                TurnTo(view);
                break;
            default:
                if (!spot.IsView) break;
                _cube.LookFrom(view, spot);
                TurnTo(view);
                break;
        }
    }

    private void GoHome()
    {
        var view = _home.Copy();
        view.Parallel = _camera.Parallel;
        TurnTo(view);
    }

    private void StopDragging()
    {
        if (_drag == MouseButtons.None) return;
        _drag = MouseButtons.None;
        _pressed = default;
        _panel.Cursor = Cursors.Default;
        Redraw();
    }

    private void OnMouseMove(object? sender, MouseEventArgs e) => MouseMoved(e, (ModifierKeys & Keys.Shift) != 0);

    private void MouseMoved(MouseEventArgs e, bool shift)
    {
        if (_drag == MouseButtons.None) { PointAt(_cube.At(_camera, e.X, e.Y), _cube.Near(e.X, e.Y)); return; }
        float dx = e.X - _mouse.X, dy = e.Y - _mouse.Y;
        if (_drag == MouseButtons.Left)
        {
            // A drag on the cube turns the model with it; a small slip is still a click.
            var slip = SystemInformation.DragSize;
            if (!_turned && Math.Abs(e.X - _pressedAt.X) < slip.Width && Math.Abs(e.Y - _pressedAt.Y) < slip.Height) return;
            if (_pressed.Part is not (CubePart.Cube or CubePart.Compass)) return;
            _turned = true;
            _move = null;
            _camera.OrbitAround(ToShow().Center, dx, _pressed.Part == CubePart.Compass ? 0 : dy, _cube.DragSpeed(_pressed.Part));
        }
        else if (shift)
        {
            // As measured in Revit: half a turn sideways over the height of the view, and up and down over its width.
            _camera.OrbitAround(ToShow().Center, dx * MathF.PI / Math.Max(_panel.ClientSize.Height, 1), dy * MathF.PI / Math.Max(_panel.ClientSize.Width, 1), 1);
        }
        else _camera.Pan(dx, dy, Math.Max(_panel.ClientSize.Height, 1));
        _mouse = e.Location;
        Redraw();
    }

    /// <summary>What the mouse is over, so the cube can show it.</summary>
    private void PointAt(CubeSpot spot, bool near)
    {
        if (spot == _over && near == _nearCube) return;
        _over = spot;
        _nearCube = near;
        Redraw();
    }

    private void OnMouseWheel(object? sender, MouseEventArgs e)
    {
        var w = Math.Max(_panel.ClientSize.Width, 1);
        var h = Math.Max(_panel.ClientSize.Height, 1);
        _move = null;
        _camera.Zoom(e.Delta / 120f, 2f * e.X / w - 1f, 1f - 2f * e.Y / h, (float)w / h);
        Redraw();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape && _marked >= 0) Mark(-1);
        if (_side.ContainsFocus)
        {
            // Numbers being typed are not shortcuts; what goes from tab to tab still works.
            if (e.Control && KeyName(e) is { } go) Link?.Key(go);
            return;
        }
        if (e.KeyCode == Keys.F) { Fit(); e.Handled = true; }
        else if (e.KeyCode == Keys.Home) { GoHome(); e.Handled = true; }
        else if (e.KeyCode == Keys.Space && _player != null) { TogglePlay(); e.Handled = true; }
        if (KeyName(e) is { } name) Link?.Key(name);
    }

    /// <summary>What Revit calls a key in its shortcuts, or null for one that is in none.</summary>
    private static string? KeyName(KeyEventArgs e)
    {
        var key = e.KeyCode switch
        {
            >= Keys.A and <= Keys.Z => e.KeyCode.ToString(),
            >= Keys.D0 and <= Keys.D9 => ((char)('0' + (e.KeyCode - Keys.D0))).ToString(),
            >= Keys.NumPad0 and <= Keys.NumPad9 => ((char)('0' + (e.KeyCode - Keys.NumPad0))).ToString(),
            >= Keys.F1 and <= Keys.F12 => "Fn" + (e.KeyCode - Keys.F1 + 1),
            Keys.Tab => "Tab",
            _ => null,
        };
        return key == null ? null : (e.Control ? "Ctrl+" : "") + (e.Shift ? "Shift+" : "") + (e.Alt ? "Alt+" : "") + key;
    }

    private void Reload()
    {
        if (Link == null) return;
        SetMessage("Waiting for Revit to be free…");
        Link.Reload();
    }

    /// <summary>Tests only (see <see cref="TestHooks"/>): presses the controls and says how things stand.</summary>
    internal string TestCommand(string[] p)
    {
        int Number() => int.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture);
        switch (p[0])
        {
            case "results": _results.SelectedIndex = Number(); break;
            case "shape": _shape.SelectedIndex = Number(); break;
            case "ghost": _ghost.PerformClick(); break;
            case "colour": _colour.PerformClick(); break;
            case "play": _play.PerformClick(); break;
            case "place": _place.PerformClick(); break;
            case "reload": _reload.PerformClick(); break;
            case "check": CheckCard(); break;
            case "lose": RecoverDevice("made to fail"); break;
            case "analyse": _analyse.PerformClick(); break;
            case "press": return _side.Press(string.Join(' ', p[1..])) ? "ok" : "no such button";
            case "amount": _side.Type(Number(), decimal.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture)); break;
            case "pick": _side.Pick(Number()); break;
            case "analysis":
                string Plain(string s) => s.Replace('|', '/');
                return string.Join('|', $"state={(_side.Visible ? _side.State : "closed")}", $"headline={Plain(_side.Headline)}", $"rows={_side.Rows}", $"missing={_side.Lacks}", $"details={Plain(_side.AllText)}",
                    $"shown={Plain(_shape.Text ?? "")}", $"building={_settings.ShowBuilding}", $"marked={(_analysis?.MarkedCount ?? 0) / 3}", $"strip={_tools.Width}", $"window={ClientSize.Width}",
                    $"hidden={string.Join(", ", _tools.Items.Cast<ToolStripItem>().Where(i => i.Available && i.Placement != ToolStripItemPlacement.Main).Select(i => i.Text))}");
            case "orbit": _camera.Orbit(Number(), 3); Redraw(); break;
            case "mouse": // button (left, middle, shift, double, wheel), from x y, to x y
                var button = p[1] == "left" ? MouseButtons.Left : MouseButtons.Middle;
                int X(int i) => int.Parse(p[i], System.Globalization.CultureInfo.InvariantCulture);
                MouseEventArgs At(int i, int clicks) => new(button, clicks, X(i), X(i + 1), 0);
                if (p[1] == "wheel") { OnMouseWheel(this, new MouseEventArgs(MouseButtons.None, 0, X(2), X(3), 120)); break; }
                OnMouseDown(this, At(2, p[1] == "double" ? 2 : 1));
                if (p.Length > 4) MouseMoved(At(4, 0), p[1] == "shift");
                OnMouseUp(this, At(p.Length > 4 ? 4 : 2, 1));
                break;
            case "point": MouseMoved(new MouseEventArgs(MouseButtons.None, 0, int.Parse(p[1]), int.Parse(p[2]), 0), false); break;
            case "cube": // where on the cube a place is: its part, and x y z of its direction
                var want = new CubeSpot(Enum.Parse<CubePart>(p[1], ignoreCase: true), int.Parse(p[2]), int.Parse(p[3]), int.Parse(p[4]));
                var found = (from y in Enumerable.Range(0, _cube.Side) from x in Enumerable.Range(_cube.Left, _cube.Side) where _cube.At(_camera, x, y) == want select (x, y)).ToArray();
                if (found.Length == 0) return "not shown";
                var middle = (X: found.Average(f => f.x), Y: found.Average(f => f.y));
                var nearest = found.MinBy(f => Math.Abs(f.x - middle.X) + Math.Abs(f.y - middle.Y)); // on it, even if it is a ring
                return $"{nearest.x} {nearest.y}";
            case "key": OnKeyDown(this, new KeyEventArgs(Enum.Parse<Keys>(string.Join(' ', p[1..])))); break;
            case "menu": return _cubeMenu.Press(string.Join(' ', p[1..]));
            case "scroll": (p[1] is "up" or "down" ? _down : _across).Press(p[1] is "down" or "right", p.Length > 2); break; // a direction, and "page"
            case "size": Width = Number(); Height = Number() * 2 / 3; break;
            case "leak": _gpu!.Device.CreateBuffer(new int[256], Vortice.Direct3D11.BindFlags.VertexBuffer, Vortice.Direct3D11.ResourceUsage.Immutable); break;
            case "close": Close(); break;
            case "status":
                GetClientRect(Handle, out var mine);
                var box = default(WinRect);
                if (_box != IntPtr.Zero) GetClientRect(_box, out box);
                return string.Join('|', $"drawn={_drawn}", $"inside={_box}", $"window={Handle}", $"size={mine.Right}x{mine.Bottom}", $"box={box.Right}x{box.Bottom}",
                    $"hidden={_hidden}", $"fps={_fpsLabel.Text}", $"counts={_countLabel.Text}", $"memory={_memLabel.Text}", $"card={_adapterLabel.Text}",
                    $"managed={GC.GetTotalMemory(false) >> 10}", $"committed={GC.GetGCMemoryInfo().TotalCommittedBytes >> 10}", $"message={_messageLabel.Text}",
                    $"references={DeviceReferences()}", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"view={_camera.Yaw * 180 / MathF.PI:0.0} {_camera.Pitch * 180 / MathF.PI:0.0} {_camera.Distance:0.000} {_camera.Target.X:0.000} {_camera.Target.Y:0.000} {_camera.Target.Z:0.000}"),
                    $"moving={_move != null}", $"panel={_panel.ClientSize.Width}x{_panel.ClientSize.Height}", $"bars={(_down.InMiddle ? "middle" : "moved")} {(_across.InMiddle ? "middle" : "moved")}", $"parallel={_camera.Parallel}", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"roll={_camera.Roll * 180 / MathF.PI:0.0}"), string.Create(System.Globalization.CultureInfo.InvariantCulture, $"awake={_awake:0.00}"));
            default: return "unknown command";
        }
        return "ok";
    }

    /// <summary>Direct3D's own count of what holds the device: every buffer, texture and view on it does.</summary>
    private uint DeviceReferences()
    {
        if (_gpu == null) return 0;
        _gpu.Context.Flush(); // what was let go of goes now
        _gpu.Device.AddRef();
        return _gpu.Device.Release();
    }

    /// <summary>The add-in's cube, for the title bar and the task bar.</summary>
    private static System.Drawing.Icon CubeIcon()
    {
        using var picture = new System.Drawing.Bitmap(32, 32);
        using (var g = System.Drawing.Graphics.FromImage(picture))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            void Face(byte r, byte gr, byte b, params float[] xy)
            {
                var corners = Enumerable.Range(0, xy.Length / 2).Select(i => new System.Drawing.PointF(2 * xy[2 * i], 2 * xy[2 * i + 1])).ToArray();
                using var fill = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(r, gr, b));
                using var edge = new System.Drawing.Pen(System.Drawing.Color.FromArgb(40, 60, 90), 1.2f);
                g.FillPolygon(fill, corners);
                g.DrawPolygon(edge, corners);
            }
            Face(150, 190, 235, 8, 1, 15, 4.5f, 8, 8, 1, 4.5f);
            Face(70, 120, 185, 1, 4.5f, 8, 8, 8, 15, 1, 12);
            Face(105, 155, 215, 15, 4.5f, 8, 8, 8, 15, 15, 12);
        }
        return System.Drawing.Icon.FromHandle(picture.GetHicon()); // kept until the program ends
    }

    /// <summary>True from the moment the window starts to close.</summary>
    public bool Going { get; private set; }

    /// <summary>False once Windows has taken it down, as it does when the tab it sat in goes first.</summary>
    public bool Stands => IsHandleCreated && _panel.IsHandleCreated;

    protected override void OnHandleDestroyed(EventArgs e)
    {
        base.OnHandleDestroyed(e);
        if (Going || RecreatingHandle) return;
        // Windows took this window down along with the one it sat in. There is nothing left to show in:
        // end, and Revit's side starts afresh.
        ViewerLog.Write("3D window: the space it sat in was taken away");
        Environment.Exit(7);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        Going = !e.Cancel;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        Going = true;
        Application.Idle -= OnIdle;
        _engineRun?.Cancel();
        ReleaseGpu();
        base.OnFormClosed(e);
    }

    // ---------- Win32 ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage { public IntPtr Handle; public uint Message; public IntPtr WParam; public IntPtr LParam; public uint Time; public Point Location; }

    [DllImport("user32.dll")]
    private static extern int PeekMessage(out NativeMessage message, IntPtr window, uint filterMin, uint filterMax, uint remove);

    private const int GwlStyle = -16, GwlExStyle = -20;
    private const int WsChild = 0x40000000, WsVisible = 0x10000000, WsClipSiblings = 0x04000000, WsClipChildren = 0x02000000;
    private const int WsExNoParentNotify = 0x4, WsExControlParent = 0x10000, WsExAppWindow = 0x40000;
    private const uint SwpNoZOrder = 0x4, SwpNoActivate = 0x10, SwpFrameChanged = 0x20, SwpShowWindow = 0x40;

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLongW(IntPtr window, int index, int value);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out WinRect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);

    private static bool IsApplicationIdle() => PeekMessage(out _, IntPtr.Zero, 0, 0, 0) == 0;
}

/// <summary>A plain surface for Direct3D: Windows never paints its background.</summary>
internal sealed class RenderPanel : Control
{
    public RenderPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.Selectable, true);
        SetStyle(ControlStyles.OptimizedDoubleBuffer, false);
        TabStop = true;
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }
}

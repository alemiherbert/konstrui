using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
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
    private enum Results { None, Sway, Engine }

    private readonly RenderPanel _panel = new() { Dock = DockStyle.Fill };
    private readonly ToolStrip _tools = new() { GripStyle = ToolStripGripStyle.Hidden };
    private readonly StatusStrip _status = new();
    private readonly ToolStripStatusLabel _adapterLabel = new(), _fpsLabel = new(), _countLabel = new(), _memLabel = new();
    private readonly ToolStripStatusLabel _messageLabel = new() { Spring = true, TextAlign = System.Drawing.ContentAlignment.MiddleLeft };
    private readonly ToolStripButton _building, _analytical, _ghost, _play, _colour, _place;
    private readonly ToolStripLabel _info = new() { Alignment = ToolStripItemAlignment.Right, Overflow = ToolStripItemOverflow.Never, Visible = false };
    private readonly ToolStripLabel _scaleLabel = new("Scale");
    private readonly ToolStripButton _reload;
    private IntPtr _box;      // the tab's inside, or zero as a separate window
    private bool _hidden;     // another tab covers this one
    private int _windowStyle; // to go back to a separate window
    private long _messageUntil;
    private readonly ToolStripComboBox _results = new() { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 220 };
    private readonly ToolStripComboBox _shape = new() { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 190 };
    private readonly ToolStripComboBox _scale = new() { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 70 };
    private static readonly float[] ScaleSteps = { 0.25f, 0.5f, 1f, 2f, 5f, 10f, 20f };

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

    private readonly OrbitCamera _camera = new();
    private readonly DrawSettings _settings = new();
    private readonly Stopwatch _clock = new();
    private bool _dirty = true;
    private FrameStats _last;
    private int _frames;
    private long _drawn;
    private readonly Stopwatch _fpsClock = Stopwatch.StartNew();
    private Point _mouse;
    private MouseButtons _drag;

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
        _tools.Items.Add(new ToolStripLabel("Results"));
        _results.Items.AddRange(new object[] { "None", "Sway test (made up, on this model)", "Engine modes (test building)" });
        _results.SelectedIndex = 0;
        _results.SelectedIndexChanged += (_, _) => ChooseResults((Results)_results.SelectedIndex);
        _tools.Items.Add(_results);
        _shape.SelectedIndexChanged += (_, _) => { if (_player != null && _shape.SelectedIndex >= 0) { _player.ShapeInSet = _shape.SelectedIndex; Redraw(); } };
        _tools.Items.Add(_shape);
        _tools.Items.Add(_scaleLabel);
        foreach (var s in ScaleSteps) _scale.Items.Add($"× {s:0.##}");
        _scale.SelectedIndex = Array.IndexOf(ScaleSteps, 1f);
        _scale.SelectedIndexChanged += (_, _) => ApplyScale();
        _tools.Items.Add(_scale);
        _play = Button("Pause", "Plays or pauses the movement (Space).", (_, _) => TogglePlay());
        _tools.Items.Add(new ToolStripSeparator { Alignment = ToolStripItemAlignment.Right });
        var check = new ToolStripButton("Check card") { Alignment = ToolStripItemAlignment.Right, DisplayStyle = ToolStripItemDisplayStyle.Text,
            ToolTipText = "Moves the analytical model on the graphics card and checks every point against the same sum done on the processor." };
        check.Click += (_, _) => CheckCard();
        _tools.Items.Add(check);
        _colour = Button("Colour by movement", "Colours the analytical model by how far each point moves.", (_, _) => { _settings.ColorByMovement = _colour!.Checked; Redraw(); }, true);

        _place = new ToolStripButton("Separate window") { Alignment = ToolStripItemAlignment.Right, Overflow = ToolStripItemOverflow.Never, DisplayStyle = ToolStripItemDisplayStyle.Text,
            ToolTipText = "Changes between a tab beside Revit's views and a separate window." };
        _place.Click += (_, _) => Link?.SwitchPlace();
        _place.Available = _reload.Available = Link != null;
        _tools.Items.Add(_place);
        _tools.Items.Add(_info);

        _status.Items.AddRange(new ToolStripItem[] { _messageLabel, _countLabel, _memLabel, _fpsLabel, _adapterLabel });
        Controls.Add(_panel);
        Controls.Add(_tools);
        Controls.Add(_status);
        UpdateResultControls();
        Dress(look);

        _panel.HandleCreated += (_, _) =>
        {
            // A model that arrived before the window was shown is uploaded now.
            if (_gpu == null && EnsureGpu() && _snapshot != null) { UploadBuilding(); BuildAnalysis(); Fit(); }
        };
        _panel.Paint += (_, _) => Redraw();
        _panel.Resize += (_, _) => OnPanelResize();
        _panel.MouseDown += OnMouseDown;
        _panel.MouseUp += (_, _) => _drag = MouseButtons.None;
        _panel.MouseMove += OnMouseMove;
        _panel.MouseWheel += OnMouseWheel;
        _panel.MouseEnter += (_, _) => _panel.Focus();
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
        _tools.Dock = DockStyle.Bottom;
        _status.Visible = false;
        _info.Visible = true;
        _place.Text = "Separate window";
        Compact(true);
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
        _tools.Dock = DockStyle.Top;
        _status.Visible = true;
        _info.Visible = false;
        _place.Text = "Tab in Revit";
        Compact(false);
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

    /// <summary>In a tab everything shares one bar, so names are shorter and lists narrower. The tips say the rest.</summary>
    private void Compact(bool on)
    {
        _reload.Text = on ? "Reload" : "Reload from Revit";
        _colour.Text = on ? "Colour" : "Colour by movement";
        _results.Width = on ? 120 : 220;
        _shape.Width = on ? 130 : 190;
        _results.DropDownWidth = _shape.DropDownWidth = 260;
    }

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

    /// <summary>In a tab there is no status bar: the bar shows the latest message, then speed and size. The rest is in its tip.</summary>
    private void UpdateInfo()
    {
        if (!_info.Visible) return;
        var message = _messageLabel.Text ?? "";
        var text = message.Length > 0 && Environment.TickCount64 < _messageUntil ? message : $"{_countLabel.Text}   {_fpsLabel.Text}";
        var room = Math.Clamp(ClientSize.Width / 26, 24, 90); // so a long message does not push the controls away
        _info.Text = text.Length > room ? text[..(room - 1)] + "…" : text;
        _info.ToolTipText = string.Join(Environment.NewLine, new[] { message, _countLabel.Text, _memLabel.Text, _fpsLabel.Text, _adapterLabel.Text }.Where(s => !string.IsNullOrEmpty(s)));
    }

    /// <summary>Revit's background and theme.</summary>
    private void Dress(ViewerLook look)
    {
        _settings.Background = new Vortice.Mathematics.Color4(look.R / 255f, look.G / 255f, look.B / 255f, 1f);
        // Lines are dark blue; on a dark background they would not show.
        if (0.299 * look.R + 0.587 * look.G + 0.114 * look.B < 110) _settings.LineColor = new Vector4(0.75f, 0.82f, 0.95f, 1f);
        var back = look.Dark ? System.Drawing.Color.FromArgb(59, 68, 83) : System.Drawing.Color.FromArgb(245, 245, 245);
        var fore = look.Dark ? System.Drawing.Color.FromArgb(235, 235, 235) : System.Drawing.Color.FromArgb(30, 30, 30);
        foreach (var strip in new ToolStrip[] { _tools, _status })
        {
            strip.Renderer = new ToolStripProfessionalRenderer(new FlatColours(back, look.Dark)) { RoundedEdges = false };
            strip.BackColor = back;
            strip.ForeColor = fore;
            foreach (ToolStripItem i in strip.Items)
            {
                if (i is ToolStripComboBox list)
                {
                    if (!look.Dark) continue;
                    list.FlatStyle = FlatStyle.Flat;
                    list.BackColor = System.Drawing.Color.FromArgb(75, 86, 104);
                }
                i.ForeColor = fore;
            }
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
        Text = $"Konstrui 3D: {snapshot.Title}";
        if (_source == Results.Engine) { _source = Results.None; _results.SelectedIndex = 0; }
        if (!EnsureGpu()) return;
        UploadBuilding();
        BuildAnalysis();
        if (first) Fit();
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
        try { _analysis = new GpuAnalysis(_gpu, _layer); }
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
        if (source == Results.Engine) { RunEngine(); return; }
        BuildAnalysis();
        Redraw();
    }

    private void BuildAnalysis()
    {
        if (_source == Results.Engine) return;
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
            SetMessage($"Engine modes of a generated 3 × 3 bay, 5 storey building ({mesh.TriangleCount:N0} shell triangles). Revit models go to the engine once there is a mesher.");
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

    private long ShapeBudget() =>
        _gpu == null ? 256L << 20 : Math.Max(16L << 20, Math.Min(_gpu.Budget - (_scene?.Bytes ?? 0) - (_target?.Bytes ?? 0), _gpu.MaxShapeBytes));

    private void SetLayer(AnalysisLayer? layer, params string[] shapeNames)
    {
        _layer = layer;
        _player = layer is { Sets.Count: > 0 } ? new ResultPlayer(layer, 0) : null;
        _shape.Items.Clear();
        if (_player != null)
        {
            for (var i = 0; i < _player.Set.ShapeCount; i++) _shape.Items.Add(i < shapeNames.Length ? shapeNames[i] : $"Shape {i + 1}");
            _shape.SelectedIndex = 0;
            _settings.ColorMap = new ColorMap(0, Math.Max(_player.Set.MaxMagnitude, 1e-6f), 12);
            ApplyScale();
            if (!_clock.IsRunning && _play.Text == "Pause") _clock.Start();
        }
        else _settings.ColorMap = null;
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
        _shape.Visible = _scale.Visible = _scaleLabel.Visible = _play.Visible = _colour.Visible = has;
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

    private void Redraw() => _dirty = true;

    private void OnIdle(object? sender, EventArgs e)
    {
        while (IsApplicationIdle())
        {
            if (WindowState == FormWindowState.Minimized || _hidden || (!_dirty && !Animating)) return;
            _dirty = false;
            var start = Stopwatch.GetTimestamp();
            DrawFrame();
            var rest = GpuBudget.RestAfterFrame(_gpu?.Adapter.IsSoftware == true, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            if (rest > 0) Thread.Sleep(rest);
        }
    }

    private void DrawFrame()
    {
        if (_gpu == null || _renderer == null || _target == null) return;
        try
        {
            var shape = _player?.At(_clock.Elapsed.TotalSeconds) ?? ShapeFrame.None;
            _last = _renderer.Draw(_target, _camera, _scene, _analysis, shape, _settings);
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

    private void OnPanelResize()
    {
        if (_target == null || _panel.ClientSize.Width <= 0 || _panel.ClientSize.Height <= 0) return;
        try { _target.Resize(_panel.ClientSize.Width, _panel.ClientSize.Height); }
        catch (SharpGenException ex) { RecoverDevice(ex.ResultCode.ToString()); }
        Redraw();
    }

    private void Fit()
    {
        var b = SceneBounds.Empty;
        if (_settings.ShowBuilding && _snapshot != null && !_snapshot.Scene.Bounds.IsEmpty) b = _snapshot.Scene.Bounds;
        if (_layer != null)
            foreach (var v in _layer.Vertices) b = b.With(v.Position);
        if (b.IsEmpty) return;
        _camera.Fit(b, _target?.Aspect ?? 1.5f);
        Redraw();
    }

    // ---------- Input ----------

    private void OnMouseDown(object? sender, MouseEventArgs e)
    {
        _mouse = e.Location;
        _drag = e.Button;
        _panel.Focus();
    }

    private void OnMouseMove(object? sender, MouseEventArgs e)
    {
        if (_drag == MouseButtons.None) return;
        float dx = e.X - _mouse.X, dy = e.Y - _mouse.Y;
        _mouse = e.Location;
        // Shift + middle orbits and middle pans, as in Revit; left drag orbits too.
        var shift = (ModifierKeys & Keys.Shift) != 0;
        if (_drag == MouseButtons.Left && !shift || _drag == MouseButtons.Middle && shift) _camera.Orbit(dx, dy);
        else _camera.Pan(dx, dy, Math.Max(_panel.ClientSize.Height, 1));
        Redraw();
    }

    private void OnMouseWheel(object? sender, MouseEventArgs e)
    {
        var w = Math.Max(_panel.ClientSize.Width, 1);
        var h = Math.Max(_panel.ClientSize.Height, 1);
        _camera.Zoom(e.Delta / 120f, 2f * e.X / w - 1f, 1f - 2f * e.Y / h, (float)w / h);
        Redraw();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.F) { Fit(); e.Handled = true; }
        else if (e.KeyCode == Keys.Space && _player != null) { TogglePlay(); e.Handled = true; }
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
            case "orbit": _camera.Orbit(Number(), 3); Redraw(); break;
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
                    $"references={DeviceReferences()}");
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

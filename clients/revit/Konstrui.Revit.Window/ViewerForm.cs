using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Konstrui.Display;
using Konstrui.Render;
using Konstrui.Scene;
using SharpGen.Runtime;

namespace Konstrui.Revit.Window;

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
    private readonly ToolStripButton _building, _analytical, _ghost, _play, _colour;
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

    // What is shown, kept in memory.
    private Snapshot? _snapshot;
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
    private readonly Stopwatch _fpsClock = Stopwatch.StartNew();
    private Point _mouse;
    private MouseButtons _drag;

    public ViewerForm()
    {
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

        Button("Reload from Revit", "Reads the active 3D view and the analytical model again.", (_, _) => Reload());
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
        _tools.Items.Add(new ToolStripLabel("Scale"));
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

        _status.Items.AddRange(new ToolStripItem[] { _messageLabel, _countLabel, _memLabel, _fpsLabel, _adapterLabel });
        Controls.Add(_panel);
        Controls.Add(_tools);
        Controls.Add(_status);
        UpdateResultControls();

        _panel.HandleCreated += (_, _) => EnsureGpu();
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

    // ---------- Messages from Revit's thread ----------

    public void ShowOnTop()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    public void SetMessage(string message) => _messageLabel.Text = message;

    public void ReadFailed(string message)
    {
        SetMessage(message);
        if (_snapshot == null) MessageBox.Show(this, message, "Konstrui 3D", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    public void ShowModel(Snapshot snapshot)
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
        try
        {
            _gpu = GpuDevice.Create(Environment.GetEnvironmentVariable("KONSTRUI_GPU"));
            _renderer = new SceneRenderer(_gpu);
            _target = new SwapChainTarget(_gpu, _panel.Handle, _panel.ClientSize.Width, _panel.ClientSize.Height);
            _adapterLabel.Text = AdapterChoice.Describe(_gpu.Adapter) + (_target.Samples > 1 ? $", {_target.Samples}× smoothing" : "");
            return true;
        }
        catch (Exception ex) when (ex is SharpGenException or InvalidOperationException or NotSupportedException)
        {
            ReleaseGpu();
            SetMessage("Konstrui could not start Direct3D 11 on this computer: " + ex.Message);
            return false;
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
        ReleaseGpu();
        if (++_lostDevices > 3)
        {
            SetMessage($"The graphics card stopped responding {_lostDevices} times ({why}). Close and reopen the window to try again.");
            return;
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
        var run = _engineRun = new CancellationTokenSource();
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
        Redraw();
    }

    private long ShapeBudget() =>
        _gpu == null ? 256L << 20 : Math.Max(16L << 20, Math.Min(_gpu.Budget - (_scene?.Bytes ?? 0) - (_target?.Bytes ?? 0), _gpu.MaxBufferBytes));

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
        _shape.Visible = _scale.Visible = _play.Visible = _colour.Visible = has;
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
            if (WindowState == FormWindowState.Minimized || (!_dirty && !Animating)) return;
            _dirty = false;
            DrawFrame();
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
        _memLabel.Text = $"{bytes / (1024.0 * 1024.0):N0} MB on the card";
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
        if (_drag == MouseButtons.Left && (ModifierKeys & Keys.Shift) == 0) _camera.Orbit(dx, dy);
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

    private static void Reload()
    {
        if (App.ReloadEvent == null) return;
        ViewerHost.Current?.Status("Waiting for Revit to be free…");
        App.ReloadEvent.Raise();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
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

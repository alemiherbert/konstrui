using System.Globalization;

namespace Konstrui.Display.Gpu;

/// <summary>One line of the live frame-rate log.</summary>
/// <param name="ScreenFps">Screen updates per second: what the eye sees.</param>
/// <param name="DrawsPerSecond">Draw calls per second. Revit usually draws twice per screen update.</param>
/// <param name="DrawMs">Average time per draw spent in our code, filling included.</param>
/// <param name="FillMs">Average time per draw spent writing the moving mesh.</param>
public sealed record LiveFpsSample(double ScreenFps, double DrawsPerSecond, double DrawMs, double FillMs, string View)
{
    public string Line(DateTime time, int triangles, FillMode mode)
    {
        var c = CultureInfo.InvariantCulture;
        return string.Format(c, "{0:HH:mm:ss}  {1,6:0.0} fps  {2,11:N0} triangles  {3,-18}  draw {4,7:0.0} ms  fill {5,7:0.0} ms  {6}",
            time, ScreenFps, triangles, mode, DrawMs, FillMs, View);
    }
}

/// <summary>
/// Works out the live frame rate about once a second while something animates. Safe to call from
/// two threads: Revit can draw on its own thread while the add-in asks for refreshes on the main one.
/// </summary>
public sealed class LiveFps
{
    private readonly object _gate = new();
    private readonly double _windowMs;
    private int _version = -1;
    private bool _started;
    private double _start;
    private int _updates, _draws, _drawsSinceUpdate;
    private double _drawMs, _fillMs;
    private string _view = "";

    public LiveFps(double windowMs = 1000)
    {
        if (!(windowMs > 0)) throw new ArgumentOutOfRangeException(nameof(windowMs));
        _windowMs = windowMs;
    }

    /// <summary>One finished draw of scene <paramref name="version"/>.</summary>
    public void Draw(int version, double drawMs, double fillMs, string view)
    {
        lock (_gate)
        {
            if (version != _version)
            {
                _version = version;
                _started = false;
                _drawsSinceUpdate = 0;
                Reset(0);
            }
            _draws++;
            _drawsSinceUpdate++;
            _drawMs += drawMs;
            _fillMs += fillMs;
            _view = view;
        }
    }

    /// <summary>
    /// One finished refresh of scene <paramref name="version"/> at <paramref name="nowMs"/>. Returns
    /// a sample once a window has passed, otherwise null. A refresh with no draw since the last one
    /// is not a screen update. The first update of a scene only starts the clock, so building its
    /// buffers doesn't count as a slow frame.
    /// </summary>
    public LiveFpsSample? ScreenUpdate(int version, double nowMs)
    {
        lock (_gate)
        {
            if (version != _version || _drawsSinceUpdate == 0) return null;
            _drawsSinceUpdate = 0;
            if (!_started)
            {
                _started = true;
                Reset(nowMs);
                return null;
            }
            _updates++;
            var span = nowMs - _start;
            if (span < _windowMs) return null;
            var sample = new LiveFpsSample(_updates * 1000.0 / span, _draws * 1000.0 / span, _drawMs / _draws, _fillMs / _draws, _view);
            Reset(nowMs);
            return sample;
        }
    }

    private void Reset(double nowMs)
    {
        _start = nowMs;
        _updates = _draws = 0;
        _drawMs = _fillMs = 0;
    }
}

using System.Diagnostics;
using Konstrui.Display.Gpu;

namespace Konstrui.Revit.DisplayBench;

/// <summary>
/// Writes the live frame rate to Documents\Konstrui\live-fps.log about once a second while
/// something animates, for watch-fps.ps1 to show in a terminal. It never stops the drawing: if the
/// file can't be written, it goes quiet.
/// </summary>
internal sealed class LiveFpsLog : IDisposable
{
    private const long StartOverAboveBytes = 1 << 20;

    private readonly LiveFps _fps = new();
    private readonly object _gate = new();
    private StreamWriter? _writer;
    private bool _failed;

    public static string LogPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Konstrui", "live-fps.log");

    public void Draw(Scene scene, double drawMs, double fillMs, string view) => _fps.Draw(scene.Version, drawMs, fillMs, view);

    /// <summary>Adds a line of text, such as how long a mesh took to load.</summary>
    public void Note(string text) => Write($"{DateTime.Now:HH:mm:ss}  {text}");

    /// <summary>Call after each redraw request for an animating scene.</summary>
    public void ScreenUpdate(Scene scene)
    {
        var sample = _fps.ScreenUpdate(scene.Version, Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
        if (sample != null) Write(sample.Line(DateTime.Now, scene.Mesh.TriangleCount, scene.Mode));
    }

    private void Write(string line)
    {
        lock (_gate)
        {
            if (_failed) return;
            try
            {
                _writer ??= Open();
                _writer.WriteLine(line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _failed = true;
                Dispose();
            }
        }
    }

    private static StreamWriter Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
        var old = new FileInfo(LogPath);
        var mode = old.Exists && old.Length > StartOverAboveBytes ? FileMode.Create : FileMode.Append;
        // Shared, so a terminal can read the file while Revit writes it.
        return new StreamWriter(new FileStream(LogPath, mode, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
    }

    public void Dispose()
    {
        lock (_gate)
        {
            try { _writer?.Dispose(); } catch (IOException) { }
            _writer = null;
        }
    }
}

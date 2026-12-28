using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Konstrui.Display;
using Konstrui.Revit.Window;
using Konstrui.Scene;

namespace Konstrui.Viewer.Tests;

/// <summary>Starts the window's program as the Revit add-in does, drawing with Windows' software renderer.</summary>
public abstract class ViewerSession : IDisposable
{
    protected static readonly string Exe = typeof(ViewerSession).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "Viewer").Value!;
    private readonly BlockingCollection<(FromViewer Kind, string Text)> _heard = new();
    private protected readonly TaskCompletionSource<Ending> _ended = new();
    protected readonly string _data = Directory.CreateTempSubdirectory("konstrui-viewer-tests").FullName;
    private protected ViewerProgram? _program;

    protected ViewerSession()
    {
        // The program inherits these.
        Environment.SetEnvironmentVariable(ViewerWire.TestHooksVariable, "1");
        Environment.SetEnvironmentVariable("KONSTRUI_GPU", "Basic Render");
        Environment.SetEnvironmentVariable("KONSTRUI_DATA", _data);
    }

    public virtual void Dispose()
    {
        _program?.Stop("test over");
        if (_program != null) _ended.Task.Wait(5000);
        try { Directory.Delete(_data, true); } catch (IOException) { }
    }

    private protected ViewerProgram Start(string? exe = null, IEnumerable<string>? avoid = null) =>
        _program = new ViewerProgram(exe ?? Exe, ViewerLook.Default, "system", avoid ?? Array.Empty<string>(), (k, t) => _heard.Add((k, t)), e => _ended.TrySetResult(e));

    /// <summary>Started, on show as a separate window, with a small building.</summary>
    private protected ViewerProgram Showing()
    {
        var p = Start();
        p.Send(ToViewer.Separate);
        p.Send(Building(2, 2, 3, 3));
        Assert.Contains("Basic Render", Wait(FromViewer.Card));
        Assert.Matches(@"counts=[1-9][\d,.\s]* triangles", Tell("status"));
        NextFrame(0); // some things on the graphics card are made with the first one
        return p;
    }

    /// <summary>Waits until it has drawn again.</summary>
    protected void NextFrame(long? after = null)
    {
        long Drawn() => long.Parse(Tell("status").Split('|')[0]["drawn=".Length..]);
        var since = Stopwatch.StartNew();
        var before = after ?? Drawn();
        while (Drawn() <= before) { Assert.True(since.Elapsed.TotalSeconds < 10, "nothing was drawn"); Thread.Sleep(20); }
    }

    private protected string Wait(FromViewer kind, int seconds = 30)
    {
        var until = Stopwatch.StartNew();
        while (_heard.TryTake(out var m, Math.Max(0, seconds * 1000 - (int)until.ElapsedMilliseconds)))
            if (m.Kind == kind) return m.Text;
            else if (m.Kind == FromViewer.Key && kind == FromViewer.DrawLoads) Assert.Fail($"the key {m.Text} was sent to Revit");
        throw new TimeoutException($"The window did not send {kind} in {seconds} s.");
    }

    protected string Tell(string command)
    {
        _program!.SendText(ToViewer.Test, command);
        return Wait(FromViewer.TestReply);
    }

    private protected async Task<Ending> Ended(int seconds = 20) => await _ended.Task.WaitAsync(TimeSpan.FromSeconds(seconds));

    /// <summary>A generated building, both as what Revit shows and as an analytical model.</summary>
    private protected static ViewerModel Building(int a, int b, int c, int d)
    {
        var mesh = new SyntheticBuilding(a, b, c, d).Mesh;
        var scene = new SceneBuilder();
        scene.BeginElement(1);
        scene.AddPolymesh(Array.ConvertAll(mesh.Positions, x => (double)x), Array.Empty<double>(), NormalDistribution.AtEachPoint, mesh.Triangles);
        scene.EndElement();
        return new ViewerModel("test", TimeSpan.Zero, "", scene.Build(), mesh) { File = "test.rvt", Views = new[] { new NamedView("Floor Plans", "Level 1", 0, Math.PI / 2), new NamedView("Elevations", "East & West", -Math.PI / 2, 0) } };
    }

    protected static bool IsRunning(int id)
    {
        try { using var p = Process.GetProcessById(id); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }
}

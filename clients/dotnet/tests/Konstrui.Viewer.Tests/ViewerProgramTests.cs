using System.Diagnostics;
using Konstrui.Display;
using Konstrui.Revit.Window;
using Konstrui.Scene;

namespace Konstrui.Viewer.Tests;

/// <summary>
/// The 3D window is a program of its own so that whatever goes wrong in it stays there. These start
/// it as the Revit add-in does (drawing with Windows' software renderer, so no graphics card is
/// needed), break it in every way we could think of, and check that this process, standing in for
/// Revit, goes on, is told what happened, and is never made to wait.
/// </summary>
[Collection("The window's program")]
public sealed class ViewerProgramTests : ViewerSession
{
    [Fact]
    public async Task It_starts_shows_a_model_and_closes()
    {
        var p = Showing();
        p.Close();
        var e = await Ended();
        Assert.True(e.Normal, e.Describe());
        Assert.False(IsRunning(p.Id));
    }

    [Theory]
    [InlineData("crash", "memory fault")]
    [InlineData("overflow", "stack")]
    [InlineData("failfast", "internal failure")]
    [InlineData("thread", "unexpected error")]
    [InlineData("exit 3", "0x3")]
    [InlineData("garbage", "does not understand")]
    public async Task However_it_dies_this_side_goes_on_and_is_told_why(string how, string expected)
    {
        var p = Showing();
        p.SendText(ToViewer.Test, how);
        var e = await Ended();
        Assert.False(e.Normal);
        Assert.Contains(expected, e.Describe());
        p.SendText(ToViewer.Message, "sent to a program that is gone: quietly dropped");
        p.Close();
    }

    [Fact]
    public void Ordinary_errors_do_not_end_it()
    {
        Showing();
        for (var i = 0; i < 10; i++) _program!.SendText(ToViewer.Test, "error");
        Assert.Contains("made to fail", Tell("status"));
        Assert.False(_ended.Task.IsCompleted);
    }

    [Fact]
    public async Task A_freeze_is_forgiven_if_short_and_ended_if_not()
    {
        var p = Showing();
        Assert.Equal("ok", Tell("freeze 3000")); // answered once it has thawed
        Assert.Contains("drawn=", Tell("status"));
        var clock = Stopwatch.StartNew();
        p.SendText(ToViewer.Test, "freeze 600000");
        var e = await Ended(30);
        Assert.Contains("stopped answering", e.Describe());
        Assert.InRange(clock.Elapsed.TotalSeconds, 5, 20);
    }

    [Fact]
    public async Task Closing_a_frozen_one_does_not_wait_and_ends_it()
    {
        var p = Showing();
        p.SendText(ToViewer.Test, "freeze 600000");
        await Task.Delay(200);
        var clock = Stopwatch.StartNew();
        p.Close();
        Assert.True(clock.ElapsedMilliseconds < 200, $"Close took {clock.ElapsedMilliseconds} ms");
        await Ended(10);
        Assert.False(IsRunning(p.Id));
    }

    [Fact]
    public async Task A_program_that_ends_at_once_or_is_not_one_is_reported()
    {
        Start(Path.Combine(Environment.SystemDirectory, "where.exe"));
        Assert.False((await Ended()).Normal);
        var notAProgram = Path.Combine(_data, "not-a-program.exe");
        File.WriteAllText(notAProgram, "just text");
        Assert.Throws<System.ComponentModel.Win32Exception>(() => Start(notAProgram));
    }

    [Fact]
    public void It_does_not_keep_this_sides_files_locked()
    {
        var file = Path.Combine(_data, "open-in-revit.rvt");
        var open = new FileStream(file, FileMode.Create, FileAccess.ReadWrite, FileShare.None | FileShare.Inheritable);
        Showing();
        open.Dispose();
        File.Delete(file); // fails if the program inherited it
        Assert.False(File.Exists(file));
    }
}

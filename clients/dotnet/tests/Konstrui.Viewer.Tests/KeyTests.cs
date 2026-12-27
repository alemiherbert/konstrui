using System.Diagnostics;
using System.Runtime.InteropServices;
using Konstrui.Scene;

namespace Konstrui.Viewer.Tests;

/// <summary>What is typed in the 3D window reaches Revit's side, which knows Revit's shortcuts.</summary>
[Collection("The window's program")]
public sealed class KeyTests : ViewerSession
{
    [Fact]
    public void Letters_typed_in_the_window_reach_Revit()
    {
        Showing();
        var window = (nint)long.Parse(Tell("status").Split('|').Single(x => x.StartsWith("window=", StringComparison.Ordinal))["window=".Length..]);
        foreach (var letter in "WT")
        {
            Assert.True(PostMessageW(window, 0x0100 /* key down */, letter, 1));
            Assert.Equal(letter.ToString(), Wait(FromViewer.Key, 10));
        }
    }

    [Fact]
    public void Keys_are_named_as_Revit_names_them()
    {
        var p = Showing();
        foreach (var (pressed, name) in new[]
        {
            ("Tab, Control", "Ctrl+Tab"), ("Tab, Control, Shift", "Ctrl+Shift+Tab"), ("F4, Control", "Ctrl+Fn4"), ("F7", "Fn7"),
            ("D3", "3"), ("NumPad3", "3"), ("F", "F"), // also shows the whole model
            ("ControlKey, Control", null), ("Home", null), // in no shortcut: nothing is sent, and the next one is
            ("W", "W"),
        })
        {
            p.SendText(ToViewer.Test, "key " + pressed);
            if (name != null) Assert.Equal(name, Wait(FromViewer.Key, 10));
        }
    }

    [Fact]
    public void Help_in_the_cubes_menu_asks_Revits_side_and_the_window_goes_on()
    {
        var p = Showing();
        Assert.Equal("ok", Tell("menu Help..."));
        // The request goes out before the answer to the command.
        Assert.StartsWith("drawn=", Tell("status"));
        Assert.True(IsRunning(p.Id));
        Assert.False(_ended.Task.IsCompleted);
    }

    /// <summary>Each message kind must be one that Revit's side knows: one it does not know ends the window.</summary>
    [Fact]
    public void Revits_side_knows_every_message()
    {
        Showing();
        foreach (var kind in Enum.GetValues<FromViewer>().Where(k => k is not (FromViewer.Ready or FromViewer.Pong or FromViewer.TestReply)))
        {
            Assert.Equal("ok", Tell("send " + kind));
            var c = Stopwatch.StartNew();
            while (c.ElapsedMilliseconds < 100) { Assert.False(_ended.Task.IsCompleted, $"{kind} ended the window"); Thread.Sleep(10); }
        }
    }

    [DllImport("user32.dll")] private static extern bool PostMessageW(nint window, uint message, nint w, nint l);
}

using Konstrui.Revit.Window;

namespace Konstrui.Viewer.Tests;

/// <summary>Revit's shortcuts for its window commands, typed in the 3D window.</summary>
public sealed class WindowShortcutsTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"konstrui-shortcuts-{Guid.NewGuid():N}.xml");
    private TimeSpan _now = TimeSpan.FromSeconds(10);
    private readonly WindowShortcuts _keys;

    public WindowShortcutsTests() => _keys = new WindowShortcuts(_file, new[] { ("TILE", "WT"), ("TABS", "TW"), ("CLOSE", "") }, () => _now);

    public void Dispose() => File.Delete(_file);

    /// <summary>What typing these letters runs, in order.</summary>
    private string Type(string letters)
    {
        _now += TimeSpan.FromSeconds(10); // apart from what was typed before
        return string.Join(' ', letters.Select(l => _keys.Press(l.ToString())).Where(c => c != null));
    }

    private void Save(string items, int hour)
    {
        File.WriteAllText(_file, $"<Shortcuts>{items}</Shortcuts>");
        File.SetLastWriteTimeUtc(_file, new DateTime(2026, 1, 1, hour, 0, 0, DateTimeKind.Utc));
    }

    [Theory]
    [InlineData("WT", "TILE")]
    [InlineData("wt", "TILE")]
    [InlineData("TW", "TABS")]
    [InlineData("WTTW", "TILE TABS")]
    [InlineData("WTW", "TILE")] // the T is used up
    [InlineData("WWT", "TILE")] // a slip, then the shortcut
    [InlineData("ZFWT", "TILE")]
    [InlineData("WAT", "")]     // a wall, in Revit: nothing here
    [InlineData("DE", "")]
    [InlineData("W", "")]
    public void Revits_own_shortcuts_work(string typed, string runs) => Assert.Equal(runs, Type(typed));

    [Fact]
    public void Letters_far_apart_are_not_one_shortcut()
    {
        Assert.Null(_keys.Press("W"));
        _now += TimeSpan.FromSeconds(4);
        Assert.Null(_keys.Press("T"));
        _now += TimeSpan.FromSeconds(1);
        Assert.Equal("TABS", _keys.Press("W"));
    }

    [Fact]
    public void A_key_that_is_no_letter_ends_what_was_typed()
    {
        Assert.Null(_keys.Press("W"));
        Assert.Null(_keys.Press("Ctrl+S"));
        Assert.Null(_keys.Press("T"));
    }

    [Fact]
    public void Shortcuts_the_user_changed_work_at_once()
    {
        Assert.Equal("TILE", Type("WT"));
        Save("""<ShortcutItem CommandName="Tile Views" CommandId="TILE" Shortcuts="TT#Ctrl+Shift+T" Paths="View&gt;Windows" /><ShortcutItem CommandId="CLOSE" Shortcuts="Fn7" /><ShortcutItem CommandId="WALL" Shortcuts="WA" /><ShortcutItem CommandId="TABS" />""", 1);
        Assert.Equal("", Type("WT"));
        Assert.Equal("", Type("TW")); // taken away
        Assert.Equal("", Type("WA")); // not a window command
        Assert.Equal("TILE", Type("TT"));
        Assert.Equal("TILE", _keys.Press("Ctrl+Shift+T"));
        Assert.Equal("CLOSE", _keys.Press("Fn7"));
        Save("""<ShortcutItem CommandId="TILE" Shortcuts="QQ" />""", 2);
        Assert.Equal("TILE", Type("QQ"));
        Assert.Equal("TABS", Type("TW")); // not in the file: as Revit gives it
        File.Delete(_file);
        Assert.Equal("TILE", Type("WT"));
    }

    [Fact]
    public void A_file_that_cannot_be_read_changes_nothing()
    {
        File.WriteAllText(_file, "<Shortcuts><Shortc");
        Assert.Equal("TILE", Type("WT"));
    }
}

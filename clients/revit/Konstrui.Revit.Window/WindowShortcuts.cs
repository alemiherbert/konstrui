using System.Diagnostics;
using System.Xml;
using System.Xml.Linq;

namespace Konstrui.Revit.Window;

/// <summary>
/// Revit's keyboard shortcuts for its window commands, such as WT for Tile Views, typed in the 3D window.
/// That window is another program, so Revit never sees those keys itself. Only the commands given are
/// known here: any other would act on a Revit view that is not the one being looked at.
/// Shortcuts the user changed are in a file of Revit's, which exists only once something was changed.
/// </summary>
internal sealed class WindowShortcuts
{
    private static readonly TimeSpan Forgotten = TimeSpan.FromSeconds(3); // letters typed longer apart are not one shortcut

    private readonly string _file;
    private readonly (string Command, string Usual)[] _commands;
    private readonly Func<TimeSpan> _now;
    private (string Keys, string Command)[] _shortcuts;
    private DateTime _read;
    private string _typed = "";
    private TimeSpan _last;

    /// <param name="file">Revit's KeyboardShortcuts.xml. It need not exist.</param>
    /// <param name="commands">Revit's names for the commands, and the shortcuts Revit gives them ("" for none).</param>
    public WindowShortcuts(string file, IEnumerable<(string Command, string Usual)> commands, Func<TimeSpan>? now = null)
    {
        _file = file;
        _commands = commands.ToArray();
        _shortcuts = Usual();
        var clock = Stopwatch.StartNew();
        _now = now ?? (() => clock.Elapsed);
    }

    /// <summary>A key was pressed, named as Revit names keys: "W", "Fn7", "Ctrl+Shift+T". Returns the command it completes, or null.</summary>
    public string? Press(string key)
    {
        Refresh();
        var now = _now();
        if (now - _last > Forgotten) _typed = "";
        _last = now;
        if (key.Length != 1)
        {
            _typed = "";
            return Find(key);
        }
        _typed += key;
        // Letters that lead nowhere are dropped from the front.
        while (_typed.Length > 0 && !_shortcuts.Any(s => s.Keys.StartsWith(_typed, StringComparison.OrdinalIgnoreCase))) _typed = _typed[1..];
        var found = Find(_typed);
        if (found != null) _typed = "";
        return found;
    }

    private string? Find(string keys) => _shortcuts.FirstOrDefault(s => s.Keys.Equals(keys, StringComparison.OrdinalIgnoreCase)).Command;

    private (string, string)[] Usual() => _commands.Where(c => c.Usual.Length > 0).Select(c => (c.Usual, c.Command)).ToArray();

    /// <summary>Reads the file again if it changed: shortcuts changed in Revit work at once.</summary>
    private void Refresh()
    {
        try
        {
            var written = File.Exists(_file) ? File.GetLastWriteTimeUtc(_file) : default;
            if (written == _read) return;
            _shortcuts = written == default ? Usual() : Read();
            _read = written;
            _typed = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException) { /* being written: the next key tries again */ }
    }

    private (string, string)[] Read()
    {
        var items = XDocument.Load(_file).Descendants("ShortcutItem").ToLookup(i => (string?)i.Attribute("CommandId") ?? "");
        return _commands.SelectMany(c => items.Contains(c.Command)
            // Several are written as one, with # between them. None means the user took it away.
            ? items[c.Command].SelectMany(i => ((string?)i.Attribute("Shortcuts") ?? "").Split('#', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Select(k => (k, c.Command))
            : c.Usual.Length > 0 ? new[] { (c.Usual, c.Command) } : Array.Empty<(string, string)>()).ToArray();
    }
}

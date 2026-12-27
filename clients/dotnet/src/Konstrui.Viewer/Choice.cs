using System.Drawing;
using System.Windows.Forms;

namespace Konstrui.Viewer;

/// <summary>
/// A button on the strip that shows what is chosen and opens the rest as a menu of Windows', like the
/// buttons under Revit's views. Used as a drop-down list would be.
/// </summary>
internal sealed class Choice : ToolStripButton
{
    private IReadOnlyList<string> _all = Array.Empty<string>();
    private int _index = -1;

    public Choice(params string[] all)
    {
        DisplayStyle = ToolStripItemDisplayStyle.Text;
        AutoToolTip = false;
        Fill(all);
    }

    public event EventHandler? SelectedIndexChanged;

    /// <summary>Called while its menu is open, when the window's own loop does not run.</summary>
    public Action? Draw { get; set; }

    /// <summary>Puts other things to choose from, with none chosen yet.</summary>
    public void Fill(IEnumerable<string> all)
    {
        _all = all.ToArray();
        _index = -1;
        Show();
    }

    public int SelectedIndex
    {
        get => _index;
        set
        {
            if (value == _index || value < -1 || value >= _all.Count) return;
            _index = value;
            Show();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Without what is in brackets: the menu says that.</summary>
    private void Show() => Text = (_index < 0 ? "" : _all[_index].Split(" (")[0]) + " \u25BE";

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        if (Owner is not { } strip || _all.Count == 0) return;
        strip.BeginInvoke(() =>
        {
            var entries = _all.Select((text, i) => new MenuEntry(text, () => SelectedIndex = i, i == _index)).ToArray();
            var above = strip.Dock != DockStyle.Top;
            PopupMenu.Choose(entries, strip, new Point(Bounds.Left, above ? Bounds.Top : Bounds.Bottom), Draw, above)?.Invoke();
        });
    }
}

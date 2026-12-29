using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Konstrui.Revit.Window;

/// <summary>The colours of Konstrui's panes and windows, in Revit's light or dark look, and the parts they share.</summary>
internal sealed class PaneLook
{
    public static readonly PaneLook Light = new(false), Dark = new(true);

    public readonly bool IsDark;
    public readonly Brush Ink, Soft, Good, Warn, Bad, Accent, Back, Field, Line, Link;

    private PaneLook(bool dark)
    {
        static SolidColorBrush Of(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
        IsDark = dark;
        (Ink, Soft) = dark ? (Of(235, 235, 235), Of(185, 190, 200)) : (Of(30, 30, 30), Of(100, 100, 100));
        (Good, Warn, Bad) = dark ? (Of(105, 205, 140), Of(245, 190, 80), Of(255, 125, 110)) : (Of(38, 128, 76), Of(176, 108, 0), Of(200, 42, 30));
        (Back, Field, Line) = dark ? (Of(59, 68, 83), Of(48, 55, 68), Of(90, 100, 118)) : (Of(245, 245, 245), Brushes.White, Of(215, 215, 215));
        (Accent, Link) = dark ? (Of(110, 175, 255), Of(140, 190, 255)) : (Of(50, 115, 195), Of(0, 90, 170));
    }

    public static PaneLook Of(bool dark) => dark ? Dark : Light;

    /// <summary>The colour for a part used up.</summary>
    public Brush For(double use, double warning) => use > 1 ? Bad : use >= warning ? Warn : Good;

    public void Dress(Control on)
    {
        (on.Background, on.Foreground) = (Back, Ink);
        TextElement.SetForeground(on, Ink);
    }

    public static TextBlock Words(double size, bool strong = false) => new() { FontSize = size, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 3) };
}

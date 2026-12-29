using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Konstrui.Revit.Window;

/// <summary>The pictures on the ribbon's buttons: a small steel frame or beam with what is shown of it. Drawn here, so no picture files have to ship.</summary>
internal static class Pictures
{
    /// <param name="size">Pixels: 32 for a large button, 16 for a small one.</param>
    public static BitmapSource Of(string name, int size, bool dark = false)
    {
        Color Good = Color.FromRgb(44, 140, 85), Warn = Color.FromRgb(227, 157, 12), Bad = Color.FromRgb(208, 45, 30), Blue = Color.FromRgb(60, 120, 200), Steel = Color.FromRgb(70, 84, 104);
        if (dark) (Good, Warn, Bad, Blue, Steel) = (Color.FromRgb(105, 205, 140), Color.FromRgb(245, 190, 80), Color.FromRgb(255, 125, 110), Color.FromRgb(110, 175, 255), Color.FromRgb(190, 200, 215));
        var d = new DrawingVisual();
        using (var g = d.RenderOpen())
        {
            g.PushTransform(new ScaleTransform(size / 32.0, size / 32.0));
            void Line(Color c, double w, params double[] p) { for (var i = 2; i < p.Length; i += 2) g.DrawLine(new Pen(new SolidColorBrush(c), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, new Point(p[i - 2], p[i - 1]), new Point(p[i], p[i + 1])); }
            void Shape(Color c, string path, byte clear = 90) => g.DrawGeometry(new SolidColorBrush(Color.FromArgb(clear, c.R, c.G, c.B)), new Pen(new SolidColorBrush(c), 1.6), Geometry.Parse(path));
            void Frame(Color left, Color right, Color beams) { Line(left, 3, 5, 5, 5, 28); Line(right, 3, 27, 5, 27, 28); Line(beams, 3, 5, 5, 27, 5); Line(beams, 3, 5, 16, 27, 16); }
            switch (name)
            {
                case "run": Frame(Steel, Steel, Steel); Shape(Good, "M14,13 L30,22 L14,31 Z", 255); break;
                case "settings": Line(Steel, 3, 4, 8, 28, 8); Line(Steel, 3, 4, 16, 28, 16); Line(Steel, 3, 4, 24, 28, 24); foreach (var (x, y) in new[] { (20, 8), (10, 16), (23, 24) }) g.DrawEllipse(new SolidColorBrush(Blue), null, new Point(x, y), 4, 4); break;
                case "bending": Shape(Bad, "M3,9 Q16,39 29,9 Z"); Line(Steel, 3.5, 3, 9, 29, 9); break;
                case "shear": Shape(Bad, "M3,16 V5 L29,27 V16 Z"); Line(Steel, 3.5, 3, 16, 29, 16); break;
                case "axial": Shape(Blue, "M12,3 H20 V29 H12 Z"); Line(Steel, 3.5, 12, 3, 12, 29); Line(Blue, 3, 26, 5, 26, 26); Line(Blue, 3, 22.5, 21, 26, 26, 29.5, 21); break;
                case "minor": Shape(Warn, "M3,16 Q16,34 29,16 Z"); Line(Steel, 3.5, 3, 16, 29, 16); Line(Steel, 2.5, 3, 9, 3, 23); Line(Steel, 2.5, 29, 9, 29, 23); break;
                case "deflection": Line(Steel, 2, 3, 9, 29, 9); g.DrawGeometry(null, new Pen(new SolidColorBrush(Bad), 3.5), Geometry.Parse("M3,9 Q16,31 29,9")); Line(Blue, 2.5, 16, 24, 16, 30); break;
                case "reactions": Line(Steel, 3.5, 5, 5, 27, 5); Line(Steel, 3.5, 7, 5, 7, 14); Line(Steel, 3.5, 25, 5, 25, 14); foreach (var x in new[] { 7, 25 }) { Line(Blue, 3, x, 29, x, 18); Line(Blue, 3, x - 3.5, 22, x, 18, x + 3.5, 22); } break;
                case "drift": Line(Steel, 2, 5, 28, 5, 5, 21, 5, 21, 28); Line(Bad, 3, 5, 28, 13, 5, 29, 5, 21, 28); break;
                case "clear": Line(Steel, 3, 4, 8, 28, 8); Line(Bad, 3.5, 10, 15, 22, 27); Line(Bad, 3.5, 22, 15, 10, 27); break;
                case "utilisation": Frame(Bad, Good, Warn); break;
                case "status": Frame(Good, Good, Good); g.DrawEllipse(new SolidColorBrush(Bad), null, new Point(24, 24), 7, 7); break;
                case "sections": Frame(Blue, Blue, Warn); Line(Good, 3, 6, 27, 26, 17); break;
                case "store": Shape(Blue, "M5,4 H24 L28,8 V28 H5 Z", 60); Line(Blue, 2.5, 10, 4, 10, 11); Line(Blue, 2.5, 21, 4, 21, 11); Line(Good, 3.5, 11, 20, 15, 24, 23, 16); break;
                case "pane": Shape(Steel, "M4,5 H28 V28 H4 Z", 25); Line(Warn, 3.5, 9, 11, 23, 11); Line(Good, 3.5, 9, 17, 19, 17); Line(Good, 3.5, 9, 23, 15, 23); break;
                case "member": Shape(Bad, "M4,10 Q16,30 28,10 Z"); Line(Steel, 3, 4, 10, 28, 10); Line(Steel, 2.5, 4, 27, 28, 27); Line(Blue, 2, 16, 4, 16, 28); break;
                default: // the 3D window's cube
                    Shape(Color.FromRgb(150, 190, 235), "M16,3 L29,9.5 L16,16 L3,9.5 Z", 255); Shape(Color.FromRgb(70, 120, 185), "M3,9.5 L16,16 L16,30 L3,23.5 Z", 255); Shape(Color.FromRgb(105, 155, 215), "M29,9.5 L16,16 L16,30 L29,23.5 Z", 255); break;
            }
        }
        var b = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        b.Render(d);
        b.Freeze();
        return b;
    }
}

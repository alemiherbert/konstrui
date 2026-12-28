using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Konstrui.Revit.Window;

/// <summary>The pictures on the ribbon's buttons: a small steel frame in different lights. Drawn here, so no picture files have to ship.</summary>
internal static class Pictures
{
    private static readonly Color Steel = Color.FromRgb(70, 84, 104), Good = Color.FromRgb(44, 140, 85), Warn = Color.FromRgb(227, 157, 12), Bad = Color.FromRgb(208, 45, 30), Blue = Color.FromRgb(60, 120, 200);

    /// <param name="size">Pixels: 32 for a large button, 16 for a small one.</param>
    public static BitmapSource Of(string name, int size)
    {
        var d = new DrawingVisual();
        using (var g = d.RenderOpen())
        {
            g.PushTransform(new ScaleTransform(size / 32.0, size / 32.0));
            void Line(Color c, double w, double x0, double y0, double x1, double y1) => g.DrawLine(new Pen(new SolidColorBrush(c), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, new Point(x0, y0), new Point(x1, y1));
            void Shape(Color c, string path, byte clear = 255) => g.DrawGeometry(new SolidColorBrush(Color.FromArgb(clear, c.R, c.G, c.B)), new Pen(new SolidColorBrush(c), 1.2), Geometry.Parse(path));
            void Frame(Color left, Color right, Color top, Color floor) { Line(left, 3, 5, 5, 5, 28); Line(right, 3, 27, 5, 27, 28); Line(top, 3, 5, 5, 27, 5); Line(floor, 3, 5, 16, 27, 16); }
            switch (name)
            {
                case "analyse": Frame(Steel, Steel, Steel, Steel); Line(Good, 4, 13, 23, 18, 28); Line(Good, 4, 18, 28, 28, 15); break;
                case "show": Line(Steel, 3, 4, 8, 28, 8); Shape(Bad, "M4,8 Q16,40 28,8 Z", 90); break;
                case "keep": Shape(Blue, "M5,4 H24 L28,8 V28 H5 Z", 60); Line(Blue, 2.5, 10, 4, 10, 11); Line(Blue, 2.5, 21, 4, 21, 11); Line(Good, 3.5, 11, 20, 15, 24); Line(Good, 3.5, 15, 24, 23, 16); break;
                case "pane": Shape(Steel, "M4,5 H28 V28 H4 Z", 25); Line(Warn, 3.5, 9, 11, 23, 11); Line(Good, 3.5, 9, 17, 19, 17); Line(Good, 3.5, 9, 23, 15, 23); break;
                default: // the 3D window's cube
                    Shape(Color.FromRgb(150, 190, 235), "M16,3 L29,9.5 L16,16 L3,9.5 Z"); Shape(Color.FromRgb(70, 120, 185), "M3,9.5 L16,16 L16,30 L3,23.5 Z"); Shape(Color.FromRgb(105, 155, 215), "M29,9.5 L16,16 L16,30 L29,23.5 Z"); break;
            }
        }
        var b = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        b.Render(d);
        b.Freeze();
        return b;
    }
}

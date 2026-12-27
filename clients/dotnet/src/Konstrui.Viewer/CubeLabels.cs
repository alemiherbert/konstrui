using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Numerics;
using Konstrui.Scene;
using Matrix = System.Drawing.Drawing2D.Matrix;

namespace Konstrui.Viewer;

/// <summary>
/// Everything on the view cube that is easier painted than built: the six words, the insides of the
/// compass letters and the soft shadow. One picture of ink, one byte a pixel, laid out as
/// <see cref="ViewCube"/> says. Made once.
/// </summary>
internal static class CubeLabels
{
    private const int Cell = 256;
    public const int Width = ViewCube.LabelColumns * Cell, Height = ViewCube.LabelRows * Cell;

    // Revit's lettering is a condensed bold that Windows does not have. Segoe UI Bold, narrowed, spaced
    // and a little heavier, comes out the same at the size of the cube. In half sides of the cube.
    private const float WordHeight = 0.415f, WordNarrowed = 0.655f, WordSpacing = 0.044f, WordWeight = 0.006f;
    private const float LetterHeight = 0.75f;
    private const float ShadowEnd = 1.70f, ShadowSoft = 1.06f;

    private static readonly Lazy<byte[]> Picture = new(Make);
    public static byte[] Pixels => Picture.Value;

    /// <summary>The outlines of N, E, S and W, for <see cref="ViewCube.LetterOutlines"/>.</summary>
    public static IReadOnlyList<IReadOnlyList<Vector2[]>> LetterOutlines { get; } = ViewCube.Letters.Select(Outline).ToArray();

    private static unsafe byte[] Make()
    {
        using var picture = new Bitmap(Width, Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(picture))
        {
            g.Clear(Color.Black);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var wordFont = new Glyphs("Segoe UI", g);
            using var weight = new Pen(Color.White, 2 * WordWeight * Cell / 2) { LineJoin = LineJoin.Round };
            for (var i = 0; i < ViewCube.Words.Count; i++)
            {
                using var word = Word(wordFont, ViewCube.Words[i]);
                word.Transform(Place(i, ViewCube.WordCell));
                g.FillPath(Brushes.White, word);
                g.DrawPath(weight, word);
            }
            using var letterFont = new Glyphs("Arial", g);
            for (var i = 0; i < ViewCube.Letters.Count; i++)
            {
                using var letter = Letter(letterFont, ViewCube.Letters[i][0]);
                letter.Transform(Place(ViewCube.LetterLabel + i, ViewCube.LetterCell));
                g.FillPath(Brushes.White, letter);
            }
        }

        var ink = new byte[Width * Height];
        var bits = picture.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (var y = 0; y < Height; y++)
            {
                var row = (byte*)bits.Scan0 + y * bits.Stride;
                for (var x = 0; x < Width; x++) ink[y * Width + x] = row[4 * x];
            }
        }
        finally { picture.UnlockBits(bits); }
        Shadow(ink);
        return ink;
    }

    /// <summary>The cube's footprint, blurred: full under its middle, gone at <see cref="ShadowEnd"/>.</summary>
    private static void Shadow(byte[] ink)
    {
        static float Left(int i)
        {
            var away = MathF.Abs((i + 0.5f) / Cell * 2 - 1) * ViewCube.ShadowCell;
            var t = Math.Clamp((ShadowEnd - away) / ShadowSoft, 0, 1);
            return t * t * (3 - 2 * t);
        }
        int x0 = ViewCube.ShadowLabel % ViewCube.LabelColumns * Cell, y0 = ViewCube.ShadowLabel / ViewCube.LabelColumns * Cell;
        for (var y = 0; y < Cell; y++)
            for (var x = 0; x < Cell; x++) ink[(y0 + y) * Width + x0 + x] = (byte)MathF.Round(255 * Left(x) * Left(y));
    }

    /// <summary>A compass letter about its own middle, in half sides of the cube, y down.</summary>
    private static GraphicsPath Letter(Glyphs font, char c)
    {
        var letter = font.Shape(c, LetterHeight, 1);
        var b = letter.GetBounds();
        using var middle = new Matrix(1, 0, 0, 1, -(b.Left + b.Right) / 2, -(b.Top + b.Bottom) / 2);
        letter.Transform(middle);
        return letter;
    }

    private static IReadOnlyList<Vector2[]> Outline(string letter)
    {
        using var on = Graphics.FromHwnd(IntPtr.Zero);
        using var font = new Glyphs("Arial", on);
        using var path = Letter(font, letter[0]);
        path.Flatten(null, 0.004f);
        var lines = new List<List<Vector2>>();
        for (var i = 0; i < path.PointCount; i++)
        {
            if ((path.PathTypes[i] & 7) == 0) lines.Add(new List<Vector2>()); // a new line begins
            lines[^1].Add(new Vector2(path.PathPoints[i].X, -path.PathPoints[i].Y));
        }
        return lines.Select(l => l.ToArray()).ToArray();
    }

    /// <summary>A word about its own middle, in half sides of the cube, y down.</summary>
    private static GraphicsPath Word(Glyphs font, string text)
    {
        var height = WordHeight - 2 * WordWeight;
        var word = new GraphicsPath { FillMode = FillMode.Winding };
        var x = -(text.Sum(c => font.Advance(c, height, WordNarrowed) + WordSpacing) - WordSpacing) / 2;
        foreach (var c in text)
        {
            using var letter = font.Shape(c, height, WordNarrowed);
            using (var along = new Matrix(1, 0, 0, 1, x, 0)) letter.Transform(along);
            word.AddPath(letter, false);
            x += font.Advance(c, height, WordNarrowed) + WordSpacing;
        }
        return word;
    }

    /// <summary>From half sides of the cube to the pixels of a cell that covers this much of it.</summary>
    private static Matrix Place(int label, float covers)
    {
        var k = Cell / (2 * covers);
        return new Matrix(k, 0, 0, k, (label % ViewCube.LabelColumns + 0.5f) * Cell, (label / ViewCube.LabelColumns + 0.5f) * Cell);
    }

    /// <summary>The outlines of a bold font's letters, measured by the height of its capitals.</summary>
    private sealed class Glyphs : IDisposable
    {
        private const float Em = 1000;
        private readonly FontFamily _family;
        private readonly Font _font;
        private readonly Graphics _on;
        private readonly RectangleF _capital;

        public Glyphs(string name, Graphics on)
        {
            try { _family = new FontFamily(name); }
            catch (ArgumentException) { _family = new FontFamily(System.Drawing.Text.GenericFontFamilies.SansSerif); }
            _font = new Font(_family, Em, FontStyle.Bold, GraphicsUnit.Pixel);
            _on = on;
            using var h = Raw('H');
            _capital = h.GetBounds();
        }

        private GraphicsPath Raw(char c)
        {
            var p = new GraphicsPath();
            p.AddString(c.ToString(), _family, (int)FontStyle.Bold, Em, PointF.Empty, StringFormat.GenericTypographic);
            return p;
        }

        /// <summary>A letter with capitals this high, standing at x = 0, half its height above and below y = 0.</summary>
        public GraphicsPath Shape(char c, float height, float narrowed)
        {
            var p = Raw(c);
            var k = height / _capital.Height;
            using var m = new Matrix(k * narrowed, 0, 0, k, 0, -(_capital.Top + _capital.Height / 2) * k);
            p.Transform(m);
            return p;
        }

        public float Advance(char c, float height, float narrowed) =>
            _on.MeasureString(c.ToString(), _font, PointF.Empty, StringFormat.GenericTypographic).Width * height / _capital.Height * narrowed;

        public void Dispose()
        {
            _font.Dispose();
            _family.Dispose();
        }
    }
}

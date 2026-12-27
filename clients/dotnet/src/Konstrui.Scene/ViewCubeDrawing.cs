using System.Numerics;
using System.Runtime.InteropServices;

namespace Konstrui.Scene;

/// <summary>
/// A corner of a shape drawn over the scene. X and Y run from -1 to 1 over the picture, y up; Z is how
/// far away it is (1 is normal), so words on slanted faces keep their shape. The label picture's
/// coverage mixes Fill into Ink.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct OverlayVertex(Vector3 Position, Vector2 Label, Rgba Fill, Rgba Ink)
{
    public const int SizeInBytes = 28, OffsetLabel = 12, OffsetFill = 20, OffsetInk = 24;
}

public sealed partial class ViewCube
{
    /// <summary>The label picture: cells in rows. First the six faces' words, then the four letters, the shadow, and an empty one.</summary>
    public const int LabelColumns = 4, LabelRows = 3, LetterLabel = 6, ShadowLabel = 10, EmptyLabel = 11;

    /// <summary>In the order of the cells.</summary>
    public static IReadOnlyList<string> Words { get; } = new[] { "FRONT", "BACK", "RIGHT", "LEFT", "TOP", "BOTTOM" };
    public static IReadOnlyList<string> Letters { get; } = new[] { "N", "E", "S", "W" };

    /// <summary>How much of the cube's world a cell covers, from its middle, in half sides: a face, a letter, the shadow.</summary>
    public const float WordCell = 1, LetterCell = 0.62f, ShadowCell = 1.75f;

    /// <summary>The outlines of the four letters, closed lines about each one's middle, in half sides of the cube, y up. Drawn as lines, so they are one pixel wide at any size and slant.</summary>
    public IReadOnlyList<IReadOnlyList<Vector2[]>> LetterOutlines { get; set; } = Array.Empty<IReadOnlyList<Vector2[]>>();

    private const float LineWidth = 1.15f; // pixels

    // The sides' grey follows height alone: lightest on top. Tints multiply it.
    private const float MiddleGrey = 202, GreyRise = 24.5f;
    private static readonly Vector3 NoTint = Vector3.One, NearestTint = new(0.8325f, 0.8675f, 0.912f), LitTint = new(0.801f, 0.949f, 1.0715f);

    private static readonly Rgba WordInk = new(35, 43, 54, 193), CubeLine = Grey(112), LitLine = new(0, 96, 191), LitFill = new(185, 215, 243);
    private static readonly Rgba RingFill = Grey(225, 171), LitRingFill = new(157, 198, 239, 171), RingLine = Grey(127);
    private static readonly Rgba LetterFill = Grey(213), LetterLine = Grey(66), LitLetterFill = new(130, 185, 241), LitLetterLine = new(40, 68, 98);
    private static readonly Rgba ShadowInk = new(0, 0, 0, 128);

    /// <summary>How solid the whole of it is drawn: half when the mouse is elsewhere (0), fully when it is near (1).</summary>
    public static float Opacity(float awake) => 0.5f + 0.5f * Math.Clamp(awake, 0, 1);

    /// <summary>
    /// The triangles to draw into its square, three corners each, back to front. The picture is then
    /// laid over the scene as one, with <see cref="Opacity"/>, so the cube hides its own compass even
    /// when half clear.
    /// </summary>
    /// <param name="over">What the mouse is on.</param>
    /// <param name="awake">0 when the mouse is elsewhere, 1 when it is near.</param>
    public void Build(OrbitCamera camera, CubeSpot over, float awake, List<OverlayVertex> to)
    {
        to.Clear();
        if (Side <= 0) return;
        camera = Seen(camera);
        Vector3 right = camera.Right, up = camera.Up, ahead = camera.Forward, eye = -ahead * EyeDistance;
        var pixel = 2f / Side;
        var none = Cell(EmptyLabel).Middle;
        var fromAbove = eye.Z > RingHeight;

        // ---------- What everything is made of ----------

        Vector3 See(Vector3 p)
        {
            var away = 1 + Vector3.Dot(p, ahead) / EyeDistance;
            return new Vector3(Vector3.Dot(p, right) * HalfSide / away, Vector3.Dot(p, up) * HalfSide / away, away);
        }
        void Corner(Vector3 at, Vector2 label, Rgba fill, Rgba ink) => to.Add(new OverlayVertex(at, label, fill, ink));
        void Flat(Vector2 a, Vector2 b, Vector2 c, Rgba fill)
        {
            foreach (var p in (ReadOnlySpan<Vector2>)[a, b, c]) Corner(new Vector3(p, 1), none, fill, fill);
        }
        void Line(Vector2 a, Vector2 b, Rgba colour)
        {
            var along = b - a;
            if (along.LengthSquared() < 1e-10f) return;
            along = Vector2.Normalize(along) * (LineWidth * pixel / 2);
            var side = new Vector2(-along.Y, along.X);
            a -= along; // past the ends by half its width, so corners close
            b += along;
            Flat(a + side, b + side, b - side, colour);
            Flat(a + side, b - side, a - side, colour);
        }
        void Edge(Vector3 a, Vector3 b, Rgba colour)
        {
            Vector3 p = See(a), q = See(b);
            Line(new Vector2(p.X, p.Y), new Vector2(q.X, q.Y), colour);
        }
        void Closed(ReadOnlySpan<Vector2> points, Rgba colour)
        {
            for (var i = 0; i < points.Length; i++) Line(points[i], points[(i + 1) % points.Length], colour);
        }
        void Fan(ReadOnlySpan<Vector2> points, Rgba fill)
        {
            for (var i = 2; i < points.Length; i++) Flat(points[0], points[i - 1], points[i], fill);
        }
        // A cell of the label picture laid on a flat part of the cube's world.
        void Sheet(Vector3 middle, Vector3 across, Vector3 along, int label, Rgba back, Rgba ink)
        {
            var (min, max, _) = Cell(label);
            var a = (See(middle - across + along), min);
            var b = (See(middle + across + along), new Vector2(max.X, min.Y));
            var c = (See(middle + across - along), max);
            var d = (See(middle - across - along), new Vector2(min.X, max.Y));
            foreach (var (at, l) in (ReadOnlySpan<(Vector3, Vector2)>)[a, b, c, a, c, d]) Corner(at, l, back, ink);
        }

        // ---------- The compass ----------

        const int parts = 96;
        var ringLit = over is { Part: CubePart.Compass, IsView: false };
        Vector3 On(int i, float r) => new(MathF.Cos(i * MathF.Tau / parts) * r, MathF.Sin(i * MathF.Tau / parts) * r, RingHeight);
        void Ring()
        {
            if (!ShowCompass) return;
            var fill = ringLit ? LitRingFill : RingFill;
            for (var i = 0; i < parts; i++)
            {
                foreach (var p in (ReadOnlySpan<Vector3>)[On(i, RingInner), On(i, RingOuter), On(i + 1, RingOuter), On(i, RingInner), On(i + 1, RingOuter), On(i + 1, RingInner)])
                    Corner(See(p), none, fill, fill);
            }
        }
        void RingLinesAndLetters()
        {
            if (!ShowCompass) return;
            for (var i = 0; i < parts; i++)
            {
                Edge(On(i, RingInner), On(i + 1, RingInner), ringLit ? LitLine : RingLine);
                Edge(On(i, RingOuter), On(i + 1, RingOuter), ringLit ? LitLine : RingLine);
            }
            for (var i = 0; i < Winds.Length; i++)
            {
                var on = over == new CubeSpot(CubePart.Compass, Winds[i].East, Winds[i].North);
                var middle = (East * Winds[i].East + North * Winds[i].North) * LetterAt + Vector3.UnitZ * RingHeight;
                Rgba inside = on ? LitLetterFill : LetterFill, line = on ? LitLetterLine : LetterLine;
                var along = fromAbove ? North : -North; // from below they would read backwards
                Sheet(middle, East * LetterCell, along * LetterCell, LetterLabel + i, inside with { A = 0 }, inside);
                if (i >= LetterOutlines.Count) continue;
                foreach (var outline in LetterOutlines[i])
                    for (var k = 0; k < outline.Length; k++)
                    {
                        Vector2 p = outline[k], q = outline[(k + 1) % outline.Length];
                        Edge(middle + East * p.X + along * p.Y, middle + East * q.X + along * q.Y, line);
                    }
            }
        }

        // ---------- The cube ----------

        void Sides()
        {
            var nearest = NearestSeen(camera);
            var nearestTint = Vector3.Lerp(NoTint, NearestTint, Opacity(awake)); // fades with the rest
            ReadOnlySpan<float> steps = [-1, -Middle, Middle, 1];
            for (var i = 0; i < Faces.Length; i++)
            {
                var f = Faces[i];
                if (!Shows(f.Out, eye)) continue;
                for (var x = 0; x < 3; x++)
                    for (var y = 0; y < 3; y++)
                    {
                        var place = Spot(CubePart.Cube, f.Out + f.Right * (x - 1) + f.Up * (y - 1));
                        var tint = place == over ? LitTint : place == nearest ? nearestTint : NoTint;
                        void At(float a, float b)
                        {
                            var p = f.Out + f.Right * a + f.Up * b;
                            var paint = Solid(new Vector3(MiddleGrey + GreyRise * p.Z) * tint);
                            Corner(See(p), none, paint, paint);
                        }
                        float a0 = steps[x], a1 = steps[x + 1], b0 = steps[y], b1 = steps[y + 1];
                        At(a0, b0); At(a1, b0); At(a1, b1);
                        At(a0, b0); At(a1, b1); At(a0, b1);
                    }
            }
        }
        void WordsAndEdges()
        {
            for (var i = 0; i < Faces.Length; i++)
                if (Shows(Faces[i].Out, eye)) Sheet(Faces[i].Out, Faces[i].Right * WordCell, Faces[i].Up * WordCell, i, WordInk with { A = 0 }, WordInk);
            foreach (var f in Faces)
                if (Shows(f.Out, eye)) Outline(f, -1, 1, -1, 1, CubeLine);
            ReadOnlySpan<float> steps = [-1, -Middle, Middle, 1];
            if (over.Part == CubePart.Cube)
                foreach (var f in Faces)
                {
                    if (!Shows(f.Out, eye) || Vector3.Dot(f.Out, over.Direction) < 0.5f) continue;
                    int x = (int)MathF.Round(Vector3.Dot(f.Right, over.Direction)) + 1, y = (int)MathF.Round(Vector3.Dot(f.Up, over.Direction)) + 1;
                    Outline(f, steps[x], steps[x + 1], steps[y], steps[y + 1], LitLine);
                }
        }
        void Outline((Vector3 Out, Vector3 Right, Vector3 Up) f, float a0, float a1, float b0, float b1, Rgba colour)
        {
            Vector3 On(float a, float b) => f.Out + f.Right * a + f.Up * b;
            Edge(On(a0, b0), On(a1, b0), colour);
            Edge(On(a1, b0), On(a1, b1), colour);
            Edge(On(a1, b1), On(a0, b1), colour);
            Edge(On(a0, b1), On(a0, b0), colour);
        }

        // ---------- The small parts, which show only when it is awake ----------

        var shown = Math.Clamp(awake, 0, 1) / Opacity(awake);
        Rgba Faded(Rgba c) => c with { A = (byte)MathF.Round(c.A * shown) };
        static Vector2 Small(float x, float y) => new(x / SmallUnit, -y / SmallUnit);
        static Vector2 Mirrored(Vector2 p) => new(p.Y, p.X); // from the left roll arrow to the right one

        void Home()
        {
            var on = over.Part == CubePart.Home;
            Rgba fill = Faded(on ? new Rgba(191, 218, 244) : Grey(229)), line = Faded(on ? new Rgba(13, 103, 194) : Grey(117));
            Vector2 P(float x, float y) => Small(HomeAt.X + x, HomeAt.Y + y);
            ReadOnlySpan<Vector2> house = [P(0, -10.9f), P(11, -0.2f), P(11, 0.8f), P(9, 0.8f), P(9, 10.8f), P(-9, 10.8f), P(-9, 0.8f), P(-11, 0.8f), P(-11, -0.2f)];
            Fan(house, fill);
            Fan([P(-2.5f, 1.3f), P(2.5f, 1.3f), P(2.5f, 10.8f), P(-2.5f, 10.8f)], line);
            Closed(house, line);
        }
        void Menu()
        {
            var on = over.Part == CubePart.Menu;
            Rgba fill = Faded(on ? new Rgba(191, 218, 244) : Grey(232)), line = Faded(on ? new Rgba(13, 103, 194) : Grey(119));
            Vector2 P(float x, float y) => Small(MenuAt.X + x, MenuAt.Y + y);
            ReadOnlySpan<Vector2> bar = [P(-8, -7), P(8, -7), P(8, -3), P(-8, -3)], tip = [P(-8, -2), P(8, -2), P(0, 7)];
            Fan(tip, fill);
            Line(tip[0], tip[1], Faded(Grey(183)));
            Line(tip[0], tip[2], line);
            Line(tip[1], tip[2], line);
            Fan(bar, fill);
            Closed(bar, line);
        }
        void Roll(CubePart part)
        {
            var on = over.Part == part;
            Rgba fill = Faded(on ? LitFill : Grey(235)), line = Faded(on ? new Rgba(6, 99, 192) : Grey(127));
            const int bends = 14;
            const float inner = 30.8f, outer = 38.9f, back = -2.55f, end = 52.5f * MathF.PI / 180;
            Vector2 P(float x, float y) => part == CubePart.RollLeft ? Small(RollAt.X + x, RollAt.Y + y) : Mirrored(Small(RollAt.X + x, RollAt.Y + y));
            Vector2 Bend(float r, int i)
            {
                var start = MathF.Acos(back / r);
                var a = start + (end - start) * i / bends;
                return P(MathF.Cos(a) * r, -MathF.Sin(a) * r);
            }
            Vector2 low = P(back, -27.4f), point = P(back - 9, -36f), high = P(back, -44.6f);
            Flat(low, point, high, fill);
            var round = new List<Vector2> { low, point, high };
            for (var i = 0; i <= bends; i++) round.Add(Bend(outer, i));
            for (var i = bends; i >= 0; i--) round.Add(Bend(inner, i));
            for (var i = 0; i < bends; i++)
            {
                Flat(Bend(inner, i), Bend(outer, i), Bend(outer, i + 1), fill);
                Flat(Bend(inner, i), Bend(outer, i + 1), Bend(inner, i + 1), fill);
            }
            Closed(CollectionsMarshal.AsSpan(round), line);
        }
        void Arrows()
        {
            foreach (var way in Ways)
            {
                if (ArrowTo(camera, way) is not { } face) continue;
                var on = over == Spot(CubePart.Arrow, face);
                Rgba fill = Faded(on ? new Rgba(181, 214, 242) : Grey(226)), line = Faded(on ? LitLine : CubeLine);
                Vector2 side = new Vector2(-way.Y, way.X) * (8.5f / SmallUnit), far = way * (57.5f / SmallUnit);
                ReadOnlySpan<Vector2> arrow = [way * (49.5f / SmallUnit), far + side, far - side];
                Fan(arrow, fill);
                Closed(arrow, line);
            }
        }

        if (fromAbove)
        {
            Ring();
            RingLinesAndLetters();
            Sheet(Vector3.UnitZ * RingHeight, Vector3.UnitX * ShadowCell, Vector3.UnitY * ShadowCell, ShadowLabel, ShadowInk with { A = 0 }, ShadowInk);
            Sides();
            WordsAndEdges();
        }
        else
        {
            // The compass passes in front, but leaves the cube's words and edges clear.
            Sides();
            Ring();
            WordsAndEdges();
            RingLinesAndLetters();
        }
        if (shown <= 0) return;
        Home();
        Menu();
        if (!FacesASide(camera)) return;
        Arrows();
        Roll(CubePart.RollLeft);
        Roll(CubePart.RollRight);
    }

    private static (Vector2 Min, Vector2 Max, Vector2 Middle) Cell(int label)
    {
        var size = new Vector2(1f / LabelColumns, 1f / LabelRows);
        var min = new Vector2(label % LabelColumns, label / LabelColumns) * size;
        return (min, min + size, min + size / 2);
    }

    private static Rgba Grey(byte g, byte a = 255) => new(g, g, g, a);
    private static Rgba Solid(Vector3 c) => new((byte)MathF.Round(Math.Clamp(c.X, 0, 255)), (byte)MathF.Round(Math.Clamp(c.Y, 0, 255)), (byte)MathF.Round(Math.Clamp(c.Z, 0, 255)));
}

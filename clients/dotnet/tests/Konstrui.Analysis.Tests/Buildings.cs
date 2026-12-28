using Konstrui.Scene;

namespace Konstrui.Analysis.Tests;

/// <summary>Frames as Revit's side sends them.</summary>
internal static class Buildings
{
    public static readonly FrameSection Secondary = new("356x171x51UB", SectionShape.I, 0.355, 0.1715, 0.0074, 0.0115, 0.0102);
    public static readonly FrameSection Primary = new("457x191x67UB", SectionShape.I, 0.4534, 0.1899, 0.0085, 0.0127, 0.0102);
    public static readonly FrameSection Lower = new("254x254x107UC", SectionShape.I, 0.2667, 0.2588, 0.0128, 0.0205, 0.0127);
    public static readonly FrameSection Upper = new("254x254x73UC", SectionShape.I, 0.2541, 0.2546, 0.0086, 0.0142, 0.0127);
    public static readonly FrameSection Brace = new("CHS193.7x12.5", SectionShape.Pipe, 0.1937, 0.1937, 0.0125, 0.0125, 0);
    public static readonly FrameMaterial S355 = new("Steel, 50-355", true, 210_000, 0.3, 7850, 355);
    public static readonly Point3 Up = new(0, 0, 1), Along = new(1, 0, 0), Across = new(0, 1, 0);
    public const Directions Pinned = Directions.TurnY | Directions.TurnZ;
    public static readonly double[] Levels = { 4.2, 7.8, 11.4, 15.0, 18.6 };

    public static FrameInput Of(IEnumerable<FrameMember> members, IEnumerable<FrameFloor>? floors = null, IEnumerable<FrameSupport>? supports = null) =>
        new(members.ToArray(), new[] { Secondary, Primary, Lower, Upper, Brace }, new[] { S355 }, floors?.ToArray() ?? Array.Empty<FrameFloor>(), supports?.ToArray() ?? Array.Empty<FrameSupport>(), Array.Empty<string>());

    public static FrameMember Beam(string name, Point3 a, Point3 b, int section = 0, Directions ends = Pinned) => new(name.GetHashCode(), name, MemberRole.Beam, section, 0, a, b, Up, ends, ends);
    public static FrameMember Column(string name, double x, double y, double z0, double z1, int section = 2) => new(name.GetHashCode(), name, MemberRole.Column, section, 0, new(x, y, z0), new(x, y, z1), Across);
    public static FrameMember Diagonal(string name, Point3 a, Point3 b) => new(name.GetHashCode(), name, MemberRole.Brace, 4, 0, a, b, Up, Pinned, Pinned);
    public static FrameFloor Floor(double x0, double y0, double x1, double y1, double z, double weight = 3.5) =>
        new(1, $"Floor at {z}", new[] { new Point3[] { new(x0, y0, z), new(x1, y0, z), new(x1, y1, z), new(x0, y1, z) } }, weight);

    /// <summary>The five-storey building modelled in Revit on 28 December 2026: 30 × 18 m, columns every 7.5 and 6 m, braced on all four faces.</summary>
    public static FrameInput FiveStorey()
    {
        var m = new List<FrameMember>();
        for (var i = 0; i < 5; i++)
            for (var j = 0; j < 4; j++)
            {
                m.Add(Column($"C-{"ABCD"[j]}{i + 1}-1", 7.5 * i, 6 * j, 0, 7.8, 2));
                m.Add(Column($"C-{"ABCD"[j]}{i + 1}-2", 7.5 * i, 6 * j, 7.8, 18.6, 3));
            }
        for (var k = 0; k < 5; k++)
        {
            var (z0, z) = (k == 0 ? 0 : Levels[k - 1], Levels[k]);
            for (var i = 0; i < 5; i++) for (var j = 0; j < 3; j++) m.Add(Beam($"P{k + 2}-{i + 1}{"ABC"[j]}", new(7.5 * i, 6 * j, z), new(7.5 * i, 6 * j + 6, z), 1));
            for (var j = 0; j < 7; j++) for (var i = 0; i < 4; i++) m.Add(Beam($"S{k + 2}-{j + 1}-{i + 1}", new(7.5 * i, 3 * j, z), new(7.5 * i + 7.5, 3 * j, z)));
            var (a, b) = k % 2 == 0 ? (0, 1) : (1, 0);
            for (var f = 0; f < 2; f++)
            {
                m.Add(Diagonal($"BX{k + 1}-{f + 1}", new(7.5 + 7.5 * a, 18 * f, z0), new(7.5 + 7.5 * b, 18 * f, z)));
                m.Add(Diagonal($"BY{k + 1}-{f + 1}", new(30 * f, 6 + 6 * a, z0), new(30 * f, 6 + 6 * b, z)));
            }
        }
        return Of(m, Levels.Select(z => Floor(0, 0, 30, 18, z)));
    }
}

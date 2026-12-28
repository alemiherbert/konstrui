namespace Konstrui.Scene;

/// <summary>A point or direction, metres.</summary>
public readonly record struct Point3(double X, double Y, double Z)
{
    public static Point3 operator +(Point3 a, Point3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Point3 operator -(Point3 a, Point3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Point3 operator *(double s, Point3 a) => new(s * a.X, s * a.Y, s * a.Z);
    public double Dot(Point3 b) => X * b.X + Y * b.Y + Z * b.Z;
    public Point3 Cross(Point3 b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double Length => Math.Sqrt(Dot(this));
    public Point3 Unit() => Length is > 0 and var l ? 1 / l * this : this;
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);
}

/// <summary>What a section looks like, when its sizes are known.</summary>
public enum SectionShape : byte
{
    /// <summary>A shape Konstrui does not work out itself: Revit's own area and stiffness are used.</summary>
    Other,
    I,
    /// <summary>A rectangular tube.</summary>
    Tube,
    /// <summary>A round tube.</summary>
    Pipe,
    /// <summary>A solid rectangle.</summary>
    Bar,
    /// <summary>A solid round.</summary>
    Rod,
}

public enum MemberRole : byte { Other, Beam, Column, Brace }

/// <summary>Directions a member's end is free in, or a support holds: movement along x, y, z and turning about them.</summary>
[Flags]
public enum Directions : byte { None = 0, X = 1, Y = 2, Z = 4, TurnX = 8, TurnY = 16, TurnZ = 32, Pinned = X | Y | Z | TurnZ, All = 63 }

/// <summary>
/// A cross-section, sizes in metres: the depth along its web, the width across. Area and stiffness
/// (m², m⁴) are Revit's own, used only for <see cref="SectionShape.Other"/>.
/// </summary>
public sealed record FrameSection(string Name, SectionShape Shape, double Depth, double Width, double Web, double Flange, double Radius,
    double Area = 0, double Strong = 0, double Weak = 0, double Torsion = 0);

/// <summary>A material: E and yield strength in MPa (yield 0 when not known), density in kg/m³.</summary>
public sealed record FrameMaterial(string Name, bool Steel, double E, double Poisson, double Density, double Yield);

/// <summary>One member of the analytical model. <paramref name="Web"/> is the direction its depth runs in; the ends' free directions are in its own axes (x along it). <paramref name="Physical"/> is the real beam or column it stands for, or 0.</summary>
public sealed record FrameMember(long Element, string Name, MemberRole Role, int Section, int Material, Point3 Start, Point3 End, Point3 Web, Directions StartFree = 0, Directions EndFree = 0, long Physical = 0);

/// <summary>
/// A floor, roof or wall panel: its outline, then any openings, and its own weight in kN/m². The span is the
/// way a one-way slab carries its load, when Revit says (a metal deck has a direction); zero when not known.
/// </summary>
public sealed record FrameFloor(long Element, string Name, IReadOnlyList<Point3[]> Loops, double Weight, Point3 Span = default);

/// <summary>A support drawn in Revit, and what it holds (in the building's directions).</summary>
public sealed record FrameSupport(Point3 At, Directions Held);

/// <summary>What kind of load a load case holds, as Revit sorts them.</summary>
public enum LoadNature : byte { Other, Dead, Live, RoofLive, Snow, Wind, Temperature, Accidental, Seismic }

/// <summary>A load case of the Revit file.</summary>
public sealed record FrameCase(long Element, string Name, LoadNature Nature);

public enum LoadKind : byte { Point, Line, Area }

/// <summary>
/// A load drawn in Revit, in the building's directions: at a point (kN, kNm), along a line (kN/m, kNm/m; at its
/// two ends) or over an outline less any openings (kN/m²). A projected load is counted on the ground plan, as snow is.
/// The host is the analytical member or panel it belongs to, or 0.
/// </summary>
public sealed record FrameLoad(long Element, int Case, LoadKind Kind, IReadOnlyList<Point3[]> Where, Point3[] Force, Point3[] Moment, bool Projected = false, long Host = 0);

public enum LimitState : byte { Ultimate, Serviceability, Other }

/// <summary>A part of a load combination: a case and its factor.</summary>
public readonly record struct CasePart(int Case, double Factor);

/// <summary>A load combination of the Revit file, with any combinations inside it worked out to load cases.</summary>
public sealed record FrameCombination(long Element, string Name, LimitState State, IReadOnlyList<CasePart> Parts);

/// <summary>Load cases, the loads in them, and how they combine. Loads and combinations name a case by its place in the list; one with element 0 is not in Revit yet.</summary>
public sealed record FrameLoadings(IReadOnlyList<FrameCase> Cases, IReadOnlyList<FrameLoad> Loads, IReadOnlyList<FrameCombination> Combinations);

/// <summary>The structure as Revit's analytical model has it, for the analysis. Metres, kN, MPa.</summary>
public sealed record FrameInput(IReadOnlyList<FrameMember> Members, IReadOnlyList<FrameSection> Sections, IReadOnlyList<FrameMaterial> Materials,
    IReadOnlyList<FrameFloor> Floors, IReadOnlyList<FrameSupport> Supports, IReadOnlyList<string> Notes)
{
    public IReadOnlyList<FrameCase> Cases { get; init; } = Array.Empty<FrameCase>();
    public IReadOnlyList<FrameLoad> Loads { get; init; } = Array.Empty<FrameLoad>();
    public IReadOnlyList<FrameCombination> Combinations { get; init; } = Array.Empty<FrameCombination>();
    /// <summary>What is in the file but could not be read or used as it is. With any of these the frame is not called checked.</summary>
    public IReadOnlyList<string> Problems { get; init; } = Array.Empty<string>();

    public static readonly FrameInput Empty = new(Array.Empty<FrameMember>(), Array.Empty<FrameSection>(), Array.Empty<FrameMaterial>(), Array.Empty<FrameFloor>(), Array.Empty<FrameSupport>(), Array.Empty<string>());
}

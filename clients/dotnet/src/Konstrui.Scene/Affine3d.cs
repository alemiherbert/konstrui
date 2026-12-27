namespace Konstrui.Scene;

/// <summary>
/// A 3D affine transform in double precision: p' = R·p + T, with R's columns the images of the x,
/// y and z axes (as Revit's Transform: BasisX, BasisY, BasisZ, Origin). Kept in doubles while
/// exporting so far-from-origin models lose no precision before they are re-centred.
/// </summary>
public readonly record struct Affine3d(
    double Xx, double Xy, double Xz,
    double Yx, double Yy, double Yz,
    double Zx, double Zy, double Zz,
    double Tx, double Ty, double Tz)
{
    public static Affine3d Identity => new(1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0);

    public static Affine3d Translation(double x, double y, double z) => new(1, 0, 0, 0, 1, 0, 0, 0, 1, x, y, z);

    /// <summary>A rotation by <paramref name="radians"/> about the z axis.</summary>
    public static Affine3d RotationZ(double radians)
    {
        double c = Math.Cos(radians), s = Math.Sin(radians);
        return new(c, s, 0, -s, c, 0, 0, 0, 1, 0, 0, 0);
    }

    public static Affine3d Scale(double sx, double sy, double sz) => new(sx, 0, 0, 0, sy, 0, 0, 0, sz, 0, 0, 0);

    public (double X, double Y, double Z) OfPoint(double x, double y, double z) =>
        (Xx * x + Yx * y + Zx * z + Tx, Xy * x + Yy * y + Zy * z + Ty, Xz * x + Yz * y + Zz * z + Tz);

    public (double X, double Y, double Z) OfVector(double x, double y, double z) =>
        (Xx * x + Yx * y + Zx * z, Xy * x + Yy * y + Zy * z, Xz * x + Yz * y + Zz * z);

    /// <summary>This transform applied after <paramref name="inner"/>: (this ∘ inner)(p) = this(inner(p)).</summary>
    public Affine3d Then(Affine3d inner)
    {
        var x = OfVector(inner.Xx, inner.Xy, inner.Xz);
        var y = OfVector(inner.Yx, inner.Yy, inner.Yz);
        var z = OfVector(inner.Zx, inner.Zy, inner.Zz);
        var t = OfPoint(inner.Tx, inner.Ty, inner.Tz);
        return new(x.X, x.Y, x.Z, y.X, y.Y, y.Z, z.X, z.Y, z.Z, t.X, t.Y, t.Z);
    }

    /// <summary>Determinant of R; negative for a mirrored family instance.</summary>
    public double Determinant =>
        Xx * (Yy * Zz - Zy * Yz) - Yx * (Xy * Zz - Zy * Xz) + Zx * (Xy * Yz - Yy * Xz);

    public bool IsFinite =>
        double.IsFinite(Xx) && double.IsFinite(Xy) && double.IsFinite(Xz) &&
        double.IsFinite(Yx) && double.IsFinite(Yy) && double.IsFinite(Yz) &&
        double.IsFinite(Zx) && double.IsFinite(Zy) && double.IsFinite(Zz) &&
        double.IsFinite(Tx) && double.IsFinite(Ty) && double.IsFinite(Tz);
}

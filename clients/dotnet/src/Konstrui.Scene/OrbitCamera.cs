using System.Numerics;

namespace Konstrui.Scene;

/// <summary>
/// An orbiting camera around a target point, z up (as Revit). Right-handed view, in perspective or
/// in parallel projection (Revit's usual 3D view), with reversed depth: 1 nearest, falling toward 0
/// with distance, which keeps depth precise across a whole building without z-fighting. Matrices
/// are for row vectors (p × M), as HLSL's mul(float4(p, 1), M) with a row_major matrix.
/// </summary>
public sealed class OrbitCamera
{
    private float _distance = 10f;
    private float _pitch = 0.5f;

    public Vector3 Target { get; set; }

    /// <summary>Angle around z, radians (0 looks along +y from the -y side).</summary>
    public float Yaw { get; set; } = -0.7f;

    /// <summary>Angle above the horizon, radians, kept within ±90° (straight up and down).</summary>
    public float Pitch
    {
        get => _pitch;
        set => _pitch = float.IsFinite(value) ? Math.Clamp(value, -MaxPitch, MaxPitch) : _pitch;
    }

    public float Distance
    {
        get => _distance;
        set => _distance = float.IsFinite(value) ? Math.Clamp(value, MinDistance, MaxDistance) : _distance;
    }

    /// <summary>The picture turned about its middle, radians, anticlockwise. 0 keeps the building upright.</summary>
    public float Roll { get; set; }

    /// <summary>Parallel projection, where things far away look no smaller. What lies at the target's distance keeps its size.</summary>
    public bool Parallel { get; set; }

    /// <summary>For parallel projection: how far from the target there is anything to see, before and behind it.</summary>
    public float Reach { get; set; }

    /// <summary>Vertical field of view, radians.</summary>
    public float FieldOfView { get; set; } = 45f * MathF.PI / 180f;

    public const float MaxPitch = MathF.PI / 2;
    public const float MinDistance = 0.01f;
    public const float MaxDistance = 1e6f;

    public Vector3 Forward
    {
        get
        {
            float cp = MathF.Cos(Pitch), sp = MathF.Sin(Pitch);
            return Vector3.Normalize(new Vector3(MathF.Sin(Yaw) * cp, MathF.Cos(Yaw) * cp, -sp));
        }
    }

    public Vector3 Eye => Target - Forward * Distance;

    public Vector3 Right
    {
        get
        {
            var level = new Vector3(MathF.Cos(Yaw), -MathF.Sin(Yaw), 0); // from the yaw alone, so it holds when looking straight down
            return Roll == 0 ? level : level * MathF.Cos(Roll) - Vector3.Cross(level, Forward) * MathF.Sin(Roll);
        }
    }

    public Vector3 Up => Vector3.Cross(Right, Forward);

    /// <summary>Near plane distance: small next to the view distance, never zero.</summary>
    public float Near => Math.Clamp(Distance * 1e-3f, 1e-3f, 1f);

    /// <summary>Half the depth a parallel view covers. No more than needed: depth is spread evenly over it.</summary>
    private float HalfDepth => Reach > 0 ? Reach : 4 * Distance;

    public Matrix4x4 View => Matrix4x4.CreateLookAt(Parallel ? Target - Forward * HalfDepth : Eye, Target, Up);

    public Matrix4x4 Projection(float aspect) => Parallel
        ? ReversedParallel(Distance * MathF.Tan(FieldOfView / 2), aspect, 2 * HalfDepth)
        : ReversedInfinitePerspective(FieldOfView, aspect, Near);

    public Matrix4x4 ViewProjection(float aspect) => View * Projection(aspect);

    /// <summary>
    /// Right-handed perspective, depth 1 at <paramref name="near"/>, 0 at infinity (D3D clip space,
    /// depth test "greater").
    /// </summary>
    public static Matrix4x4 ReversedInfinitePerspective(float fovY, float aspect, float near)
    {
        if (!(aspect > 0) || !float.IsFinite(aspect)) aspect = 1;
        var f = 1f / MathF.Tan(fovY / 2);
        return new Matrix4x4(
            f / aspect, 0, 0, 0,
            0, f, 0, 0,
            0, 0, 0, -1,
            0, 0, near, 0);
    }

    /// <summary>Right-handed parallel projection, depth 1 at the camera and 0 at <paramref name="depth"/> (reversed, as in perspective).</summary>
    public static Matrix4x4 ReversedParallel(float halfHeight, float aspect, float depth)
    {
        if (!(aspect > 0) || !float.IsFinite(aspect)) aspect = 1;
        return new Matrix4x4(
            1 / (halfHeight * aspect), 0, 0, 0,
            0, 1 / halfHeight, 0, 0,
            0, 0, 1 / depth, 0,
            0, 0, 1, 1);
    }

    /// <summary>Looks at the whole of <paramref name="bounds"/> from the current direction, as close as it goes.</summary>
    public void Fit(SceneBounds bounds, float aspect)
    {
        if (bounds.IsEmpty) { Target = Vector3.Zero; Distance = 10; return; }
        if (!(aspect > 0) || !float.IsFinite(aspect)) aspect = 1;
        Target = bounds.Center;
        float high = MathF.Tan(FieldOfView / 2), wide = high * aspect, far = 0.05f;
        Vector3 right = Right, up = Up, ahead = Forward;
        foreach (var corner in bounds.Corners())
        {
            var o = corner - Target;
            var nearer = Parallel ? 0 : Vector3.Dot(o, ahead); // in perspective what is nearer looks bigger
            far = MathF.Max(far, MathF.Max(MathF.Abs(Vector3.Dot(o, right)) / wide, MathF.Abs(Vector3.Dot(o, up)) / high) - nearer);
        }
        Distance = far * 1.05f;
    }

    /// <summary>
    /// Shows the whole of <paramref name="bounds"/> with room to turn it any way, so it is equally big
    /// from every side. Revit does this when its view cube is clicked.
    /// </summary>
    public void FitAllRound(SceneBounds bounds, float aspect)
    {
        if (bounds.IsEmpty) { Target = Vector3.Zero; Distance = 10; return; }
        if (!(aspect > 0) || !float.IsFinite(aspect)) aspect = 1;
        Target = bounds.Center;
        var narrow = MathF.Tan(FieldOfView / 2) * MathF.Min(aspect, 1); // half the shorter side, at a distance of 1
        const float room = 1.0105f; // read from a view of Revit 2025
        // In perspective a ball looks bigger than its radius at that distance.
        Distance = MathF.Max(bounds.Radius * room * (Parallel ? 1 / narrow : MathF.Sqrt(1 + 1 / (narrow * narrow))), 0.05f);
    }

    /// <summary>Turns the camera so the scene follows the mouse by this many pixels.</summary>
    public void Orbit(float dxPixels, float dyPixels, float radiansPerPixel = 0.008f)
    {
        if (Roll != 0)
        {
            // The picture is turned: so is what "sideways" means for the building.
            float c = MathF.Cos(Roll), s = MathF.Sin(Roll);
            (dxPixels, dyPixels) = (dxPixels * c - dyPixels * s, dxPixels * s + dyPixels * c);
        }
        Yaw += dxPixels * radiansPerPixel;
        Pitch += dyPixels * radiansPerPixel;
    }

    /// <summary>Turns about <paramref name="pivot"/>, which stays where it is on screen. Revit turns about the centre of the model.</summary>
    public void OrbitAround(Vector3 pivot, float dxPixels, float dyPixels, float radiansPerPixel = 0.008f)
    {
        var off = Target - pivot;
        float right = Vector3.Dot(off, Right), up = Vector3.Dot(off, Up), ahead = Vector3.Dot(off, Forward);
        Orbit(dxPixels, dyPixels, radiansPerPixel);
        Target = pivot + Right * right + Up * up + Forward * ahead;
    }

    public OrbitCamera Copy() => (OrbitCamera)MemberwiseClone();

    /// <summary>Moves the target so the scene follows the mouse by this many pixels.</summary>
    public void Pan(float dxPixels, float dyPixels, float viewportHeight)
    {
        var worldPerPixel = 2 * Distance * MathF.Tan(FieldOfView / 2) / MathF.Max(viewportHeight, 1);
        Target += (-Right * dxPixels + Up * dyPixels) * worldPerPixel;
    }

    /// <summary>
    /// Zooms by mouse-wheel <paramref name="steps"/> (positive is in), toward the point under the
    /// cursor at the target's depth so what is under the mouse stays under it. Coordinates are
    /// normalised device coordinates (-1 to 1, y up).
    /// </summary>
    public void Zoom(float steps, float ndcX = 0, float ndcY = 0, float aspect = 1)
    {
        if (!float.IsFinite(steps)) return;
        var old = Distance;
        var under = PointAtTargetDepth(ndcX, ndcY, aspect); // before the distance changes
        Distance = old * MathF.Pow(1.15f, -steps); // Revit's own step
        var k = 1 - Distance / old;
        Target += (under - Target) * k;
    }

    /// <summary>The point under normalised device coordinates on the plane through the target facing the camera.</summary>
    public Vector3 PointAtTargetDepth(float ndcX, float ndcY, float aspect)
    {
        var t = MathF.Tan(FieldOfView / 2);
        return Target + Right * (ndcX * t * aspect * Distance) + Up * (ndcY * t * Distance);
    }
}

/// <summary>A smooth move of the camera from one view to another, the short way round.</summary>
public sealed class CameraMove
{
    private readonly OrbitCamera _from, _to;
    private readonly float _turn, _roll;
    private readonly double _seconds;

    public CameraMove(OrbitCamera from, OrbitCamera to, double seconds = 0.35)
    {
        _from = from.Copy();
        _to = to.Copy();
        _turn = MathF.IEEERemainder(to.Yaw - from.Yaw, MathF.Tau);
        _roll = MathF.IEEERemainder(to.Roll - from.Roll, MathF.Tau);
        _seconds = Math.Max(seconds, 1e-3);
    }

    /// <summary>Puts the camera where it is after this long. True once it has arrived.</summary>
    public bool Apply(OrbitCamera camera, double seconds)
    {
        var t = (float)Math.Clamp(seconds / _seconds, 0, 1);
        var k = t * t * (3 - 2 * t);
        camera.Yaw = t >= 1 ? _to.Yaw : _from.Yaw + _turn * k;
        camera.Roll = t >= 1 ? _to.Roll : _from.Roll + _roll * k;
        camera.Pitch = _from.Pitch + (_to.Pitch - _from.Pitch) * k;
        camera.Target = Vector3.Lerp(_from.Target, _to.Target, k);
        camera.Distance = _from.Distance * MathF.Pow(_to.Distance / _from.Distance, k);
        return t >= 1;
    }
}

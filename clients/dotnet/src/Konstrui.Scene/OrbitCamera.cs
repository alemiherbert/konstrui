using System.Numerics;

namespace Konstrui.Scene;

/// <summary>
/// An orbiting camera around a target point, z up (as Revit). Right-handed view, perspective
/// with reversed depth and no far plane: depth is 1 at the near plane and falls toward 0 with
/// distance, which keeps depth precise across a whole building without z-fighting. Matrices are
/// for row vectors (p × M), as HLSL's mul(float4(p, 1), M) with a row_major matrix.
/// </summary>
public sealed class OrbitCamera
{
    private float _distance = 10f;
    private float _pitch = 0.5f;

    public Vector3 Target { get; set; }

    /// <summary>Angle around z, radians (0 looks along +y from the -y side).</summary>
    public float Yaw { get; set; } = -0.7f;

    /// <summary>Angle above the horizon, radians, kept within ±89°.</summary>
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

    /// <summary>Vertical field of view, radians.</summary>
    public float FieldOfView { get; set; } = 45f * MathF.PI / 180f;

    public const float MaxPitch = 89f * MathF.PI / 180f;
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

    public Vector3 Right => Vector3.Normalize(Vector3.Cross(Forward, Vector3.UnitZ));

    public Vector3 Up => Vector3.Cross(Right, Forward);

    /// <summary>Near plane distance: small next to the view distance, never zero.</summary>
    public float Near => Math.Clamp(Distance * 1e-3f, 1e-3f, 1f);

    public Matrix4x4 View => Matrix4x4.CreateLookAt(Eye, Target, Vector3.UnitZ);

    public Matrix4x4 Projection(float aspect) => ReversedInfinitePerspective(FieldOfView, aspect, Near);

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

    /// <summary>Looks at the whole of <paramref name="bounds"/> from the current direction.</summary>
    public void Fit(SceneBounds bounds, float aspect)
    {
        if (bounds.IsEmpty) { Target = Vector3.Zero; Distance = 10; return; }
        Target = bounds.Center;
        var r = MathF.Max(bounds.Radius, 0.05f);
        var halfV = FieldOfView / 2;
        var halfH = MathF.Atan(MathF.Tan(halfV) * (aspect > 0 && float.IsFinite(aspect) ? aspect : 1));
        Distance = r / MathF.Sin(MathF.Min(halfV, halfH)) * 1.05f;
    }

    public void Orbit(float dxPixels, float dyPixels, float radiansPerPixel = 0.008f)
    {
        Yaw += dxPixels * radiansPerPixel;
        Pitch += dyPixels * radiansPerPixel;
    }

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
        Distance = old * MathF.Exp(-0.15f * steps);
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

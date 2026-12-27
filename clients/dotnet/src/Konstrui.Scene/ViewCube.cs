using System.Numerics;

namespace Konstrui.Scene;

public enum CubePart : byte { None, Cube, Arrow, Compass, Home, Menu, RollLeft, RollRight }

/// <summary>
/// A place on the view cube. On the cube and its arrows, X, Y and Z are -1, 0 or 1 and point from the
/// middle to a face (one of them set), edge (two) or corner (three). On the compass X is east and Y
/// is north for its letters, and both are 0 on the ring itself.
/// </summary>
public readonly record struct CubeSpot(CubePart Part, int X = 0, int Y = 0, int Z = 0)
{
    public Vector3 Direction => new(X, Y, Z);

    /// <summary>True when a click on it leads to a view.</summary>
    public bool IsView => Part is CubePart.Cube or CubePart.Arrow || Part == CubePart.Compass && (X != 0 || Y != 0);
}

/// <summary>
/// Revit's view cube, for the corner of the 3D window: it turns with the model, its faces, edges and
/// corners lead to 26 views, and dragging it turns the model. FRONT faces -y (project south), while
/// the compass around it shows true north. All sizes, places and colours were measured from Revit
/// 2025's own cube. This part says where things are; the other part draws them.
/// </summary>
public sealed partial class ViewCube
{
    // In half sides of the cube.
    private const float EyeDistance = 13.61f;    // the cube is always seen in perspective, from here
    private const float Middle = 0.636f;         // the part of a face that is neither edge nor corner
    private const float RingHeight = -1.188f, RingInner = 2.168f, RingOuter = 2.797f, LetterAt = 2.59f;

    // The square it has in the corner: a quarter of the view's shorter side, within limits (at 96 dpi).
    private const float SideShare = 0.2548f, SmallestSide = 52.3f, LargestSide = 180f;
    private const float HalfSide = 0.2627f;      // half the cube's side, in halves of that square

    /// <summary>The small parts around the cube are given in these: pixels from its middle, y down, where half the square is 135.</summary>
    private const float SmallUnit = 135f;
    private static readonly Vector2 HomeAt = new(-67.5f, -113.3f), MenuAt = new(112.5f, 81.5f), RollAt = new(84, -84);

    /// <summary>Each face: outward, and the right and up of its word as read from outside.</summary>
    private static readonly (Vector3 Out, Vector3 Right, Vector3 Up)[] Faces =
    {
        (-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ), (Vector3.UnitY, -Vector3.UnitX, Vector3.UnitZ),
        (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ), (-Vector3.UnitX, -Vector3.UnitY, Vector3.UnitZ),
        (Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY), (-Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitY),
    };

    /// <summary>N, E, S, W: how far east and north.</summary>
    private static readonly (int East, int North)[] Winds = { (0, 1), (1, 0), (0, -1), (-1, 0) };
    private static readonly Vector2[] Ways = { new(0, 1), new(1, 0), new(0, -1), new(-1, 0) };

    /// <summary>The side of its square, pixels; 0 when there is no room for it.</summary>
    public int Side { get; private set; }

    /// <summary>The left edge of its square, pixels. The top edge is that of the window.</summary>
    public int Left { get; private set; }

    /// <summary>Half the cube's side on screen, pixels.</summary>
    public float Scale => HalfSide * Side / 2f;

    /// <summary>How far a drag on the cube turns the model for each pixel, radians. Revit's compass turns half as fast.</summary>
    public float DragSpeed(CubePart part) => (part == CubePart.Compass ? 0.11f : 0.22f) / MathF.Max(Scale, 1);

    /// <summary>From project north (+y) to true north, radians, clockwise from above.</summary>
    public float TrueNorth { get; set; }

    /// <summary>The direction one looks when facing FRONT, radians, as a camera's yaw. 0 looks to project north.</summary>
    public float Front { get; set; }

    public bool ShowCompass { get; set; } = true;

    // Everything below is worked out as if FRONT faced south, with the camera and true north turned to match.
    private OrbitCamera Seen(OrbitCamera camera)
    {
        var c = camera.Copy();
        c.Yaw -= Front;
        return c;
    }
    private Vector3 North => new(MathF.Sin(TrueNorth - Front), MathF.Cos(TrueNorth - Front), 0);
    private Vector3 East => new(MathF.Cos(TrueNorth - Front), -MathF.Sin(TrueNorth - Front), 0);

    /// <summary>Finds its place, top right, in a window this big. <paramref name="dpi"/> is 1 at 96 dots per inch.</summary>
    public void Place(int width, int height, float dpi)
    {
        var shorter = Math.Min(width, height);
        var side = Math.Clamp(SideShare * shorter, SmallestSide * dpi, LargestSide * dpi);
        Side = shorter < 1.8f * side ? 0 : (int)MathF.Round(side);
        Left = width - Side;
    }

    /// <summary>Whether the mouse is near enough to wake it.</summary>
    public bool Near(float x, float y) => Side > 0 && x >= Left && x < Left + Side && y >= 0 && y < Side;

    /// <summary>What is at this pixel of the window.</summary>
    public CubeSpot At(OrbitCamera camera, float x, float y)
    {
        if (!Near(x, y)) return default;
        camera = Seen(camera);
        // From its middle, in halves of the square, y up.
        var p = new Vector2((x + 0.5f - Left) / Side * 2 - 1, 1 - (y + 0.5f) / Side * 2);
        if (SmallPartAt(camera, new Vector2(p.X, -p.Y) * SmallUnit) is { Part: not CubePart.None } small) return small;

        // Along the line of sight through that point: whichever it meets first, compass or cube.
        var eye = -camera.Forward * EyeDistance;
        var ray = (camera.Right * p.X + camera.Up * p.Y) / HalfSide - eye;
        var compass = CompassAt(eye, ray);
        if (compass.Part != CubePart.None && eye.Z < RingHeight) return compass; // seen from below, it passes in front of the cube
        return CubeAt(eye, ray) is { Part: not CubePart.None } cube ? cube : compass;
    }

    private static CubeSpot SmallPartAt(OrbitCamera camera, Vector2 q)
    {
        static bool Within(Vector2 a, Vector2 b, float x, float y) => MathF.Abs(a.X - b.X) <= x && MathF.Abs(a.Y - b.Y) <= y;
        if (Within(q, HomeAt, 13, 13)) return new CubeSpot(CubePart.Home);
        if (Within(q, MenuAt, 11, 10)) return new CubeSpot(CubePart.Menu);
        if (!FacesASide(camera)) return default;
        for (var i = 0; i < Ways.Length; i++)
        {
            float along = q.X * Ways[i].X - q.Y * Ways[i].Y, across = q.X * Ways[i].Y + q.Y * Ways[i].X;
            if (along is >= 46 and <= 61 && MathF.Abs(across) <= 11 && ArrowTo(camera, Ways[i]) is { } to) return Spot(CubePart.Arrow, to);
        }
        var r = q - RollAt;
        if (r.Length() is < 26 or > 47) return default;
        return (MathF.Atan2(-r.Y, r.X) * 180 / MathF.PI) switch
        {
            >= 47 and <= 112 => new CubeSpot(CubePart.RollLeft),
            >= -22 and <= 43 => new CubeSpot(CubePart.RollRight),
            _ => default,
        };
    }

    private static CubeSpot CubeAt(Vector3 eye, Vector3 ray)
    {
        foreach (var f in Faces)
        {
            if (!Shows(f.Out, eye)) continue;
            var hit = eye + ray * ((1 - Vector3.Dot(eye, f.Out)) / Vector3.Dot(ray, f.Out));
            float a = Vector3.Dot(hit, f.Right), b = Vector3.Dot(hit, f.Up);
            if (MathF.Abs(a) <= 1 && MathF.Abs(b) <= 1) return Spot(CubePart.Cube, f.Out + f.Right * Step(a) + f.Up * Step(b));
        }
        return default;
    }

    private CubeSpot CompassAt(Vector3 eye, Vector3 ray)
    {
        if (!ShowCompass || MathF.Abs(ray.Z) < 1e-4f) return default;
        var t = (RingHeight - eye.Z) / ray.Z;
        if (t <= 0) return default;
        var hit = eye + ray * t;
        float east = Vector3.Dot(hit, East), north = Vector3.Dot(hit, North);
        for (var i = 0; i < Winds.Length; i++)
            if (MathF.Abs(east - Winds[i].East * LetterAt) < (i == 3 ? 0.5f : 0.33f) && MathF.Abs(north - Winds[i].North * LetterAt) < 0.41f)
                return new CubeSpot(CubePart.Compass, Winds[i].East, Winds[i].North);
        return MathF.Sqrt(east * east + north * north) is > RingInner and < RingOuter ? new CubeSpot(CubePart.Compass) : default;
    }

    /// <summary>
    /// Turns the camera to look at the model from this place. Straight up and down keep the nearest
    /// quarter turn, so TOP reads upright when coming from the front.
    /// </summary>
    public void LookFrom(OrbitCamera camera, CubeSpot spot)
    {
        if (!spot.IsView) return;
        var d = Vector3.Normalize(spot.Part == CubePart.Compass ? East * spot.X + North * spot.Y : spot.Direction);
        var straight = MathF.Abs(d.Z) > 0.9999f;
        camera.Yaw = Front + (straight ? Quarter(camera.Yaw - Front) : MathF.Atan2(-d.X, -d.Y));
        camera.Pitch = MathF.Asin(Math.Clamp(d.Z, -1, 1));
        camera.Roll = 0;
    }

    /// <summary>
    /// Where a view let go near one of the 26 settles, as in Revit: each angle by itself, so a level drag
    /// can come to rest at a quarter turn whatever the pitch. Both are 0 when nothing is near.
    /// </summary>
    /// <returns>How far to turn from here, radians.</returns>
    public (float Yaw, float Pitch) Settle(OrbitCamera camera)
    {
        const float near = 5 * MathF.PI / 180;
        var d = Vector3.Normalize(Nearest(camera).Direction);
        var yaw = MathF.Abs(d.Z) > 0.9999f ? Quarter(camera.Yaw - Front) : MathF.Atan2(-d.X, -d.Y);
        float turn = MathF.IEEERemainder(yaw + Front - camera.Yaw, MathF.Tau), tip = MathF.Asin(Math.Clamp(d.Z, -1, 1)) - camera.Pitch;
        return (MathF.Abs(turn) < near ? turn : 0, MathF.Abs(tip) < near ? tip : 0);
    }

    /// <summary>Turns the picture a quarter about its middle, the way the arrow points.</summary>
    public static void Turn(OrbitCamera camera, CubePart arrow)
    {
        var quarter = arrow switch { CubePart.RollLeft => MathF.PI / 2, CubePart.RollRight => -MathF.PI / 2, _ => 0 };
        // Looking straight down or up, that is the same as walking round the model, which stays upright after.
        if (camera.Forward.Z < -0.9999f) camera.Yaw += quarter;
        else if (camera.Forward.Z > 0.9999f) camera.Yaw -= quarter;
        else camera.Roll = MathF.IEEERemainder(camera.Roll + quarter, MathF.Tau);
    }

    /// <summary>The place on the cube whose view is nearest to the present one. The cube shows it in a light tint.</summary>
    public CubeSpot Nearest(OrbitCamera camera) => NearestSeen(Seen(camera));

    private static CubeSpot NearestSeen(OrbitCamera camera)
    {
        var best = default(CubeSpot);
        var most = float.MinValue;
        for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
                for (var z = -1; z <= 1; z++)
                {
                    if (x == 0 && y == 0 && z == 0) continue;
                    var d = Vector3.Normalize(new Vector3(x, y, z));
                    var facing = -Vector3.Dot(d, camera.Forward);
                    if (facing > most + 1e-5f) (best, most) = (new CubeSpot(CubePart.Cube, x, y, z), facing);
                }
        return best;
    }

    /// <summary>Looking at one side squarely: no other side can be seen, so arrows lead to the four around it.</summary>
    private static bool FacesASide(OrbitCamera camera) => Faces.Any(f => Vector3.Dot(f.Out, camera.Forward) < -0.9998f);

    /// <summary>The side an arrow on this side of the cube leads to; null when the picture is turned between two.</summary>
    private static Vector3? ArrowTo(OrbitCamera camera, Vector2 way)
    {
        var toward = camera.Right * way.X + camera.Up * way.Y;
        var face = Faces.MaxBy(f => Vector3.Dot(f.Out, toward)).Out;
        return Vector3.Dot(face, toward) > 0.99f ? face : null;
    }

    private static float Quarter(float yaw) => MathF.Round(yaw / (MathF.PI / 2)) * (MathF.PI / 2);
    private static bool Shows(Vector3 side, Vector3 eye) => Vector3.Dot(side, eye) > 1.001f;
    private static CubeSpot Spot(CubePart part, Vector3 d) => new(part, (int)MathF.Round(d.X), (int)MathF.Round(d.Y), (int)MathF.Round(d.Z));
    private static int Step(float a) => a < -Middle ? -1 : a > Middle ? 1 : 0;
}

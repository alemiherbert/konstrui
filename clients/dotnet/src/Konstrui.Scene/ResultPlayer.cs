namespace Konstrui.Scene;

/// <summary>What the shader needs this frame to move the analysis mesh.</summary>
public readonly record struct ShapeFrame(uint OffsetA, uint OffsetB, float Blend, float Factor, bool HasShape)
{
    public static ShapeFrame None => new(0, 0, 0, 0, false);
}

/// <summary>
/// The clock for showing a shape set: a static deflection (held, or grown and shrunk), a mode
/// swinging as sin(2πt / T), or time-history frames played in order with the in-between moments
/// blended on the card. Goes by elapsed time, not by counting frames, so motion keeps true speed
/// when frames are dropped.
/// </summary>
public sealed class ResultPlayer
{
    private readonly AnalysisLayer _layer;

    public ResultPlayer(AnalysisLayer layer, int setIndex)
    {
        _layer = layer ?? throw new ArgumentNullException(nameof(layer));
        if ((uint)setIndex >= (uint)layer.Sets.Count) throw new ArgumentOutOfRangeException(nameof(setIndex));
        Set = layer.Sets[setIndex];
        Scale = Set.SuggestedScale;
    }

    public ShapeSet Set { get; }

    /// <summary>Which shape in the set to show (a mode set may hold several modes).</summary>
    public int ShapeInSet { get; set; }

    /// <summary>Display scale: movement is multiplied by this before drawing.</summary>
    public float Scale { get; set; }

    /// <summary>Seconds per swing on screen, for modes and growing static shapes.</summary>
    public double DisplayPeriod { get; set; } = 2.0;

    /// <summary>Time-history playback speed (1 = real time).</summary>
    public double Speed { get; set; } = 1.0;

    /// <summary>Static shapes grow and shrink instead of standing still.</summary>
    public bool AnimateStatic { get; set; }

    /// <summary>Whether the picture changes with time (so the window keeps drawing).</summary>
    public bool IsAnimated => Set.Kind is ShapeKind.Mode or ShapeKind.TimeHistory || Set.Kind == ShapeKind.Static && AnimateStatic;

    public ShapeFrame At(double seconds)
    {
        if (Set.ShapeCount == 0 || !double.IsFinite(seconds)) return ShapeFrame.None;
        var scale = float.IsFinite(Scale) ? Scale : 0f;
        switch (Set.Kind)
        {
            case ShapeKind.Static:
            case ShapeKind.Mode:
            case ShapeKind.Values:
            {
                var shape = Set.FirstShape + Math.Clamp(ShapeInSet, 0, Set.ShapeCount - 1);
                var off = _layer.ShapeOffset(shape);
                var period = DisplayPeriod > 0 && double.IsFinite(DisplayPeriod) ? DisplayPeriod : 2.0;
                var phase = (seconds % period + period) % period / period;
                float f = Set.Kind == ShapeKind.Mode
                    ? (float)Math.Sin(2 * Math.PI * phase)
                    : AnimateStatic && Set.Kind == ShapeKind.Static ? (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * phase)) : 1f;
                return new ShapeFrame(off, off, 0f, scale * f, true);
            }
            default:
            {
                if (Set.ShapeCount == 1) { var o = _layer.ShapeOffset(Set.FirstShape); return new ShapeFrame(o, o, 0, scale, true); }
                var frameTime = Set.FrameTime > 0 ? Set.FrameTime : 0.02;
                var duration = frameTime * (Set.ShapeCount - 1);
                var speed = Speed > 0 && double.IsFinite(Speed) ? Speed : 1.0;
                var t = seconds * speed % duration;
                if (t < 0) t += duration;
                var pos = t / frameTime;
                var a = Math.Clamp((int)Math.Floor(pos), 0, Set.ShapeCount - 2);
                var blend = (float)Math.Clamp(pos - a, 0, 1);
                return new ShapeFrame(_layer.ShapeOffset(Set.FirstShape + a), _layer.ShapeOffset(Set.FirstShape + a + 1), blend, scale, true);
            }
        }
    }
}

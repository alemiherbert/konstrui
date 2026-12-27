namespace Konstrui.Display;

/// <summary>Moves mesh positions by a nodal field, for deflected shapes and animation frames.</summary>
public static class Deformation
{
    /// <summary>dest = basePositions + factor × field, per float.</summary>
    public static void Apply(ReadOnlySpan<float> basePositions, ReadOnlySpan<float> field, float factor, Span<float> dest)
    {
        if (field.Length != basePositions.Length || dest.Length < basePositions.Length)
            throw new ArgumentException("Positions, field and destination must have the same length.");
        for (var i = 0; i < basePositions.Length; i++) dest[i] = basePositions[i] + factor * field[i];
    }

    /// <summary>
    /// A display scale that makes the largest movement <paramref name="fractionOfSize"/> of the
    /// model's size (5% by default), as analysis programs do. 1 when nothing moves.
    /// </summary>
    public static float SuggestScale(DisplayMesh mesh, NodalField field, float fractionOfSize = 0.05f)
    {
        var max = field.MaxMagnitude();
        var size = mesh.Size();
        if (max <= 0 || !float.IsFinite(max) || size <= 0) return 1f;
        return fractionOfSize * size / max;
    }
}

/// <summary>
/// The clock of a looping mode-shape animation: the shape swings as sin(2πt / period), with a
/// display period chosen for viewing (the real period of a building mode is often a fraction of a second).
/// </summary>
public sealed class ModeAnimation
{
    public ModeAnimation(double displayPeriodSeconds = 2.0)
    {
        if (!(displayPeriodSeconds > 0) || !double.IsFinite(displayPeriodSeconds)) throw new ArgumentOutOfRangeException(nameof(displayPeriodSeconds));
        DisplayPeriod = displayPeriodSeconds;
    }

    public double DisplayPeriod { get; }

    /// <summary>The shape factor (-1 to 1) at <paramref name="elapsedSeconds"/> since the animation started.</summary>
    public float Factor(double elapsedSeconds) => (float)Math.Sin(2 * Math.PI * (elapsedSeconds % DisplayPeriod) / DisplayPeriod);

    /// <summary>
    /// The frame to show out of <paramref name="framesPerCycle"/> precomputed frames, from the time
    /// elapsed. Going by time rather than by counting frames keeps the motion at true speed when Revit drops frames.
    /// </summary>
    public int FrameIndex(double elapsedSeconds, int framesPerCycle)
    {
        if (framesPerCycle < 1) throw new ArgumentOutOfRangeException(nameof(framesPerCycle));
        var phase = (elapsedSeconds % DisplayPeriod) / DisplayPeriod;
        var i = (int)(phase * framesPerCycle);
        return Math.Clamp(i, 0, framesPerCycle - 1);
    }

    /// <summary>The shape factor of frame <paramref name="index"/> out of <paramref name="framesPerCycle"/>.</summary>
    public static float FrameFactor(int index, int framesPerCycle) => (float)Math.Sin(2 * Math.PI * index / framesPerCycle);
}

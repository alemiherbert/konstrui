namespace Konstrui.Display.Gpu;

/// <summary>
/// The distinct frames of a looping mode animation. Frame i of N shows the shape at
/// sin(2πi / N), and sin(θ) = sin(π − θ), so with an even N frame i and frame N/2 − i look the
/// same. Storing each look once cuts a 24-frame loop to 13 stored frames.
/// </summary>
public sealed class FrameCycle
{
    private readonly int[] _slotOfFrame;
    private readonly int[] _frameOfSlot;

    public FrameCycle(int framesPerCycle)
    {
        if (framesPerCycle < 1) throw new ArgumentOutOfRangeException(nameof(framesPerCycle));
        FramesPerCycle = framesPerCycle;
        _slotOfFrame = new int[framesPerCycle];
        var canonical = new int[framesPerCycle];
        for (var i = 0; i < framesPerCycle; i++) canonical[i] = Canonical(i, framesPerCycle);
        var slots = new List<int>();
        var slotOfCanonical = new Dictionary<int, int>();
        for (var i = 0; i < framesPerCycle; i++)
        {
            if (!slotOfCanonical.TryGetValue(canonical[i], out var s))
            {
                s = slots.Count;
                slots.Add(canonical[i]);
                slotOfCanonical[canonical[i]] = s;
            }
            _slotOfFrame[i] = s;
        }
        _frameOfSlot = slots.ToArray();
    }

    /// <summary>Frames in one loop.</summary>
    public int FramesPerCycle { get; }

    /// <summary>Frames that need storing.</summary>
    public int StoredFrames => _frameOfSlot.Length;

    /// <summary>The stored frame that shows loop frame <paramref name="frame"/>.</summary>
    public int SlotOf(int frame) => _slotOfFrame[frame];

    /// <summary>The shape factor (−1 to 1) stored in <paramref name="slot"/>.</summary>
    public float FactorOfSlot(int slot) => ModeAnimation.FrameFactor(_frameOfSlot[slot], FramesPerCycle);

    /// <summary>The loop frame whose factor <paramref name="slot"/> stores.</summary>
    public int FrameOfSlot(int slot) => _frameOfSlot[slot];

    private static int Canonical(int i, int n)
    {
        if (n % 2 != 0) return i;
        var pair = ((n / 2 - i) % n + n) % n;
        return Math.Min(i, pair);
    }

    /// <summary>
    /// The longest loop, up to <paramref name="maxFramesPerCycle"/>, whose stored frames fit
    /// <paramref name="maxStored"/>; null when not even a 4-frame loop (rest, one way, rest, the
    /// other way: 3 stored) fits. Shorter loops do not show movement.
    /// </summary>
    public static FrameCycle? Largest(int maxFramesPerCycle, int maxStored)
    {
        for (var n = maxFramesPerCycle; n >= 4; n--)
        {
            var c = new FrameCycle(n);
            if (c.StoredFrames <= maxStored) return c;
        }
        return null;
    }
}

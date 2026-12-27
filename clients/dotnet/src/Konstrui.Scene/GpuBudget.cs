namespace Konstrui.Scene;

/// <summary>How much of the graphics card Konstrui lets itself use.</summary>
public static class GpuBudget
{
    /// <summary>
    /// Bytes allowed for Konstrui's buffers: 60% of dedicated memory (Revit and Windows need the
    /// rest), at least 256 MB (integrated graphics report little dedicated memory but share system
    /// memory) and at most 12 GB.
    /// </summary>
    public static long ForDedicatedMemory(long dedicatedBytes)
    {
        const long min = 256L << 20, max = 12L << 30;
        if (dedicatedBytes <= 0) return min;
        return Math.Clamp(dedicatedBytes / 10 * 6, min, max);
    }

    /// <summary>
    /// Bytes allowed on integrated graphics and the software renderer, which work in the computer's
    /// own memory: a quarter of what Windows lets graphics share (about an eighth of the memory
    /// fitted), or 60% of what is set aside for graphics if that is more; between 256 MB and 4 GB,
    /// because Revit needs the same memory.
    /// </summary>
    public static long ForSharedMemory(long dedicatedBytes, long sharedBytes) =>
        Math.Clamp(Math.Max(dedicatedBytes / 10 * 6, sharedBytes / 4), 256L << 20, 4L << 30);

    /// <summary>
    /// The largest results buffer on an adapter that shares the computer's memory: what Direct3D 11
    /// promises a buffer of numbers can hold (2^27 of them, 512 MB). The general limit for one buffer
    /// goes by the adapter's own memory, which says nothing useful there.
    /// </summary>
    public const long MaxSharedShapeBytes = 512L << 20;

    /// <summary>
    /// How long to rest after a frame, in milliseconds. The software renderer uses every processor
    /// core, so it rests as long as it drew (at most 100 ms) to leave Revit about half the processor.
    /// A graphics card needs no rest.
    /// </summary>
    public static int RestAfterFrame(bool software, double frameMs) =>
        software && frameMs > 0 ? (int)Math.Clamp(frameMs, 1, 100) : 0;

    /// <summary>The smallest step n so that keeping every n-th of <paramref name="frames"/> frames (plus the last) fits <paramref name="room"/>.</summary>
    public static int FrameStride(long frames, long room)
    {
        if (frames <= 0) return 1;
        if (room < 2) throw new ArgumentOutOfRangeException(nameof(room), "Room for at least two frames is needed.");
        for (var stride = 1; ; stride++)
        {
            var kept = (frames - 1) / stride + 1 + ((frames - 1) % stride != 0 ? 1 : 0);
            if (kept <= room) return stride;
        }
    }

    /// <summary>Total bytes the window needs on the card for a scene and analysis layer, render targets included.</summary>
    public static long Total(SceneModel? scene, AnalysisLayer? analysis, int width, int height, int samples)
    {
        long targets = (long)Math.Max(width, 1) * Math.Max(height, 1) * (4 + 4) * Math.Max(samples, 1) + 2L * width * height * 4;
        return (scene?.GpuBytes ?? 0) + (analysis?.GpuBytes ?? 0) + targets;
    }
}

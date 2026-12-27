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

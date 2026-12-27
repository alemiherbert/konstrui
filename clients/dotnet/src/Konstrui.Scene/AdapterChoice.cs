namespace Konstrui.Scene;

/// <summary>A graphics adapter as DXGI describes it.</summary>
public sealed record AdapterInfo(string Description, uint VendorId, long DedicatedVideoMemory, long SharedSystemMemory, bool IsSoftware, long Luid);

/// <summary>Which graphics adapter the window draws on.</summary>
public static class AdapterChoice
{
    public const uint Nvidia = 0x10DE, Amd = 0x1002, Intel = 0x8086, Microsoft = 0x1414;

    /// <summary>
    /// Picks the adapter: one named by the user (by part of its description) if present; else the
    /// first hardware adapter in Windows' high-performance order that has dedicated memory (the
    /// dedicated card on a laptop); else the one with the most dedicated memory; software
    /// (Microsoft Basic Render / WARP) only when nothing else exists. Null when the list is empty.
    /// </summary>
    public static AdapterInfo? Pick(IReadOnlyList<AdapterInfo> highPerformanceOrder, string? preferred = null)
    {
        if (highPerformanceOrder.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(preferred))
        {
            var named = highPerformanceOrder.FirstOrDefault(a => a.Description.Contains(preferred.Trim(), StringComparison.OrdinalIgnoreCase));
            if (named != null) return named;
        }
        var hardware = highPerformanceOrder.Where(a => !a.IsSoftware && a.VendorId != Microsoft).ToList();
        if (hardware.Count == 0) return highPerformanceOrder[0];
        // Windows' own high-performance order puts the dedicated card first; trust it unless it
        // obviously is not (an adapter without dedicated memory while another has some).
        var first = hardware[0];
        var mostMemory = hardware.OrderByDescending(a => a.DedicatedVideoMemory).First();
        if (first.DedicatedVideoMemory < (128L << 20) && mostMemory.DedicatedVideoMemory >= (512L << 20)) return mostMemory;
        return first;
    }

    public static string Describe(AdapterInfo? a) => a == null
        ? "no graphics adapter"
        : $"{a.Description.Trim()} ({(a.IsSoftware ? "software" : $"{a.DedicatedVideoMemory >> 20:N0} MB dedicated")})";
}

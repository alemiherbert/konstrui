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

    /// <summary>
    /// The hardware adapters to try, best first: <see cref="Pick"/>'s choice, then the others in
    /// Windows' order, so a card that will not start gives way to the next one before the software
    /// renderer is used. Adapters whose description is in <paramref name="avoid"/> are left out.
    /// Empty when only software is left, or when the user named the software renderer.
    /// </summary>
    public static IReadOnlyList<AdapterInfo> InOrder(IReadOnlyList<AdapterInfo> highPerformanceOrder, string? preferred = null, IReadOnlySet<string>? avoid = null)
    {
        var usable = highPerformanceOrder.Where(a => avoid == null || !avoid.Contains(a.Description)).ToList();
        var first = Pick(usable, preferred);
        if (first == null || first.IsSoftware) return Array.Empty<AdapterInfo>();
        return usable.Where(a => a == first).Take(1).Concat(usable.Where(a => a != first && !a.IsSoftware)).ToList();
    }

    /// <summary>
    /// True when the adapter works in the computer's own memory: integrated graphics (Direct3D says
    /// so, or it has hardly any memory of its own) and the software renderer.
    /// </summary>
    public static bool SharesMemory(AdapterInfo a, bool unifiedMemory) => unifiedMemory || a.IsSoftware || a.DedicatedVideoMemory < (512L << 20);

    public static string Describe(AdapterInfo? a, bool sharesMemory = false) => a == null
        ? "no graphics adapter"
        : $"{a.Description.Trim()} ({(a.IsSoftware ? "software" : sharesMemory ? "shares the computer's memory" : $"{a.DedicatedVideoMemory >> 20:N0} MB dedicated")})";
}

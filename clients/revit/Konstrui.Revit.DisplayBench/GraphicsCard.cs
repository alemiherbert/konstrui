using System.Globalization;
using Microsoft.Win32;

namespace Konstrui.Revit.DisplayBench;

/// <summary>
/// The graphics card's name and its own memory, read from the Windows registry where display
/// drivers record them. Used to size the memory budget for pre-made frames and to label results.
/// </summary>
internal static class GraphicsCard
{
    public sealed record Info(string Name, long DedicatedBytes);

    // The display adapter device class.
    private const string ClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    /// <summary>The adapter with the most memory of its own, or null if none could be read.</summary>
    public static Info? Find()
    {
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(ClassKey);
            if (root == null) return null;
            Info? best = null;
            foreach (var name in root.GetSubKeyNames())
            {
                if (name.Length != 4 || !name.All(char.IsDigit)) continue;
                try
                {
                    using var k = root.OpenSubKey(name);
                    if (k == null) continue;
                    var desc = k.GetValue("DriverDesc") as string ?? k.GetValue("HardwareInformation.AdapterString") as string;
                    var bytes = Bytes(k.GetValue("HardwareInformation.qwMemorySize")) ?? Bytes(k.GetValue("HardwareInformation.MemorySize")) ?? 0;
                    if (desc == null && bytes == 0) continue;
                    if (best == null || bytes > best.DedicatedBytes) best = new Info(desc ?? "unknown", bytes);
                }
                catch (Exception) { /* a key we may not read: skip it */ }
            }
            return best;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Reads a memory size stored as a QWORD, a DWORD or raw bytes.</summary>
    internal static long? Bytes(object? v) => v switch
    {
        long l => l,
        int i => unchecked((uint)i),
        byte[] { Length: >= 8 } b => BitConverter.ToInt64(b, 0),
        byte[] { Length: >= 4 } b => BitConverter.ToUInt32(b, 0),
        _ => null,
    };

    public static string Describe(Info? card) => card == null
        ? "graphics card not found"
        : card.DedicatedBytes > 0
            ? $"{card.Name}, {(card.DedicatedBytes / 1073741824.0).ToString("0.#", CultureInfo.InvariantCulture)} GB"
            : $"{card.Name}, memory unknown";
}

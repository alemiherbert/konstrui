using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Konstrui.Revit.DisplayBench;

/// <summary>
/// How much graphics memory Revit's own process is using, read from Windows' "GPU Process Memory"
/// performance counters (Windows 10 1709 and later), summed over every graphics adapter. Dedicated
/// is the card's own memory; shared is system memory the card borrows. Reads NaN when the counters
/// can't be read, and never throws.
/// </summary>
internal sealed class GpuProcessMemory : IDisposable
{
    private const uint PdhFmtLarge = 0x00000400;
    private const int PdhMoreData = unchecked((int)0x800007D2);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);

    private IntPtr _query, _dedicated, _shared;
    private bool _failed;

    public GpuProcessMemory()
    {
        try
        {
            int pid;
            using (var p = Process.GetCurrentProcess()) pid = p.Id;
            if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) { _failed = true; return; }
            var instance = $"pid_{pid}_*";
            if (PdhAddEnglishCounterW(_query, $@"\GPU Process Memory({instance})\Dedicated Usage", IntPtr.Zero, out _dedicated) != 0 ||
                PdhAddEnglishCounterW(_query, $@"\GPU Process Memory({instance})\Shared Usage", IntPtr.Zero, out _shared) != 0)
            {
                _failed = true;
            }
        }
        catch (Exception)
        {
            _failed = true; // pdh.dll missing or the counters unavailable
        }
    }

    /// <summary>Dedicated and shared graphics memory used by this process, in MB; NaN when unknown.</summary>
    public (double DedicatedMb, double SharedMb) Read()
    {
        if (_failed || _query == IntPtr.Zero) return (double.NaN, double.NaN);
        try
        {
            if (PdhCollectQueryData(_query) != 0) return (double.NaN, double.NaN);
            return (Sum(_dedicated) / 1048576.0, Sum(_shared) / 1048576.0);
        }
        catch (Exception)
        {
            _failed = true;
            return (double.NaN, double.NaN);
        }
    }

    private static double Sum(IntPtr counter)
    {
        uint size = 0;
        var status = PdhGetFormattedCounterArrayW(counter, PdhFmtLarge, ref size, out _, IntPtr.Zero);
        if (status != PdhMoreData || size == 0) return double.NaN;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PdhFmtLarge, ref size, out var count, buffer) != 0) return double.NaN;
            // PDH_FMT_COUNTERVALUE_ITEM on 64-bit Windows: name pointer (8), status (4), padding (4), value (8).
            const int itemSize = 24, statusOffset = 8, valueOffset = 16;
            double total = 0;
            var any = false;
            for (var i = 0; i < count; i++)
            {
                var item = buffer + i * itemSize;
                var cstatus = (uint)Marshal.ReadInt32(item, statusOffset);
                if (cstatus > 1) continue; // only PDH_CSTATUS_VALID_DATA (0) or PDH_CSTATUS_NEW_DATA (1)
                total += Marshal.ReadInt64(item, valueOffset);
                any = true;
            }
            return any ? total : double.NaN;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero)
        {
            try { PdhCloseQuery(_query); } catch (Exception) { /* nothing to do */ }
            _query = IntPtr.Zero;
        }
    }
}

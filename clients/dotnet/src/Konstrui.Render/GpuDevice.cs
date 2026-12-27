using System.Runtime.CompilerServices;
using Konstrui.Scene;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Konstrui.Render;

/// <summary>
/// The Direct3D 11 device the window draws with, on the graphics card Windows lists first for high
/// performance (the dedicated card on a laptop), or on WARP, Windows' software renderer, when asked
/// or when no card can be used. One device belongs to one thread: the window's render thread.
/// </summary>
public sealed class GpuDevice : IDisposable
{
    private static readonly FeatureLevel[] Levels = { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 };

    private GpuDevice(IDXGIFactory2 factory, ID3D11Device device, ID3D11DeviceContext context, AdapterInfo adapter, FeatureLevel level)
    {
        Factory = factory;
        Device = device;
        Context = context;
        Adapter = adapter;
        FeatureLevel = level;
        Budget = GpuBudget.ForDedicatedMemory(adapter.DedicatedVideoMemory);
        MaxBufferBytes = Math.Clamp(Math.Max(128L << 20, adapter.DedicatedVideoMemory / 4), 128L << 20, 2048L << 20);
    }

    public IDXGIFactory2 Factory { get; }
    public ID3D11Device Device { get; }
    public ID3D11DeviceContext Context { get; }
    public AdapterInfo Adapter { get; }
    public FeatureLevel FeatureLevel { get; }

    /// <summary>Bytes Konstrui lets itself use on this card (see <see cref="GpuBudget"/>).</summary>
    public long Budget { get; }

    /// <summary>The largest single buffer Direct3D 11 allows on this card.</summary>
    public long MaxBufferBytes { get; }

    /// <summary>Lists the adapters in Windows' high-performance order.</summary>
    public static IReadOnlyList<AdapterInfo> ListAdapters()
    {
        using var factory = DXGI.CreateDXGIFactory2<IDXGIFactory6>(false);
        return Enumerate(factory).Select(a => { var i = Info(a); a.Dispose(); return i; }).ToList();
    }

    /// <summary>
    /// Creates the device. <paramref name="preferred"/> picks an adapter by part of its name;
    /// <paramref name="useWarp"/> forces the software renderer (tests, remote desktop, broken drivers).
    /// </summary>
    public static GpuDevice Create(string? preferred = null, bool useWarp = false, bool debug = false)
    {
        var factory = DXGI.CreateDXGIFactory2<IDXGIFactory6>(false);
        var flags = DeviceCreationFlags.BgraSupport | (debug ? DeviceCreationFlags.Debug : DeviceCreationFlags.None);
        try
        {
            if (!useWarp)
            {
                var adapters = Enumerate(factory).ToList();
                try
                {
                    var infos = adapters.Select(Info).ToList();
                    var pick = AdapterChoice.Pick(infos, preferred);
                    if (pick != null && !pick.IsSoftware)
                    {
                        var adapter = adapters[infos.IndexOf(pick)];
                        if (D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, flags, Levels, out var device, out var level, out var context).Success)
                            return new GpuDevice(factory, device!, context!, pick, level);
                    }
                }
                finally
                {
                    foreach (var a in adapters) a.Dispose();
                }
            }
            D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Warp, flags, Levels, out var warp, out var warpLevel, out var warpContext).CheckError();
            using var warpAdapter = factory.EnumWarpAdapter<IDXGIAdapter1>();
            return new GpuDevice(factory, warp!, warpContext!, Info(warpAdapter), warpLevel);
        }
        catch
        {
            factory.Dispose();
            throw;
        }
    }

    /// <summary>Why the device stopped working, or success while it still works.</summary>
    public Result RemovedReason => Device.DeviceRemovedReason;

    public bool IsRemoved => RemovedReason.Failure;

    /// <summary>True for the results that mean the card was reset or its driver restarted: make a new device.</summary>
    public static bool IsDeviceLost(Result r) =>
        r.Code == Vortice.DXGI.ResultCode.DeviceRemoved.Code || r.Code == Vortice.DXGI.ResultCode.DeviceReset.Code || r.Code == Vortice.DXGI.ResultCode.DeviceHung.Code;

    /// <summary>The highest MSAA sample count up to <paramref name="wanted"/> that the card supports for both targets.</summary>
    public int SampleCount(int wanted)
    {
        for (var n = Math.Clamp(wanted, 1, 8); n > 1; n /= 2)
            if (Device.CheckMultisampleQualityLevels(Format.B8G8R8A8_UNorm, (uint)n) > 0 &&
                Device.CheckMultisampleQualityLevels(Format.D32_Float, (uint)n) > 0)
                return n;
        return 1;
    }

    public void Dispose()
    {
        Context.ClearState();
        Context.Flush();
        Context.Dispose();
        Device.Dispose();
        Factory.Dispose();
    }

    private static IEnumerable<IDXGIAdapter1> Enumerate(IDXGIFactory6 factory)
    {
        for (uint i = 0; factory.EnumAdapterByGpuPreference(i, GpuPreference.HighPerformance, out IDXGIAdapter1? a).Success; i++)
            yield return a!;
    }

    private static AdapterInfo Info(IDXGIAdapter1 a)
    {
        var d = a.Description1;
        var luid = d.Luid;
        return new AdapterInfo(d.Description, d.VendorId, (long)(ulong)d.DedicatedVideoMemory, (long)(ulong)d.SharedSystemMemory,
            (d.Flags & AdapterFlags.Software) != 0, Unsafe.As<Vortice.Luid, long>(ref luid));
    }
}

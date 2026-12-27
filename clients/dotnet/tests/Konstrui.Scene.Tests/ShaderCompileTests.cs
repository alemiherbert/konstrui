using System.Runtime.InteropServices;
using System.Text;
using Konstrui.Scene;
using Vortice.Dxc;

namespace Konstrui.Scene.Tests;

/// <summary>
/// Compiles Scene.hlsl with Microsoft's DirectX shader compiler (DXC), which runs on Linux too. The
/// window compiles the same source with FXC for shader model 5 on Windows; DXC is stricter, so a
/// clean DXC build catches typos, type errors and missing semantics before anything reaches Revit.
/// </summary>
public class ShaderCompileTests
{
    public static TheoryData<string, string> Entries => new()
    {
        { ShaderSource.BuildingVertex, "vs_6_0" },
        { ShaderSource.AnalysisVertex, "vs_6_0" },
        { ShaderSource.Pixel, "ps_6_0" },
        { ShaderSource.OverlayVertex, "vs_6_0" },
        { ShaderSource.OverlayPixel, "ps_6_0" },
        { ShaderSource.LayerVertex, "vs_6_0" },
        { ShaderSource.LayerPixel, "ps_6_0" },
    };

    [Theory]
    [MemberData(nameof(Entries))]
    public void Every_entry_point_compiles_without_warnings(string entry, string profile)
    {
        var (ok, errors, bytes) = Dxc.Compile(ShaderSource.Hlsl, entry, profile, "-WX");
        Assert.True(ok, $"{entry}: {errors}");
        Assert.True(bytes > 100);
    }

    [Fact]
    public void A_broken_shader_is_reported()
    {
        var (ok, errors, _) = Dxc.Compile("float4 main() : SV_Position { return undefinedThing; }", "main", "vs_6_0");
        Assert.False(ok);
        Assert.Contains("undefinedThing", errors);
    }

    /// <summary>
    /// DXC's compile call. On Linux, DXC reads its arguments as 4-byte wide strings while .NET
    /// marshals 2-byte ones, so the arguments are passed by hand there.
    /// </summary>
    private static class Dxc
    {
        private static readonly Guid ResultId = new("58346CDA-DDE7-4497-9461-6F87AF5E0659");

        public static unsafe (bool Ok, string Errors, int Bytes) Compile(string source, string entry, string profile, params string[] extra)
        {
            using var compiler = Vortice.Dxc.Dxc.CreateDxcCompiler<IDxcCompiler3>();
            var args = new[] { "-E", entry, "-T", profile, "-HV", "2021" }.Concat(extra).ToArray();
            var wide = OperatingSystem.IsWindows() ? Encoding.Unicode : Encoding.UTF32;
            var ptrs = new IntPtr[args.Length];
            try
            {
                for (var i = 0; i < args.Length; i++)
                {
                    var b = wide.GetBytes(args[i] + "\0");
                    ptrs[i] = Marshal.AllocHGlobal(b.Length);
                    Marshal.Copy(b, 0, ptrs[i], b.Length);
                }
                var src = Encoding.UTF8.GetBytes(source);
                var id = ResultId;
                fixed (byte* s = src)
                fixed (IntPtr* p = ptrs)
                {
                    // DxcBuffer { const void* Ptr; size_t Size; UINT Encoding } with UTF-8 (65001).
                    var buffer = stackalloc nuint[3];
                    buffer[0] = (nuint)s;
                    buffer[1] = (nuint)src.Length;
                    buffer[2] = 65001;
                    void* result = null;
                    // IDxcCompiler3::Compile is the first method after IUnknown's three.
                    var compile = (delegate* unmanaged<void*, void*, IntPtr*, uint, void*, Guid*, void**, int>)(*(void***)compiler.NativePointer)[3];
                    var hr = compile((void*)compiler.NativePointer, buffer, p, (uint)args.Length, null, &id, &result);
                    Assert.Equal(0, hr);
                    using var r = new IDxcResult((IntPtr)result);
                    var ok = r.GetStatus().Success;
                    return (ok, r.GetErrors() ?? "", ok ? r.GetObjectBytecode().Length : 0);
                }
            }
            finally
            {
                foreach (var p in ptrs) if (p != IntPtr.Zero) Marshal.FreeHGlobal(p);
            }
        }
    }
}

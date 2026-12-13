using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace AllyFlow.Core.Interop;

/// <summary>Mirror of <c>af_result</c> in native/include/allyflow_native.h.</summary>
public enum AfResult : int
{
    Ok = 0,
    NotInitialized = 1,
    /// <summary>amdadlx64.dll missing or init failed.</summary>
    AdlxUnavailable = 2,
    NoAmdGpu = 3,
    /// <summary>Interface/feature not exposed by the installed driver.</summary>
    NotSupported = 4,
    InvalidArg = 5,
    BufferTooSmall = 6,
    /// <summary>Any other ADLX failure; see af_last_error_message.</summary>
    Failed = 7,
}

[InlineArray(16)]
public struct Utf8Buffer16 { private byte _e0; }

[InlineArray(64)]
public struct Utf8Buffer64 { private byte _e0; }

[InlineArray(128)]
public struct Utf8Buffer128 { private byte _e0; }

/// <summary>Mirror of <c>af_gpu_info</c> (304 bytes on x64).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct AfGpuInfo
{
    public Utf8Buffer128 Name;
    public Utf8Buffer16 VendorId;
    public Utf8Buffer16 DeviceId;
    public Utf8Buffer64 DriverVersion;
    public Utf8Buffer64 AdrenalinVersion;
    public int UniqueId;
    public int IsIntegrated;
    public long VramMb;
}

/// <summary>Mirror of <c>af_gpu_metrics</c> (64 bytes on x64). Each value is valid only if its Has* flag is 1.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct AfGpuMetrics
{
    public int HasUsage;
    public double UsagePercent;
    public int HasTemperature;
    public double TemperatureC;
    public int HasPower;
    /// <summary>GPU/chip power, not whole-system.</summary>
    public double PowerW;
    public int HasClock;
    public int ClockMhz;
    public long TimestampMs;
}

/// <summary>
/// Mirror of <c>af_afmf_tuning</c> (20 bytes). Values mirror the ADLX enums; -1 means «not reported» on read and «leave
/// unchanged» on write.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct AfAfmfTuning
{
    public int AlgorithmSupported;
    public int Algorithm;
    public int SearchMode;
    public int PerformanceMode;
    public int FastMotionResponse;
}

/// <summary>
/// Source-generated P/Invoke over AllyFlow.Native.dll. Not thread-safe (native contract): callers serialize.
/// Any call can throw <see cref="DllNotFoundException"/> or <see cref="EntryPointNotFoundException"/>
/// when the native DLL is missing or outdated.
/// </summary>
public static unsafe partial class NativeMethods
{
    public const string LibraryName = "AllyFlow.Native";

    [LibraryImport(LibraryName, EntryPoint = "af_init")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial AfResult Init();

    [LibraryImport(LibraryName, EntryPoint = "af_shutdown")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void Shutdown();

    /// <summary>Returns a pointer to a static native string. Do not free. Use <see cref="ResultString"/>.</summary>
    [LibraryImport(LibraryName, EntryPoint = "af_result_string")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint ResultStringRaw(AfResult r);

    [LibraryImport(LibraryName, EntryPoint = "af_last_error_message")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial AfResult LastErrorMessage(byte* buf, int bufLen);

    [LibraryImport(LibraryName, EntryPoint = "af_get_adlx_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial AfResult GetAdlxVersion(byte* buf, int bufLen);

    [LibraryImport(LibraryName, EntryPoint = "af_get_gpu_count")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial AfResult GetGpuCount(out int count);

    [LibraryImport(LibraryName, EntryPoint = "af_get_gpu_info")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial AfResult GetGpuInfo(int gpuIndex, out AfGpuInfo info);

    [LibraryImport(LibraryName, EntryPoint = "af_afmf_is_supported")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial AfResult AfmfIsSupported(int gpuIndex, out int supported);

    [LibraryImport(LibraryName, EntryPoint = "af_afmf_is_enabled")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial AfResult AfmfIsEnabled(int gpuIndex, out int enabled);

    [LibraryImport(LibraryName, EntryPoint = "af_afmf_set_enabled")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial AfResult AfmfSetEnabled(int gpuIndex, int enabled);

    [LibraryImport(LibraryName, EntryPoint = "af_get_gpu_metrics")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial AfResult GetGpuMetrics(int gpuIndex, out AfGpuMetrics metrics);

    /// <summary>FPS of the full-screen game as counted by the AMD driver; <see cref="AfResult.NotSupported"/> without one.</summary>
    [LibraryImport(LibraryName, EntryPoint = "af_get_current_fps")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial AfResult GetCurrentFps(out int fps);

    /// <summary>AFMF 2.1 options; <see cref="AfResult.NotSupported"/> when the driver does not expose them.</summary>
    [LibraryImport(LibraryName, EntryPoint = "af_afmf_get_tuning")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial AfResult AfmfGetTuning(out AfAfmfTuning tuning);

    /// <summary>Writes the fields of <paramref name="desired"/> that are not -1.</summary>
    [LibraryImport(LibraryName, EntryPoint = "af_afmf_set_tuning")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial AfResult AfmfSetTuning(in AfAfmfTuning desired);

    // ---- Managed helpers -------------------------------------------------------------

    public static string ResultString(AfResult r) => Marshal.PtrToStringUTF8(ResultStringRaw(r)) ?? r.ToString();

    public static string? GetLastErrorMessage() => ReadString(&LastErrorMessage);

    public static string? GetAdlxVersionString() => ReadString(&GetAdlxVersion);

    private static string? ReadString(delegate*<byte*, int, AfResult> fn)
    {
        int size = 512;
        for (int attempt = 0; attempt < 4; attempt++, size *= 4)
        {
            byte[] buf = new byte[size];
            AfResult r;
            fixed (byte* p = buf) r = fn(p, buf.Length);
            if (r == AfResult.Ok) return DecodeUtf8(buf);
            if (r != AfResult.BufferTooSmall) return null;
        }
        return null;
    }

    /// <summary>Decodes a NUL-terminated UTF-8 buffer.</summary>
    public static string DecodeUtf8(ReadOnlySpan<byte> buffer)
    {
        int nul = buffer.IndexOf((byte)0);
        return Encoding.UTF8.GetString(nul >= 0 ? buffer[..nul] : buffer).Trim();
    }
}

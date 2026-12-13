using AllyFlow.Core.Contracts;
using AllyFlow.Core.Interop;

namespace AllyFlow.Core.Adlx;

/// <summary>
/// <see cref="IFluidMotionController"/> over AllyFlow.Native.dll. Never throws because the DLL or ADLX is
/// missing: it reports <see cref="IsAvailable"/> = false with a reason instead.
/// GPUs are re-enumerated on every <see cref="GetGpus"/> call so a resume from sleep finds the adapter again.
/// All native calls are serialized by a lock (the native API is not thread-safe).
/// </summary>
public sealed class AdlxFluidMotionController : IFluidMotionController, IAfmfTuner
{
    private readonly Lock _lock = new();
    private bool _initialized;
    private bool _disposed;

    public AdlxFluidMotionController()
    {
        Initialize();
    }

    public bool IsAvailable { get; private set; }
    public string? UnavailableReason { get; private set; }
    public string? AdlxVersion { get; private set; }

    /// <summary>Last native error detail, if the DLL is loaded.</summary>
    public string? LastErrorMessage
    {
        get
        {
            lock (_lock)
            {
                try { return NativeMethods.GetLastErrorMessage(); }
                catch { return null; }
            }
        }
    }

    /// <summary>Shuts ADLX down and initializes it again (e.g. after resume from sleep or a driver update).</summary>
    public bool Reinitialize()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ShutdownCore();
        }
        Initialize();
        return IsAvailable;
    }

    private void Initialize()
    {
        lock (_lock)
        {
            try
            {
                AfResult r = NativeMethods.Init();
                if (r != AfResult.Ok)
                {
                    MarkUnavailable(r switch
                    {
                        AfResult.AdlxUnavailable => "AMD ADLX is unavailable (amdadlx64.dll missing or init failed).",
                        AfResult.NoAmdGpu => "No AMD GPU found.",
                        _ => $"ADLX init failed: {SafeResultString(r)}",
                    } + Detail());
                    // af_init may have partially succeeded; release whatever it holds.
                    try { NativeMethods.Shutdown(); } catch { /* ignore */ }
                    return;
                }
                _initialized = true;
                IsAvailable = true;
                UnavailableReason = null;
                AdlxVersion = NativeMethods.GetAdlxVersionString();
            }
            catch (DllNotFoundException ex)
            {
                MarkUnavailable($"{NativeMethods.LibraryName}.dll not found: {ex.Message}");
            }
            catch (EntryPointNotFoundException ex)
            {
                MarkUnavailable($"{NativeMethods.LibraryName}.dll is incompatible: {ex.Message}");
            }
            catch (BadImageFormatException ex)
            {
                MarkUnavailable($"{NativeMethods.LibraryName}.dll has the wrong architecture: {ex.Message}");
            }
        }
    }

    private void MarkUnavailable(string reason)
    {
        _initialized = false;
        IsAvailable = false;
        UnavailableReason = reason;
    }

    private static string Detail()
    {
        try
        {
            string? msg = NativeMethods.GetLastErrorMessage();
            return string.IsNullOrWhiteSpace(msg) ? "" : $" ({msg})";
        }
        catch { return ""; }
    }

    private static string SafeResultString(AfResult r)
    {
        try { return NativeMethods.ResultString(r); } catch { return r.ToString(); }
    }

    public IReadOnlyList<GpuInfo> GetGpus()
    {
        lock (_lock)
        {
            if (!Ready) return [];
            return Guard(() =>
            {
                if (NativeMethods.GetGpuCount(out int count) != AfResult.Ok || count <= 0) return (IReadOnlyList<GpuInfo>)[];
                var list = new List<GpuInfo>(count);
                for (int i = 0; i < count; i++)
                {
                    if (NativeMethods.GetGpuInfo(i, out AfGpuInfo info) != AfResult.Ok) continue;
                    list.Add(new GpuInfo(
                        Index: i,
                        Name: NativeMethods.DecodeUtf8(info.Name),
                        VendorId: NativeMethods.DecodeUtf8(info.VendorId),
                        DeviceId: NativeMethods.DecodeUtf8(info.DeviceId),
                        DriverVersion: NativeMethods.DecodeUtf8(info.DriverVersion),
                        AdrenalinVersion: NativeMethods.DecodeUtf8(info.AdrenalinVersion),
                        IsIntegrated: info.IsIntegrated != 0,
                        UniqueId: info.UniqueId));
                }
                return list;
            }, []);
        }
    }

    public GpuInfo? SelectTargetGpu() => GpuSelection.SelectTarget(GetGpus());

    public bool IsAfmfSupported(int gpuIndex)
    {
        lock (_lock)
        {
            if (!Ready) return false;
            return Guard(() => NativeMethods.AfmfIsSupported(gpuIndex, out int s) == AfResult.Ok && s != 0, false);
        }
    }

    public bool? IsAfmfEnabled(int gpuIndex)
    {
        lock (_lock)
        {
            if (!Ready) return null;
            return ReadEnabledCore(gpuIndex);
        }
    }

    public bool TrySetAfmfEnabled(int gpuIndex, bool enabled)
    {
        lock (_lock)
        {
            if (!Ready) return false;
            bool written = Guard(() => NativeMethods.AfmfSetEnabled(gpuIndex, enabled ? 1 : 0) == AfResult.Ok, false);
            if (!written) return false;
            return WaitForValue(gpuIndex, enabled);
        }
    }

    /// <summary>Total time a write may take to show up in the read-back before it counts as a mismatch.</summary>
    public static readonly TimeSpan VerifyTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan VerifyStep = TimeSpan.FromMilliseconds(50);

    /// <summary>The driver may apply the 3D setting asynchronously, so re-read a few times before reporting mismatch.</summary>
    private bool WaitForValue(int gpuIndex, bool enabled)
    {
        long deadline = Environment.TickCount64 + (long)VerifyTimeout.TotalMilliseconds;
        while (true)
        {
            if (ReadEnabledCore(gpuIndex) == enabled) return true;
            if (!Ready || Environment.TickCount64 >= deadline) return false;
            Thread.Sleep(VerifyStep);
        }
    }

    /// <summary>Raw GPU metrics for the metrics layer. Null when unavailable.</summary>
    public AfGpuMetrics? TryGetGpuMetrics(int gpuIndex)
    {
        lock (_lock)
        {
            if (!Ready) return null;
            return Guard(() => NativeMethods.GetGpuMetrics(gpuIndex, out AfGpuMetrics m) == AfResult.Ok ? m : (AfGpuMetrics?)null, null);
        }
    }

    /// <summary>
    /// FPS of the full-screen game as counted by the AMD driver (the AMD Software overlay metric). Null when the driver
    /// reports none (no full-screen game) or the native DLL predates the call; neither makes ADLX unavailable.
    /// </summary>
    public int? TryGetCurrentFps()
    {
        lock (_lock)
        {
            if (!Ready) return null;
            try
            {
                return NativeMethods.GetCurrentFps(out int fps) == AfResult.Ok && fps > 0 ? fps : null;
            }
            catch (EntryPointNotFoundException)
            {
                return null; // older AllyFlow.Native.dll: everything else still works
            }
        }
    }

    public AfmfTuning? TryGetTuning()
    {
        lock (_lock)
        {
            if (!Ready) return null;
            return ReadTuningCore();
        }
    }

    public bool TrySetTuning(AfmfTuning desired)
    {
        ArgumentNullException.ThrowIfNull(desired);
        lock (_lock)
        {
            if (!Ready) return false;
            var native = new AfAfmfTuning
            {
                Algorithm = desired.Algorithm is { } a ? (int)a : -1,
                SearchMode = desired.SearchMode is { } s ? (int)s : -1,
                PerformanceMode = desired.PerformanceMode is { } p ? (int)p : -1,
                FastMotionResponse = desired.FastMotionResponse is { } f ? (int)f : -1,
            };
            try
            {
                if (NativeMethods.AfmfSetTuning(in native) != AfResult.Ok) return false;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
            // Like SetEnabled, the driver may apply 3D settings asynchronously: give the read-back a moment.
            long deadline = Environment.TickCount64 + (long)VerifyTimeout.TotalMilliseconds;
            while (ReadTuningCore() is not { } now || !now.Matches(desired))
            {
                if (!Ready || Environment.TickCount64 >= deadline) return true; // written; the caller's read-back decides
                Thread.Sleep(VerifyStep);
            }
            return true;
        }
    }

    private AfmfTuning? ReadTuningCore()
    {
        try
        {
            if (NativeMethods.AfmfGetTuning(out AfAfmfTuning t) != AfResult.Ok) return null;
            return new AfmfTuning(
                t.SearchMode is >= 0 and <= 2 ? (AfmfSearchMode)t.SearchMode : null,
                t.FastMotionResponse is >= 0 and <= 1 ? (AfmfFastMotionResponse)t.FastMotionResponse : null,
                t.PerformanceMode is >= 0 and <= 2 ? (AfmfPerformanceMode)t.PerformanceMode : null,
                t.Algorithm is >= 0 and <= 2 ? (AfmfAlgorithm)t.Algorithm : null,
                t.AlgorithmSupported != 0);
        }
        catch (EntryPointNotFoundException)
        {
            return null; // older AllyFlow.Native.dll
        }
    }

    private bool? ReadEnabledCore(int gpuIndex) =>
        Guard(() => NativeMethods.AfmfIsEnabled(gpuIndex, out int e) == AfResult.Ok ? e != 0 : (bool?)null, null);

    private bool Ready => !_disposed && _initialized && IsAvailable;

    /// <summary>Turns a vanished/incompatible DLL at call time into "unavailable" instead of a crash.</summary>
    private T Guard<T>(Func<T> call, T fallback)
    {
        try
        {
            return call();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            MarkUnavailable($"{NativeMethods.LibraryName}.dll failed: {ex.Message}");
            return fallback;
        }
    }

    private void ShutdownCore()
    {
        if (!_initialized) return;
        try { NativeMethods.Shutdown(); } catch { /* DLL gone: nothing to release */ }
        _initialized = false;
        IsAvailable = false;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            ShutdownCore();
            _disposed = true;
            UnavailableReason ??= "Controller disposed.";
        }
    }
}

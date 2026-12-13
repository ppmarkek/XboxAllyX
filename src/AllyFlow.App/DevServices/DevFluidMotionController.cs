using AllyFlow.Core.Adlx;
using AllyFlow.Core.Contracts;

namespace AllyFlow.App.DevServices;

/// <summary>In-memory stand-in for the ADLX controller. Never touches the real driver.</summary>
public sealed class DevFluidMotionController : IFluidMotionController, IAfmfTuner
{
    private readonly GpuInfo _gpu = new(0, "AMD Radeon (заглушка разработки)", "1002", "150E",
        "dev-0.0", "dev-0.0", IsIntegrated: true, UniqueId: 1);
    private readonly object _gate = new();
    private bool _enabled;
    private AfmfTuning _tuning = AfmfTuning.Defaults with { Algorithm = AfmfAlgorithm.Auto, AlgorithmSupported = true };

    public DevFluidMotionController(bool simulateUnavailable = false)
    {
        IsAvailable = !simulateUnavailable;
        UnavailableReason = simulateUnavailable ? "Заглушка: имитация отсутствия ADLX." : null;
    }

    public bool IsAvailable { get; }
    public string? UnavailableReason { get; }

    public IReadOnlyList<GpuInfo> GetGpus() => IsAvailable ? new[] { _gpu } : Array.Empty<GpuInfo>();
    public GpuInfo? SelectTargetGpu() => IsAvailable ? _gpu : null;
    public bool IsAfmfSupported(int gpuIndex) => IsAvailable && gpuIndex == 0;

    public bool? IsAfmfEnabled(int gpuIndex)
    {
        if (!IsAfmfSupported(gpuIndex)) return null;
        lock (_gate) return _enabled;
    }

    public bool TrySetAfmfEnabled(int gpuIndex, bool enabled)
    {
        if (!IsAfmfSupported(gpuIndex)) return false;
        lock (_gate)
        {
            _enabled = enabled;
            return _enabled == enabled;
        }
    }

    public AfmfTuning? TryGetTuning()
    {
        if (!IsAvailable) return null;
        lock (_gate) return _tuning;
    }

    public bool TrySetTuning(AfmfTuning desired)
    {
        if (!IsAvailable) return false;
        lock (_gate)
        {
            _tuning = _tuning with
            {
                SearchMode = desired.SearchMode ?? _tuning.SearchMode,
                FastMotionResponse = desired.FastMotionResponse ?? _tuning.FastMotionResponse,
                PerformanceMode = desired.PerformanceMode ?? _tuning.PerformanceMode,
                Algorithm = desired.Algorithm ?? _tuning.Algorithm,
            };
            return true;
        }
    }

    public void Dispose() { }
}

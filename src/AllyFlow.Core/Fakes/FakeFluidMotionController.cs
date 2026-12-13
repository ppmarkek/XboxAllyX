using AllyFlow.Core.Adlx;
using AllyFlow.Core.Contracts;

namespace AllyFlow.Core.Fakes;

/// <summary>
/// In-memory <see cref="IFluidMotionController"/> for tests and UI dev mode. Thread-safe.
/// Can simulate: ADLX unavailable, unsupported driver, failing reads, writes that do not stick,
/// and an "external change" (user or Armoury Crate toggles AFMF behind the app's back).
/// </summary>
public sealed class FakeFluidMotionController : IFluidMotionController, IGpuIdentityProvider
{
    private readonly Lock _lock = new();
    private List<GpuInfo> _gpus;
    private readonly Dictionary<int, GpuState> _state = new();

    private sealed class GpuState
    {
        public bool Supported = true;
        public bool Enabled;
        public int UniqueId;
    }

    /// <summary>Default device: integrated Radeon like the ROG Xbox Ally X, plus a non-AMD adapter at index 0.</summary>
    public FakeFluidMotionController(bool afmfInitiallyEnabled = false)
        : this(
        [
            new GpuInfo(0, "Microsoft Basic Render Driver", "1414", "008C", "10.0", "", false),
            new GpuInfo(1, "AMD Radeon(TM) Graphics", "1002", "150E", "32.0.21001.9024", "25.8.1", true),
        ], afmfInitiallyEnabled)
    {
    }

    public FakeFluidMotionController(IEnumerable<GpuInfo> gpus, bool afmfInitiallyEnabled = false)
    {
        _gpus = gpus.ToList();
        foreach (var g in _gpus)
            _state[g.Index] = new GpuState { Enabled = afmfInitiallyEnabled, UniqueId = 1000 + g.Index };
    }

    public static FakeFluidMotionController CreateUnavailable(string reason = "Simulated: ADLX unavailable") =>
        new() { IsAvailable = false, UnavailableReason = reason };

    public bool IsAvailable { get; set; } = true;
    public string? UnavailableReason { get; set; }

    /// <summary>Writes are silently dropped (TrySetAfmfEnabled returns false; value unchanged).</summary>
    public bool FailWrites { get; set; }
    /// <summary>Writes report OK from the API but the re-read shows the old value.</summary>
    public bool WritesDoNotStick { get; set; }
    /// <summary>IsAfmfEnabled returns null.</summary>
    public bool FailReads { get; set; }

    public int SetCallCount { get; private set; }
    /// <summary>Called at the start of every TrySetAfmfEnabled (gpuIndex, value), under the fake's lock.</summary>
    public Action<int, bool>? BeforeSet { get; set; }
    public bool Disposed { get; private set; }

    public void SetSupported(int gpuIndex, bool supported)
    {
        lock (_lock) Get(gpuIndex).Supported = supported;
    }

    /// <summary>Simulates the user / Armoury Crate / AMD Software changing AFMF outside the app.</summary>
    public void SimulateExternalChange(int gpuIndex, bool enabled)
    {
        lock (_lock) Get(gpuIndex).Enabled = enabled;
    }

    /// <summary>Simulates a driver update (new driver version string on one GPU).</summary>
    public void SimulateDriverUpdate(int gpuIndex, string newDriverVersion)
    {
        lock (_lock)
            _gpus = _gpus.Select(g => g.Index == gpuIndex ? g with { DriverVersion = newDriverVersion } : g).ToList();
    }

    /// <summary>Simulates re-enumeration after sleep: GPU order changes, unique ids stay.</summary>
    public void SimulateReorder()
    {
        lock (_lock)
        {
            var old = _gpus;
            var oldState = _state.ToDictionary();
            _gpus = old.AsEnumerable().Reverse().Select((g, i) => g with { Index = i }).ToList();
            _state.Clear();
            for (int i = 0; i < _gpus.Count; i++)
                _state[i] = oldState[old[old.Count - 1 - i].Index];
        }
    }

    /// <summary>Current value regardless of failure simulation (for test assertions).</summary>
    public bool PeekEnabled(int gpuIndex)
    {
        lock (_lock) return Get(gpuIndex).Enabled;
    }

    public IReadOnlyList<GpuInfo> GetGpus()
    {
        lock (_lock) return IsAvailable ? _gpus.ToList() : [];
    }

    public GpuInfo? SelectTargetGpu() => GpuSelection.SelectTarget(GetGpus());

    public int? GetGpuUniqueId(int gpuIndex)
    {
        lock (_lock) return IsAvailable && _state.TryGetValue(gpuIndex, out var s) ? s.UniqueId : null;
    }

    public bool IsAfmfSupported(int gpuIndex)
    {
        lock (_lock) return IsAvailable && _state.TryGetValue(gpuIndex, out var s) && s.Supported;
    }

    public bool? IsAfmfEnabled(int gpuIndex)
    {
        lock (_lock)
        {
            if (!IsAvailable || FailReads || !_state.TryGetValue(gpuIndex, out var s) || !s.Supported) return null;
            return s.Enabled;
        }
    }

    public bool TrySetAfmfEnabled(int gpuIndex, bool enabled)
    {
        lock (_lock)
        {
            SetCallCount++;
            BeforeSet?.Invoke(gpuIndex, enabled);
            if (!IsAvailable || FailWrites || !_state.TryGetValue(gpuIndex, out var s) || !s.Supported) return false;
            if (!WritesDoNotStick) s.Enabled = enabled;
            return !FailReads && s.Enabled == enabled;
        }
    }

    private GpuState Get(int gpuIndex) =>
        _state.TryGetValue(gpuIndex, out var s) ? s : throw new ArgumentOutOfRangeException(nameof(gpuIndex));

    public void Dispose() => Disposed = true;
}

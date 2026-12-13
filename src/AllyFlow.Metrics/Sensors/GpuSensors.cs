using AllyFlow.Core.Contracts;

namespace AllyFlow.Metrics.Sensors;

/// <summary>One GPU sensor sample. Null fields mean the sensor is not available.</summary>
/// <param name="ChipPowerW">Power of the APU/GPU as reported by the driver (not whole-system power).</param>
public sealed record GpuSensorReading(double? UsagePercent, double? TemperatureC, double? ChipPowerW);

/// <summary>
/// GPU usage / temperature / chip power. The ADLX implementation (af_get_gpu_metrics in
/// native/include/allyflow_native.h) lives elsewhere; values it returns are tagged MetricSource.Adlx.
/// </summary>
public interface IGpuSensorProvider
{
    bool IsAvailable { get; }
    /// <summary>Tag put on values from this provider in RunSummary.</summary>
    MetricSource Source => MetricSource.Adlx;
    /// <summary>
    /// Returns null when a sample cannot be taken right now. Called from one polling task at a time,
    /// so implementations over the non-thread-safe native API need no extra locking for the sampler.
    /// </summary>
    GpuSensorReading? Read();
}

public sealed class NullGpuSensorProvider : IGpuSensorProvider
{
    public static NullGpuSensorProvider Instance { get; } = new();
    public bool IsAvailable => false;
    public GpuSensorReading? Read() => null;
}

/// <summary>Adapts any read function (for example a P/Invoke to af_get_gpu_metrics) to <see cref="IGpuSensorProvider"/>.</summary>
public sealed class DelegateGpuSensorProvider(Func<GpuSensorReading?> read, bool isAvailable = true) : IGpuSensorProvider
{
    public bool IsAvailable { get; } = isAvailable;
    public GpuSensorReading? Read() => IsAvailable ? read() : null;
}

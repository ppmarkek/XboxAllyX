using AllyFlow.Core.Contracts;

namespace AllyFlow.Core.Sessions;

/// <summary>
/// Maps what we know to <see cref="FrameGenState"/> (PLAN.md stage 1). "Working" is reported only with
/// reliable telemetry or a dated manual confirmation; a switched-on setting alone is OnUnconfirmed.
/// </summary>
public static class FrameGenStateResolver
{
    public static FrameGenState Resolve(
        bool adlxAvailable,
        bool afmfSupported,
        bool? afmfEnabled,
        bool telemetryConfirmsGeneration,
        DateTimeOffset? afmfManuallyConfirmedAt)
    {
        if (!adlxAvailable || !afmfSupported || afmfEnabled is null) return FrameGenState.Unavailable;
        if (afmfEnabled == false) return FrameGenState.Off;
        return telemetryConfirmsGeneration || afmfManuallyConfirmedAt is not null
            ? FrameGenState.Working
            : FrameGenState.OnUnconfirmed;
    }

    /// <summary>Reads the target GPU from <paramref name="controller"/>.</summary>
    public static FrameGenState Resolve(
        IFluidMotionController controller,
        GameProfile? profile = null,
        bool telemetryConfirmsGeneration = false)
    {
        ArgumentNullException.ThrowIfNull(controller);
        if (!controller.IsAvailable) return FrameGenState.Unavailable;
        var gpu = controller.SelectTargetGpu();
        if (gpu is null) return FrameGenState.Unavailable;
        bool supported = controller.IsAfmfSupported(gpu.Index);
        bool? enabled = supported ? controller.IsAfmfEnabled(gpu.Index) : null;
        return Resolve(true, supported, enabled, telemetryConfirmsGeneration, profile?.AfmfManuallyConfirmedAt);
    }
}

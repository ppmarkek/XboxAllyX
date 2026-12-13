using AllyFlow.Core.Contracts;

namespace AllyFlow.Core.Sessions;

public enum AfmfSwitchOutcome
{
    /// <summary>Written, and the re-read shows the requested value.</summary>
    Changed,
    /// <summary>The driver already had the requested value; nothing was written.</summary>
    AlreadySet,
    /// <summary>ADLX missing or no AMD GPU.</summary>
    Unavailable,
    /// <summary>The installed driver reports AFMF as unsupported.</summary>
    NotSupported,
    /// <summary>The current value could not be read, so nothing was written.</summary>
    ReadFailed,
    /// <summary>The write failed, or the re-read shows another value.</summary>
    VerifyFailed,
    /// <summary>Another program holds the AFMF writer lock. Set by callers; <see cref="AfmfSwitch.Set"/> never returns it.</summary>
    Busy,
}

/// <param name="Requested">The value the user asked for.</param>
/// <param name="Before">Value read before writing; null when it was not read.</param>
/// <param name="After">Value read after writing (equals <paramref name="Before"/> when nothing was written); null when unread.</param>
public sealed record AfmfSwitchResult(AfmfSwitchOutcome Outcome, bool Requested, bool? Before, bool? After, GpuInfo? Gpu)
{
    public bool Succeeded => Outcome is AfmfSwitchOutcome.Changed or AfmfSwitchOutcome.AlreadySet;
}

/// <summary>
/// Manual AFMF switch: the user's own choice, so it is permanent. Unlike <see cref="SessionManager.Apply"/> it needs no
/// running game, writes no session journal, and nothing restores it later (not on game exit, not on app exit).
/// </summary>
public static class AfmfSwitch
{
    public static AfmfSwitchResult Set(IFluidMotionController controller, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(controller);
        if (!controller.IsAvailable) return new(AfmfSwitchOutcome.Unavailable, enabled, null, null, null);
        GpuInfo? gpu = controller.SelectTargetGpu();
        if (gpu is null) return new(AfmfSwitchOutcome.Unavailable, enabled, null, null, null);
        if (!controller.IsAfmfSupported(gpu.Index)) return new(AfmfSwitchOutcome.NotSupported, enabled, null, null, gpu);

        bool? before = controller.IsAfmfEnabled(gpu.Index);
        if (before is null) return new(AfmfSwitchOutcome.ReadFailed, enabled, null, null, gpu);
        if (before == enabled) return new(AfmfSwitchOutcome.AlreadySet, enabled, before, before, gpu);

        bool written = controller.TrySetAfmfEnabled(gpu.Index, enabled);
        bool? after = controller.IsAfmfEnabled(gpu.Index);
        var outcome = written && after == enabled ? AfmfSwitchOutcome.Changed : AfmfSwitchOutcome.VerifyFailed;
        return new(outcome, enabled, before, after, gpu);
    }
}

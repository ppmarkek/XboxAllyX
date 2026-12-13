using System.Text.Json.Serialization;

namespace AllyFlow.Core.Adlx;

// AFMF 2.1 options (IADLX3DAMDFluidMotionFrames1). Values mirror ADLX_AFMF_* in ADLXDefines.h.
/// <summary>
/// Frame generation algorithm, offered only by some drivers (IsSupportedAlgorithm). Standard and Enhanced are reportedly
/// the modes of the unannounced AFMF 3. Ally Flow reads it for diagnostics and never writes it.
/// </summary>
public enum AfmfAlgorithm { Auto = 0, Enhanced = 1, Standard = 2 }

/// <summary>How far AFMF searches for motion between two frames. High copes with large motion per frame.</summary>
public enum AfmfSearchMode { Auto = 0, Standard = 1, High = 2 }

/// <summary>Quality spends more GPU time on each generated frame; Performance (default on integrated graphics) less.</summary>
public enum AfmfPerformanceMode { Auto = 0, Quality = 1, Performance = 2 }

/// <summary>What AFMF shows when motion is too fast to interpolate: the previous frame again, or a blend of two frames.</summary>
public enum AfmfFastMotionResponse { RepeatFrames = 0, BlendedFrames = 1 }

/// <summary>
/// AFMF 2.1 options, system-wide like AFMF itself. On read a null field was not reported by the driver; on write a null
/// field is left unchanged.
/// </summary>
public sealed record AfmfTuning(
    AfmfSearchMode? SearchMode,
    AfmfFastMotionResponse? FastMotionResponse,
    AfmfPerformanceMode? PerformanceMode,
    AfmfAlgorithm? Algorithm = null,
    bool AlgorithmSupported = false)
{
    /// <summary>
    /// For a game at 25–30 fps. The motion between two frames is large there, so AFMF often gives up on a frame. A wider
    /// motion search, blended frames instead of repeats, and the quality preset (AMD: better generation during fast motion
    /// on integrated graphics) can keep more frames generated, at the cost of more ghosting and a little GPU time. They
    /// cannot lower a minimum frame rate the driver enforces: AMD states AFMF 2 activates from a 50 fps base.
    /// </summary>
    public static AfmfTuning LowFps { get; } =
        new(AfmfSearchMode.High, AfmfFastMotionResponse.BlendedFrames, AfmfPerformanceMode.Quality);

    /// <summary>AMD defaults: automatic search and preset, repeat frames on fast motion.</summary>
    public static AfmfTuning Defaults { get; } =
        new(AfmfSearchMode.Auto, AfmfFastMotionResponse.RepeatFrames, AfmfPerformanceMode.Auto);

    /// <summary>No field set.</summary>
    [JsonIgnore]
    public bool IsEmpty => SearchMode is null && FastMotionResponse is null && PerformanceMode is null && Algorithm is null;

    /// <summary>True when every field that <paramref name="target"/> sets has the same value here.</summary>
    public bool Matches(AfmfTuning target) =>
        (target.SearchMode is null || target.SearchMode == SearchMode) &&
        (target.FastMotionResponse is null || target.FastMotionResponse == FastMotionResponse) &&
        (target.PerformanceMode is null || target.PerformanceMode == PerformanceMode) &&
        (target.Algorithm is null || target.Algorithm == Algorithm);

    /// <summary>The fields of <paramref name="target"/> that differ from this reading; null fields stay unchanged.</summary>
    public AfmfTuning Changes(AfmfTuning target) => new(
        target.SearchMode is { } s && s != SearchMode ? s : null,
        target.FastMotionResponse is { } f && f != FastMotionResponse ? f : null,
        target.PerformanceMode is { } p && p != PerformanceMode ? p : null,
        target.Algorithm is { } a && a != Algorithm ? a : null);

    /// <summary>
    /// The fields of <paramref name="target"/> this reading reports. A driver without an option (for example fast motion
    /// response, added after the first AFMF 2.1 drivers) reports it as null, and it can be neither set nor confirmed.
    /// </summary>
    public AfmfTuning Supported(AfmfTuning target) => new(
        SearchMode is null ? null : target.SearchMode,
        FastMotionResponse is null ? null : target.FastMotionResponse,
        PerformanceMode is null ? null : target.PerformanceMode,
        Algorithm is null ? null : target.Algorithm);

    /// <summary>True when the driver reports at least one field of <paramref name="preset"/> and all reported ones match.</summary>
    public bool IsSetTo(AfmfTuning preset) => Supported(preset) is { IsEmpty: false } target && Matches(target);
}

/// <summary>Reads and writes AFMF 2.1 options. Implemented by the ADLX controller and the dev stub.</summary>
public interface IAfmfTuner
{
    /// <summary>Current options; null when the driver does not expose AFMF 2.1 options.</summary>
    AfmfTuning? TryGetTuning();

    /// <summary>Writes the non-null fields. True when the driver accepted every write.</summary>
    bool TrySetTuning(AfmfTuning desired);
}

public enum AfmfTuningOutcome
{
    /// <summary>Written, and the read-back matches.</summary>
    Changed,
    /// <summary>The driver already had these values; nothing was written.</summary>
    AlreadySet,
    /// <summary>The driver exposes none of the requested AFMF 2.1 options.</summary>
    NotSupported,
    /// <summary>A write failed, or the read-back differs.</summary>
    Failed,
    /// <summary>Another writer holds the AFMF writer lock; nothing was read or written.</summary>
    Busy,
}

/// <param name="Before">Reading before the write; null when the options are not exposed.</param>
/// <param name="After">Reading after the write (or <paramref name="Before"/> when nothing was written).</param>
/// <param name="Target">The requested fields the driver reports, i.e. what was actually applied and verified.</param>
/// <param name="Requested">What the caller asked for.</param>
public sealed record AfmfTuningResult(
    AfmfTuningOutcome Outcome, AfmfTuning? Before, AfmfTuning? After, AfmfTuning? Target, AfmfTuning? Requested = null)
{
    public bool Succeeded => Outcome is AfmfTuningOutcome.Changed or AfmfTuningOutcome.AlreadySet;
}

public static class AfmfTuningSwitch
{
    /// <summary>
    /// Writes the fields of <paramref name="desired"/> that the driver reports and that differ, then verifies by reading
    /// back. Fields the driver does not report are skipped (see <see cref="AfmfTuningResult.Target"/>).
    /// </summary>
    public static AfmfTuningResult Apply(IAfmfTuner tuner, AfmfTuning desired)
    {
        ArgumentNullException.ThrowIfNull(tuner);
        ArgumentNullException.ThrowIfNull(desired);
        var before = tuner.TryGetTuning();
        if (before is null) return new(AfmfTuningOutcome.NotSupported, null, null, null, desired);
        var target = before.Supported(desired);
        if (target.IsEmpty) return new(AfmfTuningOutcome.NotSupported, before, before, target, desired);
        if (before.Matches(target)) return new(AfmfTuningOutcome.AlreadySet, before, before, target, desired);

        bool written = tuner.TrySetTuning(before.Changes(target));
        var after = tuner.TryGetTuning();
        var outcome = written && after?.Matches(target) == true ? AfmfTuningOutcome.Changed : AfmfTuningOutcome.Failed;
        return new(outcome, before, after, target, desired);
    }
}

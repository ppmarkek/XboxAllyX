namespace AllyFlow.Metrics.Frames;

/// <summary>CSV dialect detected from the header.</summary>
public enum PresentMonCsvFormat
{
    Unknown,
    /// <summary>PresentMon 1.x, or 2.x with <c>--v1_metrics</c>: lower-case <c>msBetweenPresents</c>, <c>Dropped</c>.</summary>
    V1,
    /// <summary>PresentMon 2.0–2.3 default, or 2.4+ with <c>--v2_metrics</c>: <c>FrameTime</c>, <c>DisplayedTime</c>.</summary>
    V2,
    /// <summary>PresentMon 2.4+ default: <c>MsBetweenPresents</c>, <c>MsBetweenDisplayChange</c>, <c>MsBetweenAppStart</c>.</summary>
    V3,
}

/// <summary>One CSV row: one present (or, with FrameType tracking, one displayed frame instance).</summary>
/// <param name="TimeSeconds">Row timestamp in seconds since capture start, when the CSV has one.</param>
/// <param name="FrameTimeMs">Time since the previous present / frame start of the same swap chain.</param>
/// <param name="DisplayMs">
/// Display-change interval (MsBetweenDisplayChange) or on-screen duration (DisplayedTime).
/// Null when the frame was not displayed or the column is absent.
/// </param>
/// <param name="Displayed">True/false when the CSV says so, null when display tracking is absent.</param>
/// <param name="FrameType">Raw FrameType value (e.g. "Application", "AMD AFMF"), null when the column is absent.</param>
public sealed record FrameRecord(
    string ProcessName,
    int ProcessId,
    string? SwapChain,
    double? TimeSeconds,
    double? FrameTimeMs,
    double? DisplayMs,
    bool? Displayed,
    string? FrameType)
{
    /// <summary>Raw PresentMode value (e.g. "Hardware: Independent Flip", "Composed: Flip"); null when the column is absent.</summary>
    public string? PresentMode { get; init; }

    /// <summary>True when FrameType names a driver/SDK generated frame (AMD AFMF, Intel XeSS-FG, ...).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsGenerated => FrameType is { } t && !IsApplicationFrameType(t);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsAfmf => string.Equals(FrameType?.Trim(), "AMD AFMF", StringComparison.OrdinalIgnoreCase);

    internal static bool IsApplicationFrameType(string t) =>
        t.Length == 0
        || t.Equals("Application", StringComparison.OrdinalIgnoreCase)
        || t.Equals("NotSet", StringComparison.OrdinalIgnoreCase)
        || t.Equals("Repeated", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Parsed CSV plus which optional columns were present.</summary>
public sealed record FrameCapture(
    PresentMonCsvFormat Format,
    bool HasDisplayColumn,
    bool HasFrameTypeColumn,
    IReadOnlyList<FrameRecord> Frames)
{
    public static FrameCapture Empty { get; } = new(PresentMonCsvFormat.Unknown, false, false, []);
}

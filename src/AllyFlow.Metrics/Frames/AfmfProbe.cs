namespace AllyFlow.Metrics.Frames;

/// <summary>What a short capture says about AFMF in the game, strongest evidence first.</summary>
public enum AfmfVerdict
{
    /// <summary>No rows of the game process and no AFMF reports: menu, pause, loading screen or the wrong window.</summary>
    NoFrames,
    /// <summary>PresentMon saw frames labelled «AMD AFMF».</summary>
    Labelled,
    /// <summary>
    /// The driver itself reported AFMF frames through the Intel-PresentMon ETW provider, but PresentMon did not attach
    /// them to the game's presents (it needs a matching Windows flip event for that).
    /// </summary>
    DriverReported,
    /// <summary>
    /// The game's frames were shown more than once per present, or the driver reported repeated frames. Only an
    /// instrumented driver adds display instances; AFMF repeats frames on fast motion instead of generating them.
    /// PresentMon 2.6.1 release builds print Repeated as «Application».
    /// </summary>
    Inserted,
    /// <summary>The AMD driver's FPS counter shows clearly more frames than the game presents.</summary>
    CounterShowsMore,
    /// <summary>The driver reported the game's frames to PresentMon's provider and none of them was generated.</summary>
    DriverReportsNone,
    /// <summary>The AMD driver's FPS counter matches the game's present rate: AFMF adds no frames.</summary>
    CounterShowsSame,
    /// <summary>No reliable signal: the driver sent no frame reports and the AMD counter is not available.</summary>
    Unknown,
}

/// <param name="Rows">Rows (display instances) of the game process on all swap chains.</param>
/// <param name="AfmfRows">Rows labelled «AMD AFMF», on any swap chain of the game.</param>
/// <param name="OtherGeneratedRows">Rows labelled with another generator (game's own frame generation, Intel XeSS-FG).</param>
/// <param name="Presents">Distinct presents on the game's main swap chain; 0 when timestamps are missing.</param>
/// <param name="GameFps">Presents per second of the main swap chain (the rate the game renders at).</param>
/// <param name="AmdFps">Median of the AMD driver's FPS samples taken during the capture; null without usable samples.</param>
/// <param name="AmdSamples">Positive AMD FPS samples.</param>
/// <param name="PresentMode">Most common PresentMode of the main swap chain.</param>
/// <param name="Driver">Frame-type reports the driver sent during the capture; null when they were not recorded.</param>
public sealed record AfmfProbe(
    AfmfVerdict Verdict,
    int Rows,
    int AfmfRows,
    int OtherGeneratedRows,
    int Presents,
    double? GameFps,
    double? RowsPerPresent,
    double? AmdFps,
    int AmdSamples,
    bool HasFrameTypeColumn,
    string? PresentMode,
    DriverFrameReport? Driver = null)
{
    /// <summary>Main-chain rows per present at or above which the driver is taken to have inserted frames.</summary>
    public const double InsertedRowsPerPresent = 1.3;
    /// <summary>AMD FPS / game FPS at or above which AFMF is taken to add frames (2.0 when every frame is doubled).</summary>
    public const double CounterMoreRatio = 1.4;
    /// <summary>AMD FPS / game FPS band that means «no frames added».</summary>
    public const double CounterSameLow = 0.85, CounterSameHigh = 1.15;
    public const int MinAmdSamples = 3;
    public const int MinPresents = 10;
    /// <summary>Frame reports needed before «the driver reports frames, none generated» counts (6 per second over 5 s).</summary>
    public const int MinDriverReports = 30;

    public bool Confirmed => Verdict is AfmfVerdict.Labelled or AfmfVerdict.DriverReported or AfmfVerdict.Inserted
        or AfmfVerdict.CounterShowsMore;

    /// <param name="amdFps">FPS samples from the AMD driver during the capture; values ≤ 0 mean «not reported».</param>
    /// <param name="driver">Frame-type reports recorded next to the capture, if any.</param>
    public static AfmfProbe Analyze(FrameCapture capture, int processId, IReadOnlyList<int>? amdFps = null,
        DriverFrameReport? driver = null)
    {
        var rows = capture.Frames.Where(f => f.ProcessId == processId).ToList();
        var samples = (amdFps ?? []).Where(v => v > 0).Select(v => (double)v).Order().ToList();
        double? amd = samples.Count >= MinAmdSamples ? Median(samples) : null;

        if (rows.Count == 0)
        {
            var none = driver is { Afmf: > 0 } ? AfmfVerdict.DriverReported : AfmfVerdict.NoFrames;
            return new(none, 0, 0, 0, 0, null, null, amd, samples.Count, capture.HasFrameTypeColumn, null, driver);
        }

        int afmfRows = rows.Count(f => f.IsAfmf);
        int otherGenerated = rows.Count(f => f.IsGenerated && !f.IsAfmf);

        // Main swap chain: the one with the most application frames (overlays and AFMF-only chains have few or none).
        var main = rows.GroupBy(f => f.SwapChain ?? "")
            .OrderByDescending(g => g.Count(f => !f.IsGenerated))
            .First()
            .ToList();

        // 2.6.1 writes every display instance of a present with the present's TimeInMs.
        var times = main.Select(f => f.TimeSeconds).ToList();
        bool timed = times.All(t => t is not null);
        int presents = timed ? times.Select(t => t!.Value).Distinct().Count() : 0;
        double? rowsPerPresent = presents > 0 ? (double)main.Count / presents : null;

        double? gameFps = null;
        if (timed && presents >= 2)
        {
            double span = times.Max()!.Value - times.Min()!.Value;
            if (span > 0) gameFps = (presents - 1) / span;
        }
        if (gameFps is null)
        {
            var ms = main.Where(f => !f.IsGenerated && f.FrameTimeMs is > 0).Select(f => f.FrameTimeMs!.Value).ToList();
            if (ms.Count > 0) gameFps = 1000.0 / ms.Average();
        }

        string? mode = main.Where(f => f.PresentMode is not null)
            .GroupBy(f => f.PresentMode!)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .FirstOrDefault();

        double? ratio = amd is { } a && gameFps is > 0 ? a / gameFps : null;
        bool inserted = (presents >= MinPresents && rowsPerPresent >= InsertedRowsPerPresent) || driver is { Repeated: > 0 };
        var verdict =
            afmfRows > 0 ? AfmfVerdict.Labelled
            : driver is { Afmf: > 0 } ? AfmfVerdict.DriverReported
            : inserted ? AfmfVerdict.Inserted
            : ratio >= CounterMoreRatio ? AfmfVerdict.CounterShowsMore
            : driver is { FrameEvents: >= MinDriverReports } ? AfmfVerdict.DriverReportsNone
            : ratio is >= CounterSameLow and <= CounterSameHigh ? AfmfVerdict.CounterShowsSame
            : AfmfVerdict.Unknown;

        return new(verdict, rows.Count, afmfRows, otherGenerated, presents, gameFps, rowsPerPresent, amd, samples.Count,
            capture.HasFrameTypeColumn, mode, driver);
    }

    private static double Median(List<double> sorted) =>
        sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
}

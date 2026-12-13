using System.Globalization;
using System.Text;
using AllyFlow.Metrics.Frames;

namespace AllyFlow.Metrics.Tests;

/// <summary>
/// Replays PresentMon 2.6.1 captures (--track_frame_type) through the AFMF check. Each case matches what the CSV looks
/// like on a device for one cause: driver without frame-type reports, labelled AFMF frames, frames the driver inserted
/// without a label (Repeated is printed as Application in 2.6.1 release builds), and the AMD driver's own FPS counter.
/// </summary>
public class AfmfProbeTests
{
    private const int Pid = 1234;

    // 2.6.1 default columns with --track_frame_type, as in SampleCsv.RealV3TrackFrameType: the time column is TimeInMs.
    private const string Header =
        "Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,FrameType," +
        "TimeInMs,MsBetweenSimulationStart,MsBetweenPresents,MsBetweenDisplayChange,MsInPresentAPI,MsRenderPresentLatency," +
        "MsUntilDisplayed,CPUStartTimeInMs,MsBetweenAppStart,MsCPUBusy,MsCPUWait,MsGPULatency,MsGPUTime,MsGPUBusy,MsGPUWait," +
        "MsAnimationError,AnimationTime,MsFlipDelay,MsAllInputToPhotonLatency,MsClickToPhotonLatency";

    /// <summary>
    /// <paramref name="frames"/> presents at <paramref name="fps"/>; each present gets one row per entry of
    /// <paramref name="displays"/> (e.g. ["AMD AFMF", "Application"]), all with the present's TimeInMs, as 2.6.1 writes them.
    /// </summary>
    private static FrameCapture Capture(int frames, double fps, string[] displays, string swapChain = "0x2A",
        string mode = "Hardware: Independent Flip", string? afmfSwapChain = null)
    {
        var sb = new StringBuilder(Header).Append("\r\n");
        double ms = 1000.0 / fps;
        for (int i = 0; i < frames; i++)
        {
            double t = 1000.0 + i * ms;
            foreach (var type in displays)
            {
                string chain = type == "AMD AFMF" && afmfSwapChain is not null ? afmfSwapChain : swapChain;
                sb.Append(CultureInfo.InvariantCulture,
                    $"game.exe,{Pid},{chain},DXGI,0,512,1,{mode},{type},{t:F4},NA,{ms:F14},{ms / displays.Length:F14},0.1,2.0,5.0,{t - 1:F4},{ms:F4},3.0,4.0,0.5,8.0,7.5,0.5,NA,NA,NA,NA,NA\r\n");
            }
        }
        return PresentMonCsvParser.Parse(sb.ToString());
    }

    private static readonly string[] AppOnly = ["Application"];

    [Fact]
    public void Real_capture_without_frame_type_events_is_unknown()
    {
        var probe = AfmfProbe.Analyze(PresentMonCsvParser.Parse(SampleCsv.RealV3TrackFrameType), 5348);

        Assert.Equal(AfmfVerdict.Unknown, probe.Verdict);
        Assert.True(probe.HasFrameTypeColumn);
        Assert.Equal((18, 0, 18), (probe.Rows, probe.AfmfRows, probe.Presents));
        Assert.Equal(1.0, probe.RowsPerPresent!.Value, 3);
        Assert.Equal("Hardware: Independent Flip", probe.PresentMode);
        Assert.Equal(17 / 0.3594940, probe.GameFps!.Value, 3); // 18 presents from 1140.4065 to 1499.9005 ms
    }

    [Fact]
    public void Unlabelled_frames_without_an_amd_counter_are_unknown_not_a_failure()
    {
        // The reported case: AFMF on, game full screen, every row reads "Application". The driver may simply not report
        // frame types to PresentMon, so this must not be shown as "generation does not work".
        var probe = AfmfProbe.Analyze(Capture(300, 60, AppOnly), Pid);

        Assert.Equal(AfmfVerdict.Unknown, probe.Verdict);
        Assert.False(probe.Confirmed);
        Assert.Equal(300, probe.Rows);
        Assert.Equal(0, probe.AfmfRows);
        Assert.Equal(300, probe.Presents);
        Assert.Equal(60, probe.GameFps!.Value, 1);
        Assert.Equal(1.0, probe.RowsPerPresent!.Value, 3);
        Assert.True(probe.HasFrameTypeColumn);
        Assert.Equal("Hardware: Independent Flip", probe.PresentMode);
    }

    [Fact]
    public void Afmf_labels_confirm_generation()
    {
        var probe = AfmfProbe.Analyze(Capture(300, 60, ["AMD AFMF", "Application"]), Pid);

        Assert.Equal(AfmfVerdict.Labelled, probe.Verdict);
        Assert.True(probe.Confirmed);
        Assert.Equal(300, probe.AfmfRows);
        Assert.Equal(600, probe.Rows);
        Assert.Equal(300, probe.Presents); // generated rows share the present's TimeInSeconds
        Assert.Equal(60, probe.GameFps!.Value, 1);
        Assert.Equal(2.0, probe.RowsPerPresent!.Value, 3);
    }

    [Fact]
    public void Afmf_labels_on_another_swap_chain_of_the_game_still_count()
    {
        var probe = AfmfProbe.Analyze(Capture(300, 60, ["AMD AFMF", "Application"], afmfSwapChain: "0x2B"), Pid);

        Assert.Equal(AfmfVerdict.Labelled, probe.Verdict);
        Assert.Equal(300, probe.AfmfRows);
        Assert.Equal(300, probe.Presents);
        Assert.Equal(1.0, probe.RowsPerPresent!.Value, 3);
    }

    [Fact]
    public void Extra_display_rows_without_labels_mean_the_driver_inserted_frames()
    {
        // AFMF repeating frames on fast motion: PresentMon 2.6.1 prints Repeated as Application.
        var probe = AfmfProbe.Analyze(Capture(300, 60, ["Application", "Application"]), Pid);

        Assert.Equal(AfmfVerdict.Inserted, probe.Verdict);
        Assert.True(probe.Confirmed);
        Assert.Equal(2.0, probe.RowsPerPresent!.Value, 3);
    }

    [Fact]
    public void Amd_counter_at_twice_the_game_rate_confirms_generation()
    {
        var probe = AfmfProbe.Analyze(Capture(300, 60, AppOnly), Pid, [118, 121, 119, 120]);

        Assert.Equal(AfmfVerdict.CounterShowsMore, probe.Verdict);
        Assert.True(probe.Confirmed);
        Assert.Equal(119.5, probe.AmdFps!.Value, 3);
        Assert.Equal(4, probe.AmdSamples);
    }

    [Fact]
    public void Amd_counter_at_the_game_rate_means_afmf_adds_no_frames()
    {
        var probe = AfmfProbe.Analyze(Capture(300, 60, AppOnly), Pid, [60, 61, 59]);

        Assert.Equal(AfmfVerdict.CounterShowsSame, probe.Verdict);
        Assert.False(probe.Confirmed);
    }

    [Theory]
    [InlineData(new[] { 120 })]            // too few samples
    [InlineData(new[] { 75, 76, 74 })]     // between the bands: unclear
    [InlineData(new[] { 30, 31, 30 })]     // far below the game: the counter tracks something else
    [InlineData(new[] { -1, 0, 0 })]       // the driver reports nothing
    public void Weak_amd_counter_readings_decide_nothing(int[] samples)
    {
        var probe = AfmfProbe.Analyze(Capture(300, 60, AppOnly), Pid, samples);
        Assert.Equal(AfmfVerdict.Unknown, probe.Verdict);
    }

    [Fact]
    public void Labels_win_over_a_counter_that_shows_no_extra_frames()
    {
        var probe = AfmfProbe.Analyze(Capture(300, 60, ["AMD AFMF", "Application"]), Pid, [60, 60, 60]);
        Assert.Equal(AfmfVerdict.Labelled, probe.Verdict);
    }

    [Fact]
    public void No_rows_of_the_game_process()
    {
        var probe = AfmfProbe.Analyze(Capture(50, 60, AppOnly), processId: 999, [120, 120, 120]);

        Assert.Equal(AfmfVerdict.NoFrames, probe.Verdict);
        Assert.Equal(0, probe.Rows);
        Assert.Null(probe.GameFps);
        Assert.Equal(AfmfVerdict.NoFrames, AfmfProbe.Analyze(FrameCapture.Empty, Pid).Verdict);
    }

    [Fact]
    public void Capture_without_frame_type_column_reports_it()
    {
        var probe = AfmfProbe.Analyze(PresentMonCsvParser.Parse(SampleCsv.V3(Enumerable.Repeat(16.6667, 120))), Pid);

        Assert.Equal(AfmfVerdict.Unknown, probe.Verdict);
        Assert.False(probe.HasFrameTypeColumn);
        Assert.Equal(60, probe.GameFps!.Value, 0);
    }

    [Fact]
    public void Older_csv_without_timestamps_falls_back_to_frame_times()
    {
        var probe = AfmfProbe.Analyze(PresentMonCsvParser.Parse(SampleCsv.V2WithAfmf), Pid);

        Assert.Equal(AfmfVerdict.Labelled, probe.Verdict);
        Assert.Equal(2, probe.AfmfRows);
        Assert.Equal(50, probe.GameFps!.Value, 3); // 20 ms frame time
        Assert.Null(probe.RowsPerPresent);         // presents cannot be told apart without timestamps
    }
}

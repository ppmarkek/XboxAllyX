using AllyFlow.Core.Contracts;
using AllyFlow.Metrics.Frames;
using AllyFlow.Metrics.Stats;

namespace AllyFlow.Metrics.Tests;

public class StatsTests
{
    [Fact]
    public void Probe_counts_afmf_frames_of_the_game_only_but_on_any_of_its_swap_chains()
    {
        FrameRecord row = new("game", 7, "main", null, 16, 8, true, "Application");
        var fg = row with { FrameType = "AMD AFMF" };
        FrameCapture cap = new(PresentMonCsvFormat.V3, true, true,
            [row, row, fg with { ProcessId = 12 }, fg with { SwapChain = "second" }]);

        var game = AfmfProbe.Analyze(cap, 7);
        Assert.Equal(AfmfVerdict.Labelled, game.Verdict);
        Assert.Equal((3, 1), (game.Rows, game.AfmfRows));

        var other = AfmfProbe.Analyze(cap, 12);
        Assert.Equal((1, 1), (other.Rows, other.AfmfRows));
        Assert.Equal(AfmfVerdict.NoFrames, AfmfProbe.Analyze(FrameCapture.Empty, 7).Verdict);
    }

    [Theory]
    [InlineData("AMD AFMF", true)]
    [InlineData("Intel XeSS-FG", false)]
    [InlineData("Application", false)]
    public void Only_explicit_afmf_marks_confirm_driver_generation(string type, bool confirmed)
    {
        FrameRecord row = new("game", 7, null, null, 16, 8, true, type);
        var stats = FrameStatistics.Compute([row], true, true, GenerationMode.Afmf);
        Assert.Equal(confirmed, stats.DisplayedFps.Value.HasValue);
        Assert.Equal(confirmed, stats.Notes.First().Contains("зафиксировал"));
    }

    [Theory]
    [InlineData(GenerationMode.None, 40, 2, 1, "TAA")]
    [InlineData(GenerationMode.Afmf, 85, 3, 0, "без генерации")]
    [InlineData(GenerationMode.InGame, 55, 0, 1, "отклика")]
    [InlineData(GenerationMode.Afmf, 44, 0, 3, "FSR Quality")]
    [InlineData(GenerationMode.Afmf, 72, 0, 3, "120 Гц")]
    public void Advice_prioritizes_visible_artifacts(GenerationMode mode, double fps, int ghost, int response, string hint)
        => Assert.Contains(hint, MotionAdvice.For(mode, fps, 16, 20, ghost, response));

    [Fact]
    public void Advice_distinguishes_stutters_from_missing_data()
    {
        Assert.Contains("лимит", MotionAdvice.For(GenerationMode.None, 60, 16, 48, null, null));
        Assert.Contains("прицел", MotionAdvice.For(GenerationMode.Afmf, null, null, null, null, null));
    }

    [Fact]
    public void Invalid_intervals_do_not_poison_rates()
    {
        FrameRecord good = new("game", 1, null, null, 20, 10, true, null);
        var stats = FrameStatistics.Compute([good, good with { FrameTimeMs = double.PositiveInfinity,
            DisplayMs = double.NaN }], true, false, GenerationMode.None);
        Assert.Equal(50d, stats.SourceFps.Value);
        Assert.Equal(100d, stats.DisplayedFps.Value);
    }

    private static FrameStats Stats(string csv, GenerationMode mode, int pid = 1234)
    {
        var cap = PresentMonCsvParser.Parse(csv);
        return FrameStatistics.Compute(cap, new ProcessFilter { ProcessId = pid }.Apply(cap.Frames), mode);
    }

    [Fact]
    public void Percentile_linear_interpolation_known_values()
    {
        var v = Enumerable.Range(1, 100).Select(i => (double)i).ToList();
        Assert.Equal(50.5, FrameStatistics.Percentile(v, 50), 9);
        Assert.Equal(99.01, FrameStatistics.Percentile(v, 99), 9);
        Assert.Equal(1.0, FrameStatistics.Percentile(v, 0));
        Assert.Equal(100.0, FrameStatistics.Percentile(v, 100));
        Assert.Equal(7.0, FrameStatistics.Percentile([7.0], 99));
    }

    [Fact]
    public void Known_median_p99_and_fps_from_1_to_100_ms()
    {
        var s = Stats(SampleCsv.V3(Enumerable.Range(1, 100).Select(i => (double)i)), GenerationMode.None);

        Assert.Equal(100, s.SourceFrameCount);
        Assert.Equal(50.5, s.FrameTimeMedianMs.Value!.Value, 6);
        Assert.Equal(99.01, s.FrameTimeP99Ms.Value!.Value, 6);
        Assert.Equal(1000.0 * 100 / 5050, s.SourceFps.Value!.Value, 6);
        Assert.Equal(MetricSource.PresentMon, s.SourceFps.Source);
        // Display data is real here (every frame displayed for its frame time) -> same rate.
        Assert.Equal(1000.0 * 100 / 5050, s.DisplayedFps.Value!.Value, 3);
    }

    [Fact]
    public void Unsorted_input_gives_same_percentiles()
    {
        var times = new double[] { 40, 10, 30, 20 };
        var s = Stats(SampleCsv.V3(times), GenerationMode.None);
        Assert.Equal(25.0, s.FrameTimeMedianMs.Value!.Value, 6);
        Assert.Equal(39.7, s.FrameTimeP99Ms.Value!.Value, 6); // 30 + 0.97 * 10
    }

    [Fact]
    public void V1_dropped_frames_count_for_source_but_not_displayed()
    {
        var s = Stats(SampleCsv.V1, GenerationMode.None);

        Assert.Equal(4, s.SourceFrameCount);
        Assert.Equal(50.0, s.SourceFps.Value!.Value, 9);        // 4 frames / 80 ms
        Assert.Equal(20.0, s.FrameTimeMedianMs.Value!.Value, 9);
        Assert.Equal(23.88, s.FrameTimeP99Ms.Value!.Value, 9);  // 20 + 0.97 * 4
        Assert.Equal(3, s.DisplayedFrameCount);
        Assert.Equal(37.5, s.DisplayedFps.Value!.Value, 9);     // 3 display changes / 80 ms
    }

    [Fact]
    public void Afmf_frames_visible_via_frame_type_give_displayed_fps_from_display_data()
    {
        var s = Stats(SampleCsv.V2WithAfmf, GenerationMode.Afmf);

        Assert.True(s.GeneratedFramesVisible);
        Assert.Equal(2, s.GeneratedFrameCount);
        Assert.Equal(3, s.SourceFrameCount);
        Assert.Equal(50.0, s.SourceFps.Value!.Value, 9);
        Assert.Equal(4, s.DisplayedFrameCount);
        Assert.Equal(100.0, s.DisplayedFps.Value!.Value, 9);    // 4 displayed / 40 ms
    }

    [Fact]
    public void Afmf_without_visible_generated_frames_leaves_displayed_fps_missing()
    {
        var s = Stats(SampleCsv.V3(Enumerable.Repeat(16.0, 60)), GenerationMode.Afmf);

        Assert.Equal(MetricValue<double>.Missing, s.DisplayedFps);
        Assert.NotNull(s.SourceFps.Value);
        Assert.Contains(s.Notes, n => n.Contains("AFMF"));
    }

    [Fact]
    public void Displayed_fps_is_never_source_times_two()
    {
        foreach (var mode in Enum.GetValues<GenerationMode>())
        {
            var s = Stats(SampleCsv.V3(Enumerable.Repeat(16.0, 60)), mode);
            if (s.DisplayedFps.Value is { } d && s.SourceFps.Value is { } src)
                Assert.NotEqual(src * 2, d, 6);
        }
    }

    [Fact]
    public void Missing_display_columns_give_missing_displayed_fps()
    {
        var s = Stats(SampleCsv.V3NoDisplay, GenerationMode.None);

        Assert.Equal(MetricValue<double>.Missing, s.DisplayedFps);
        Assert.Equal(MetricSource.None, s.DisplayedFps.Source);
        Assert.Equal(1000.0 * 2 / 30, s.SourceFps.Value!.Value, 9);
    }

    [Fact]
    public void Undisplayed_frames_only_give_missing_displayed_fps()
    {
        var s = Stats(SampleCsv.V3([16, 16, 16], displayed: false), GenerationMode.None);
        Assert.Equal(MetricValue<double>.Missing, s.DisplayedFps);
        Assert.Equal(0, s.DisplayedFrameCount);
    }

    [Fact]
    public void In_game_generation_without_frame_type_leaves_source_fps_missing()
    {
        var s = Stats(SampleCsv.V3(Enumerable.Repeat(8.0, 120)), GenerationMode.InGame);

        Assert.Equal(MetricValue<double>.Missing, s.SourceFps);
        Assert.NotNull(s.FrameTimeMedianMs.Value);
        Assert.NotNull(s.DisplayedFps.Value);
    }

    [Fact]
    public void No_frames_gives_all_missing()
    {
        var s = Stats(SampleCsv.V3([16, 16]), GenerationMode.None, pid: 42);

        Assert.Equal(MetricValue<double>.Missing, s.SourceFps);
        Assert.Equal(MetricValue<double>.Missing, s.FrameTimeMedianMs);
        Assert.Equal(MetricValue<double>.Missing, s.FrameTimeP99Ms);
        Assert.Equal(MetricValue<double>.Missing, s.DisplayedFps);
    }
}

public class ProcessFilterTests
{
    [Fact]
    public void Pid_filter_drops_launcher_rows()
    {
        var cap = PresentMonCsvParser.Parse(SampleCsv.V1);
        var frames = new ProcessFilter { ProcessId = 1234 }.Apply(cap.Frames);
        Assert.Equal(4, frames.Count);
        Assert.All(frames, f => Assert.Equal("game.exe", f.ProcessName));
    }

    [Fact]
    public void Without_pid_the_busiest_non_launcher_is_picked()
    {
        // steam.exe presents more frames than the game, but is excluded by name.
        var csv = SampleCsv.V3(Enumerable.Repeat(16.0, 10), app: "steamwebhelper.exe", pid: 7)
                  + SampleCsv.V3(Enumerable.Repeat(16.0, 5)).Split("\r\n", 2)[1];
        var cap = PresentMonCsvParser.Parse(csv);
        var frames = new ProcessFilter().Apply(cap.Frames);

        Assert.Equal(5, frames.Count);
        Assert.All(frames, f => Assert.Equal(1234, f.ProcessId));
    }

    [Fact]
    public void Name_filter_is_case_insensitive()
    {
        var cap = PresentMonCsvParser.Parse(SampleCsv.V1);
        Assert.Equal(2, new ProcessFilter { ProcessName = "STEAM.EXE" }.Apply(cap.Frames).Count);
    }

    [Fact]
    public void Only_main_swap_chain_is_kept()
    {
        var main = SampleCsv.V3(Enumerable.Repeat(16.0, 6));
        var overlay = SampleCsv.V3(Enumerable.Repeat(100.0, 2)).Split("\r\n", 2)[1].Replace("0x2A", "0x99");
        var cap = PresentMonCsvParser.Parse(main + overlay);

        var frames = new ProcessFilter { ProcessId = 1234 }.Apply(cap.Frames);
        Assert.Equal(6, frames.Count);
        Assert.All(frames, f => Assert.Equal("0x2A", f.SwapChain));

        var all = new ProcessFilter { ProcessId = 1234, KeepOnlyMainSwapChain = false }.Apply(cap.Frames);
        Assert.Equal(8, all.Count);
    }

    [Fact]
    public void Default_launcher_list_contains_common_launchers()
    {
        var f = new ProcessFilter();
        Assert.True(f.IsLauncher("Steam.exe"));
        Assert.True(f.IsLauncher("EpicGamesLauncher.exe"));
        Assert.True(f.IsLauncher("XboxPcApp.exe"));
        Assert.False(f.IsLauncher("game.exe"));
    }
}

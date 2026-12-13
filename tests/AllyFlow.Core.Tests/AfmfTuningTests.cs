using AllyFlow.Core.Adlx;

namespace AllyFlow.Core.Tests;

public sealed class AfmfTuningTests
{
    /// <summary>Driver stand-in: null tuning = AFMF 2.1 options not exposed.</summary>
    private sealed class FakeTuner(AfmfTuning? initial) : IAfmfTuner
    {
        public AfmfTuning? Current = initial;
        public List<AfmfTuning> Writes { get; } = [];
        public bool RejectWrites;
        public bool IgnoreSearchMode;

        public AfmfTuning? TryGetTuning() => Current;

        public bool TrySetTuning(AfmfTuning desired)
        {
            Writes.Add(desired);
            if (Current is null || RejectWrites) return false;
            Current = Current with
            {
                SearchMode = IgnoreSearchMode ? Current.SearchMode : desired.SearchMode ?? Current.SearchMode,
                FastMotionResponse = desired.FastMotionResponse ?? Current.FastMotionResponse,
                PerformanceMode = desired.PerformanceMode ?? Current.PerformanceMode,
                Algorithm = desired.Algorithm ?? Current.Algorithm,
            };
            return true;
        }
    }

    private static readonly AfmfTuning AllyDefaults =
        new(AfmfSearchMode.Auto, AfmfFastMotionResponse.RepeatFrames, AfmfPerformanceMode.Performance, AfmfAlgorithm.Auto, true);

    [Fact]
    public void Low_fps_preset_writes_only_the_differing_fields_and_verifies()
    {
        var tuner = new FakeTuner(AllyDefaults);

        var r = AfmfTuningSwitch.Apply(tuner, AfmfTuning.LowFps);

        Assert.Equal(AfmfTuningOutcome.Changed, r.Outcome);
        Assert.True(r.Succeeded);
        Assert.Equal(AllyDefaults, r.Before);
        Assert.True(r.After!.Matches(AfmfTuning.LowFps));
        var write = Assert.Single(tuner.Writes);
        Assert.Equal(new AfmfTuning(AfmfSearchMode.High, AfmfFastMotionResponse.BlendedFrames, AfmfPerformanceMode.Quality), write);
        Assert.Equal(AfmfAlgorithm.Auto, tuner.Current!.Algorithm); // the preset leaves the algorithm alone
    }

    [Fact]
    public void Already_matching_writes_nothing()
    {
        var tuner = new FakeTuner(AfmfTuning.LowFps with { Algorithm = AfmfAlgorithm.Enhanced, AlgorithmSupported = true });
        Assert.Equal(AfmfTuningOutcome.AlreadySet, AfmfTuningSwitch.Apply(tuner, AfmfTuning.LowFps).Outcome);
        Assert.Empty(tuner.Writes);
    }

    [Fact]
    public void Driver_without_afmf_2_1_options_is_not_supported()
    {
        var tuner = new FakeTuner(null);
        var r = AfmfTuningSwitch.Apply(tuner, AfmfTuning.LowFps);
        Assert.Equal(AfmfTuningOutcome.NotSupported, r.Outcome);
        Assert.Empty(tuner.Writes);

        var silent = new FakeTuner(new AfmfTuning(null, null, null));
        Assert.Equal(AfmfTuningOutcome.NotSupported, AfmfTuningSwitch.Apply(silent, AfmfTuning.LowFps).Outcome);
        Assert.Empty(silent.Writes);
    }

    [Fact]
    public void Options_the_driver_does_not_report_are_skipped_not_failed()
    {
        // AFMF 2.1 drivers before fast motion response report only search mode and the performance preset.
        var early = new AfmfTuning(AfmfSearchMode.Auto, null, AfmfPerformanceMode.Auto);
        var tuner = new FakeTuner(early);

        var r = AfmfTuningSwitch.Apply(tuner, AfmfTuning.LowFps);

        Assert.Equal(AfmfTuningOutcome.Changed, r.Outcome);
        Assert.Equal(new AfmfTuning(AfmfSearchMode.High, null, AfmfPerformanceMode.Quality), r.Target);
        Assert.Equal(AfmfTuning.LowFps, r.Requested);
        Assert.Equal(new AfmfTuning(AfmfSearchMode.High, null, AfmfPerformanceMode.Quality), Assert.Single(tuner.Writes));
        Assert.True(tuner.Current!.IsSetTo(AfmfTuning.LowFps));
        Assert.False(early.IsSetTo(AfmfTuning.LowFps));
        Assert.False(new AfmfTuning(null, null, null).IsSetTo(AfmfTuning.LowFps)); // nothing reported is not «on»
    }

    [Fact]
    public void Rejected_or_ignored_writes_fail_with_the_real_values()
    {
        var rejecting = new FakeTuner(AllyDefaults) { RejectWrites = true };
        Assert.Equal(AfmfTuningOutcome.Failed, AfmfTuningSwitch.Apply(rejecting, AfmfTuning.LowFps).Outcome);

        var ignoring = new FakeTuner(AllyDefaults) { IgnoreSearchMode = true };
        var r = AfmfTuningSwitch.Apply(ignoring, AfmfTuning.LowFps);
        Assert.Equal(AfmfTuningOutcome.Failed, r.Outcome);
        Assert.Equal(AfmfSearchMode.Auto, r.After!.SearchMode);
        Assert.Equal(AfmfFastMotionResponse.BlendedFrames, r.After.FastMotionResponse); // the other writes landed
    }

    [Fact]
    public void Restoring_the_saved_values_round_trips()
    {
        var tuner = new FakeTuner(AllyDefaults);
        var on = AfmfTuningSwitch.Apply(tuner, AfmfTuning.LowFps);
        var off = AfmfTuningSwitch.Apply(tuner, on.Before!);
        Assert.Equal(AfmfTuningOutcome.Changed, off.Outcome);
        Assert.Equal(AllyDefaults, tuner.Current);
    }

    [Fact]
    public void Saved_values_survive_the_settings_file()
    {
        var options = new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        var partial = new AfmfTuning(AfmfSearchMode.Standard, null, AfmfPerformanceMode.Performance);

        foreach (var t in new[] { AllyDefaults, partial })
        {
            string json = System.Text.Json.JsonSerializer.Serialize(t, options);
            Assert.DoesNotContain("IsEmpty", json);
            Assert.Equal(t, System.Text.Json.JsonSerializer.Deserialize<AfmfTuning>(json, options));
        }
        Assert.Contains("\"Performance\"", System.Text.Json.JsonSerializer.Serialize(partial, options));
    }

    [Fact]
    public void Matches_ignores_fields_the_target_leaves_open()
    {
        Assert.True(AllyDefaults.Matches(new AfmfTuning(null, AfmfFastMotionResponse.RepeatFrames, null)));
        Assert.False(AllyDefaults.Matches(new AfmfTuning(AfmfSearchMode.High, null, null)));
        Assert.Equal(new AfmfTuning(AfmfSearchMode.High, null, null),
            AllyDefaults.Changes(new AfmfTuning(AfmfSearchMode.High, AfmfFastMotionResponse.RepeatFrames, null)));
    }

    [Fact]
    public void Missing_native_dll_means_no_tuning()
    {
        if (NativeSmoke.Enabled) return;
        using var c = new AdlxFluidMotionController();
        Assert.Null(c.TryGetTuning());
        Assert.False(c.TrySetTuning(AfmfTuning.LowFps));
    }
}

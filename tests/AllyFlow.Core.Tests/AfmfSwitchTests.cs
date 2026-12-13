using AllyFlow.Core.Contracts;
using AllyFlow.Core.Fakes;
using AllyFlow.Core.Sessions;

namespace AllyFlow.Core.Tests;

public sealed class AfmfSwitchTests
{
    private const int Radeon = 1; // FakeFluidMotionController puts the integrated Radeon at index 1

    [Fact]
    public void Turns_on_and_off_and_verifies_by_reading_back()
    {
        using var fake = new FakeFluidMotionController();

        var on = AfmfSwitch.Set(fake, true);
        Assert.Equal(AfmfSwitchOutcome.Changed, on.Outcome);
        Assert.True(on.Succeeded);
        Assert.Equal(false, on.Before);
        Assert.Equal(true, on.After);
        Assert.Equal(Radeon, on.Gpu!.Index);
        Assert.True(fake.PeekEnabled(Radeon));

        var off = AfmfSwitch.Set(fake, false);
        Assert.Equal(AfmfSwitchOutcome.Changed, off.Outcome);
        Assert.False(fake.PeekEnabled(Radeon));
        Assert.Equal(2, fake.SetCallCount);
    }

    [Fact]
    public void Already_set_writes_nothing()
    {
        using var fake = new FakeFluidMotionController(afmfInitiallyEnabled: true);
        var r = AfmfSwitch.Set(fake, true);
        Assert.Equal(AfmfSwitchOutcome.AlreadySet, r.Outcome);
        Assert.True(r.Succeeded);
        Assert.Equal(0, fake.SetCallCount);
    }

    [Fact]
    public void Value_that_does_not_stick_is_reported_with_the_real_value()
    {
        using var fake = new FakeFluidMotionController { WritesDoNotStick = true };
        var r = AfmfSwitch.Set(fake, true);
        Assert.Equal(AfmfSwitchOutcome.VerifyFailed, r.Outcome);
        Assert.False(r.Succeeded);
        Assert.Equal(false, r.After);
    }

    [Fact]
    public void Failed_write_is_reported()
    {
        using var fake = new FakeFluidMotionController { FailWrites = true };
        Assert.Equal(AfmfSwitchOutcome.VerifyFailed, AfmfSwitch.Set(fake, true).Outcome);
        Assert.False(fake.PeekEnabled(Radeon));
    }

    [Fact]
    public void Refuses_without_adlx_support_or_a_readable_value()
    {
        using var unavailable = FakeFluidMotionController.CreateUnavailable();
        Assert.Equal(AfmfSwitchOutcome.Unavailable, AfmfSwitch.Set(unavailable, true).Outcome);

        using var noAmd = new FakeFluidMotionController([new GpuInfo(0, "Other", "10DE", "1", "1", "", false, 5)]);
        Assert.Equal(AfmfSwitchOutcome.Unavailable, AfmfSwitch.Set(noAmd, true).Outcome);

        using var unsupported = new FakeFluidMotionController();
        unsupported.SetSupported(Radeon, false);
        Assert.Equal(AfmfSwitchOutcome.NotSupported, AfmfSwitch.Set(unsupported, true).Outcome);

        using var unreadable = new FakeFluidMotionController { FailReads = true };
        Assert.Equal(AfmfSwitchOutcome.ReadFailed, AfmfSwitch.Set(unreadable, true).Outcome);

        Assert.Equal(0, unsupported.SetCallCount + unreadable.SetCallCount);
    }

    [Fact]
    public void Manual_switch_during_a_session_wins_over_its_restore()
    {
        using var dir = new TempDir();
        using var fake = new FakeFluidMotionController();
        var sm = new SessionManager(fake, new SessionManagerOptions
        {
            JournalPath = dir.File("j.json"),
            ProcessProbe = new DelegateProcessProbe(_ => true, _ => null, _ => null, () => null),
        });
        Assert.Equal(SessionApplyResult.Applied, sm.Apply(Profiles.Make(mode: GenerationMode.Afmf), 4242));

        Assert.Equal(AfmfSwitchOutcome.Changed, AfmfSwitch.Set(fake, false).Outcome);

        // The session restore must not write over the user's value.
        Assert.Equal(SessionRestoreResult.SkippedUserChanged, sm.EndSession());
        Assert.False(fake.PeekEnabled(Radeon));
    }
}

public sealed class AfmfChangeTrackerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 13, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public void First_reading_is_a_baseline_and_later_differences_are_external()
    {
        var t = new AfmfChangeTracker();
        Assert.Null(t.Observe(false, T0));
        Assert.Null(t.Observe(false, T0.AddSeconds(4)));
        Assert.Null(t.LastChange);

        var change = t.Observe(true, T0.AddSeconds(8));
        Assert.Equal(new AfmfChange(true, T0.AddSeconds(8), AfmfChangeOrigin.External, null), change);
        Assert.Same(change, t.LastChange);
        Assert.Equal(true, t.Known);
    }

    [Fact]
    public void App_actions_are_credited_to_the_app_and_not_seen_again_by_polling()
    {
        var t = new AfmfChangeTracker();
        t.Observe(false, T0);

        var change = t.NoteAppAction(true, T0.AddSeconds(1), "кнопка");
        Assert.Equal(AfmfChangeOrigin.App, change!.Origin);
        Assert.Equal("кнопка", change.Trigger);
        Assert.Null(t.Observe(true, T0.AddSeconds(4)));
        Assert.Same(change, t.LastChange);
    }

    [Fact]
    public void App_action_without_a_change_records_nothing()
    {
        var t = new AfmfChangeTracker();
        t.Observe(true, T0);
        Assert.Null(t.NoteAppAction(true, T0.AddSeconds(1), "восстановление"));
        Assert.Null(t.LastChange);
    }

    [Fact]
    public void App_action_uses_its_own_before_value()
    {
        var t = new AfmfChangeTracker(); // no reading yet
        Assert.Null(t.NoteAppAction(true, T0, "без исходного значения"));
        var change = t.NoteAppAction(false, T0.AddSeconds(1), "кнопка", before: true);
        Assert.Equal(AfmfChangeOrigin.App, change!.Origin);
        Assert.False(change.Enabled);
    }

    [Fact]
    public void Unreadable_values_keep_the_last_known_one()
    {
        var t = new AfmfChangeTracker();
        t.Observe(true, T0);
        Assert.Null(t.Observe(null, T0.AddSeconds(4)));
        Assert.Null(t.NoteAppAction(null, T0.AddSeconds(5), "кнопка"));
        Assert.Equal(true, t.Known);
        Assert.Equal(AfmfChangeOrigin.External, t.Observe(false, T0.AddSeconds(8))!.Origin);
    }
}

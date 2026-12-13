using System.Text.Json;
using AllyFlow.Core.Contracts;
using AllyFlow.Core.Fakes;
using AllyFlow.Core.Sessions;

namespace AllyFlow.Core.Tests;

public sealed class SessionManagerTests : IDisposable
{
    private const int Amd = 1; // index of the integrated Radeon in the default fake
    private const int GamePid = 4242;
    private const int OtherPid = 5151;

    private readonly TempDir _dir = new();
    private readonly HashSet<int> _alive = [GamePid];
    private readonly Dictionary<int, DateTimeOffset> _starts = [];
    private readonly Dictionary<int, string> _images = [];
    private DateTimeOffset? _boot;
    private readonly FixedTime _time = new(new DateTimeOffset(2025, 10, 20, 12, 0, 0, TimeSpan.Zero));

    private string JournalPath => _dir.File("session-journal.json");

    private SessionManager Create(FakeFluidMotionController fake) => new(fake, new SessionManagerOptions
    {
        JournalPath = JournalPath,
        TimeProvider = _time,
        ProcessProbe = new DelegateProcessProbe(
            pid => _alive.Contains(pid),
            pid => _starts.TryGetValue(pid, out var s) ? s : null,
            pid => _images.GetValueOrDefault(pid),
            () => _boot),
    });

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Apply_then_End_restores_original()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        var sm = Create(fake);

        Assert.Equal(SessionApplyResult.Applied, sm.Apply(Profiles.Make(), GamePid));
        Assert.True(fake.PeekEnabled(Amd));
        Assert.True(File.Exists(JournalPath));

        Assert.Equal(SessionRestoreResult.Restored, sm.EndSession());
        Assert.False(fake.PeekEnabled(Amd));
        Assert.False(File.Exists(JournalPath));
        Assert.Null(sm.ActiveSession);
        Assert.Null(sm.GetActiveSession());
    }

    [Fact]
    public void GetActiveSession_reports_applied_and_original_and_keeps_start_on_reapply()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        var sm = Create(fake);
        Assert.Null(sm.GetActiveSession());

        var started = _time.Now;
        sm.Apply(Profiles.Make(), GamePid);
        _time.Now = started.AddMinutes(5);
        sm.Apply(Profiles.Make(mode: GenerationMode.None), GamePid); // same game session, new mode

        var s = sm.GetActiveSession();
        Assert.NotNull(s);
        Assert.Equal(@"C:\Games\Hades\Hades.exe", s!.GameKey);
        Assert.Equal(GamePid, s.ProcessId);
        Assert.False(s.AppliedAfmfEnabled);
        Assert.False(s.OriginalAfmfEnabled);
        Assert.Equal(started, s.StartedAt);
    }

    [Fact]
    public void Journal_without_StartedAt_from_older_build_falls_back_to_timestamp()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        Create(fake).Apply(Profiles.Make(), GamePid);
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(JournalPath))!.AsObject();
        node.Remove("startedAt");
        File.WriteAllText(JournalPath, node.ToJsonString());

        var sm2 = Create(fake);
        sm2.RecoverUnfinishedSession();
        Assert.Equal(_time.Now, sm2.GetActiveSession()!.StartedAt);
    }

    [Fact]
    public void Journal_is_on_disk_with_all_fields_before_the_value_changes()
    {
        var fake = new FakeFluidMotionController();
        var sm = Create(fake);
        JsonElement? seen = null;
        fake.BeforeSet = (_, _) =>
        {
            Assert.False(fake.PeekEnabled(Amd)); // not changed yet
            seen = JsonDocument.Parse(File.ReadAllText(JournalPath)).RootElement.Clone();
        };

        Assert.Equal(SessionApplyResult.Applied, sm.Apply(Profiles.Make(), GamePid));
        Assert.NotNull(seen);
        var root = seen!.Value;
        Assert.False(root.GetProperty("originalValue").GetBoolean());
        Assert.True(root.GetProperty("plannedValue").GetBoolean());
        Assert.Equal(Amd, root.GetProperty("gpuIndex").GetInt32());
        Assert.Equal(1000 + Amd, root.GetProperty("gpuUniqueId").GetInt32());
        Assert.Equal(GamePid, root.GetProperty("processId").GetInt32());
        Assert.Equal(@"C:\Games\Hades\Hades.exe", root.GetProperty("gameKey").GetString());
        Assert.Equal("32.0.21001.9024", root.GetProperty("driverVersion").GetString());
        Assert.Equal(_time.Now, root.GetProperty("timestamp").GetDateTimeOffset());
    }

    [Fact]
    public void Apply_InGame_mode_turns_afmf_off_and_restores_on()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: true);
        var sm = Create(fake);
        Assert.Equal(SessionApplyResult.Applied, sm.Apply(Profiles.Make(mode: GenerationMode.InGame), GamePid));
        Assert.False(fake.PeekEnabled(Amd));
        Assert.Equal(SessionRestoreResult.Restored, sm.EndSession());
        Assert.True(fake.PeekEnabled(Amd));
    }

    [Fact]
    public void Already_in_desired_state_changes_nothing_but_still_blocks_other_games()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: true);
        var sm = Create(fake);
        Assert.Equal(SessionApplyResult.AlreadyInDesiredState, sm.Apply(Profiles.Make(), GamePid));
        Assert.Equal(0, fake.SetCallCount);

        _alive.Add(OtherPid);
        Assert.Equal(SessionApplyResult.AnotherSessionActive,
            sm.Apply(Profiles.Make(@"C:\Games\Other\Other.exe", GenerationMode.None), OtherPid));
        Assert.True(fake.PeekEnabled(Amd));

        Assert.Equal(SessionRestoreResult.NothingToRestore, sm.EndSession());
        Assert.True(fake.PeekEnabled(Amd));
    }

    [Fact]
    public void User_change_during_session_is_kept()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        var sm = Create(fake);
        sm.Apply(Profiles.Make(), GamePid);

        fake.SimulateExternalChange(Amd, false); // user / Armoury Crate turned it off mid-game

        Assert.Equal(SessionRestoreResult.SkippedUserChanged, sm.EndSession());
        Assert.False(fake.PeekEnabled(Amd));
        Assert.False(File.Exists(JournalPath));
    }

    [Fact]
    public void User_change_to_opposite_direction_is_kept()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: true);
        var sm = Create(fake);
        sm.Apply(Profiles.Make(mode: GenerationMode.None), GamePid); // we turned it off
        fake.SimulateExternalChange(Amd, true); // user turned it back on

        Assert.Equal(SessionRestoreResult.SkippedUserChanged, sm.EndSession());
        Assert.True(fake.PeekEnabled(Amd));
    }

    [Fact]
    public void Crash_recovery_restores_when_game_is_dead()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        Create(fake).Apply(Profiles.Make(), GamePid);
        Assert.True(fake.PeekEnabled(Amd));

        // App crashed; the game exited too. New app instance starts.
        _alive.Remove(GamePid);
        var sm2 = Create(fake);
        sm2.RecoverUnfinishedSession();

        Assert.Equal(RecoveryResult.Restored, sm2.LastRecoveryResult);
        Assert.False(fake.PeekEnabled(Amd));
        Assert.False(File.Exists(JournalPath));
    }

    [Fact]
    public void Crash_recovery_keeps_user_value()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        Create(fake).Apply(Profiles.Make(), GamePid);
        fake.SimulateExternalChange(Amd, false);
        _alive.Remove(GamePid);

        var sm2 = Create(fake);
        sm2.RecoverUnfinishedSession();

        Assert.Equal(RecoveryResult.SkippedUserChanged, sm2.LastRecoveryResult);
        Assert.False(File.Exists(JournalPath));
    }

    [Fact]
    public void Crash_recovery_adopts_session_while_game_still_runs()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        Create(fake).Apply(Profiles.Make(), GamePid);

        var sm2 = Create(fake);
        sm2.RecoverUnfinishedSession();

        Assert.Equal(RecoveryResult.AdoptedRunningSession, sm2.LastRecoveryResult);
        Assert.True(fake.PeekEnabled(Amd));
        Assert.NotNull(sm2.ActiveSession);
        Assert.Equal(new ActiveSessionInfo(@"C:\Games\Hades\Hades.exe", GamePid, true, false, _time.Now), sm2.GetActiveSession());

        Assert.Equal(SessionRestoreResult.Restored, sm2.EndSession());
        Assert.False(fake.PeekEnabled(Amd));
    }

    [Fact]
    public void Crash_recovery_finds_gpu_after_reenumeration()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        Create(fake).Apply(Profiles.Make(), GamePid);
        fake.SimulateReorder(); // after sleep the Radeon is index 0
        _alive.Remove(GamePid);

        var sm2 = Create(fake);
        sm2.RecoverUnfinishedSession();

        Assert.Equal(RecoveryResult.Restored, sm2.LastRecoveryResult);
        Assert.False(fake.PeekEnabled(0));
    }

    [Fact]
    public void Crash_recovery_keeps_journal_when_adlx_unavailable()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        Create(fake).Apply(Profiles.Make(), GamePid);
        _alive.Remove(GamePid);
        fake.IsAvailable = false;

        var sm2 = Create(fake);
        sm2.RecoverUnfinishedSession();
        Assert.Equal(RecoveryResult.Failed, sm2.LastRecoveryResult);
        Assert.True(File.Exists(JournalPath));

        fake.IsAvailable = true;
        var sm3 = Create(fake);
        sm3.RecoverUnfinishedSession();
        Assert.Equal(RecoveryResult.Restored, sm3.LastRecoveryResult);
        Assert.False(fake.PeekEnabled(Amd));
    }

    [Fact]
    public void Recovery_without_journal_and_with_corrupt_journal()
    {
        var fake = new FakeFluidMotionController();
        var sm = Create(fake);
        sm.RecoverUnfinishedSession();
        Assert.Equal(RecoveryResult.NoJournal, sm.LastRecoveryResult);

        File.WriteAllText(JournalPath, "{ not json");
        sm.RecoverUnfinishedSession();
        Assert.Equal(RecoveryResult.CorruptJournalDiscarded, sm.LastRecoveryResult);
        Assert.False(File.Exists(JournalPath));
        Assert.NotNull(sm.LastCorruptJournalBackup);
        Assert.True(File.Exists(sm.LastCorruptJournalBackup));
    }

    [Fact]
    public void Another_running_game_blocks_apply()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        var sm = Create(fake);
        sm.Apply(Profiles.Make(), GamePid);
        _alive.Add(OtherPid);

        var other = Profiles.Make(@"C:\Games\Other\Other.exe", GenerationMode.None);
        Assert.Equal(SessionApplyResult.AnotherSessionActive, sm.Apply(other, OtherPid));
        Assert.True(fake.PeekEnabled(Amd)); // first game's setting untouched
        Assert.Equal(GamePid, sm.ActiveSession!.ProcessId);
    }

    [Fact]
    public void Another_app_instance_also_sees_the_running_session()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        Create(fake).Apply(Profiles.Make(), GamePid);
        _alive.Add(OtherPid);

        var sm2 = Create(fake); // no RecoverUnfinishedSession call: Apply must still read the journal
        Assert.Equal(SessionApplyResult.AnotherSessionActive,
            sm2.Apply(Profiles.Make(@"C:\Games\Other\Other.exe", GenerationMode.None), OtherPid));
    }

    [Fact]
    public void Stale_session_of_dead_game_is_closed_before_next_apply()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        var sm = Create(fake);
        sm.Apply(Profiles.Make(), GamePid);
        _alive.Remove(GamePid); // game exited, EndSession never called
        _alive.Add(OtherPid);

        var other = Profiles.Make(@"C:\Games\Other\Other.exe", GenerationMode.None);
        Assert.Equal(SessionApplyResult.AlreadyInDesiredState, sm.Apply(other, OtherPid));
        Assert.False(fake.PeekEnabled(Amd)); // first game's AFMF was reverted, not carried over
        Assert.Equal(OtherPid, sm.ActiveSession!.ProcessId);
        Assert.False(sm.ActiveSession.OriginalValue);
    }

    [Fact]
    public void Reapply_in_same_session_keeps_original_value()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        var sm = Create(fake);
        sm.Apply(Profiles.Make(), GamePid);
        Assert.Equal(SessionApplyResult.Applied, sm.Apply(Profiles.Make(mode: GenerationMode.None), GamePid));
        Assert.Equal(SessionApplyResult.Applied, sm.Apply(Profiles.Make(), GamePid));
        Assert.False(sm.ActiveSession!.OriginalValue);

        Assert.Equal(SessionRestoreResult.Restored, sm.EndSession());
        Assert.False(fake.PeekEnabled(Amd));
    }

    [Fact]
    public void Verify_failure_when_write_does_not_stick()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false) { WritesDoNotStick = true };
        var sm = Create(fake);

        Assert.Equal(SessionApplyResult.VerifyFailed, sm.Apply(Profiles.Make(), GamePid));
        Assert.False(fake.PeekEnabled(Amd));
        // The write may still land later, so the journal is kept even though the value equals the original.
        Assert.NotNull(sm.ActiveSession);
        Assert.True(File.Exists(JournalPath));

        // It never landed: the restore rule sees the original value and writes nothing.
        int sets = fake.SetCallCount;
        Assert.Equal(SessionRestoreResult.SkippedUserChanged, sm.EndSession());
        Assert.Equal(sets, fake.SetCallCount);
        Assert.False(fake.PeekEnabled(Amd));
        Assert.False(File.Exists(JournalPath));
    }

    [Fact]
    public void Verify_failure_then_write_lands_late_is_restored_on_end()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false) { WritesDoNotStick = true };
        var sm = Create(fake);
        Assert.Equal(SessionApplyResult.VerifyFailed, sm.Apply(Profiles.Make(), GamePid));

        fake.SimulateExternalChange(Amd, true); // the driver applied the write after the read-back
        fake.WritesDoNotStick = false;

        Assert.Equal(SessionRestoreResult.Restored, sm.EndSession());
        Assert.False(fake.PeekEnabled(Amd));
    }

    [Fact]
    public void Verify_failure_when_set_reports_error_but_write_lands_survives_crash()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false) { FailWrites = true };
        Assert.Equal(SessionApplyResult.VerifyFailed, Create(fake).Apply(Profiles.Make(), GamePid));
        Assert.True(File.Exists(JournalPath));

        fake.SimulateExternalChange(Amd, true); // write landed despite the error; then the app crashed
        fake.FailWrites = false;
        _alive.Remove(GamePid);

        var sm2 = Create(fake);
        sm2.RecoverUnfinishedSession();
        Assert.Equal(RecoveryResult.Restored, sm2.LastRecoveryResult);
        Assert.False(fake.PeekEnabled(Amd));
    }

    [Fact]
    public void Verify_failure_on_reapply_back_to_original_still_restores_our_earlier_value()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        var sm = Create(fake);
        Assert.Equal(SessionApplyResult.Applied, sm.Apply(Profiles.Make(), GamePid)); // false -> true
        fake.WritesDoNotStick = true;

        Assert.Equal(SessionApplyResult.VerifyFailed, sm.Apply(Profiles.Make(mode: GenerationMode.None), GamePid));
        Assert.True(fake.PeekEnabled(Amd));
        Assert.True(sm.ActiveSession!.PlannedValue);
        Assert.False(sm.ActiveSession.OriginalValue);

        fake.WritesDoNotStick = false;
        Assert.Equal(SessionRestoreResult.Restored, sm.EndSession());
        Assert.False(fake.PeekEnabled(Amd));
    }

    [Fact]
    public void Verify_failure_with_unreadable_state_keeps_journal()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        var sm = Create(fake);
        fake.BeforeSet = (_, _) => fake.FailReads = true; // write lands, but the state cannot be re-read

        Assert.Equal(SessionApplyResult.VerifyFailed, sm.Apply(Profiles.Make(), GamePid));
        Assert.NotNull(sm.ActiveSession);
        Assert.True(File.Exists(JournalPath));

        fake.BeforeSet = null;
        fake.FailReads = false;
        Assert.Equal(SessionRestoreResult.Restored, sm.EndSession());
        Assert.False(fake.PeekEnabled(Amd));
    }

    [Fact]
    public void Unavailable_adlx_reports_unavailable_and_touches_nothing()
    {
        var fake = FakeFluidMotionController.CreateUnavailable();
        var sm = Create(fake);
        Assert.Equal(SessionApplyResult.Unavailable, sm.Apply(Profiles.Make(), GamePid));
        Assert.False(File.Exists(JournalPath));
        Assert.Equal(SessionRestoreResult.NothingToRestore, sm.EndSession());
        Assert.False(sm.TryEmergencyDisable());
    }

    [Fact]
    public void Unsupported_driver_afmf_profile_is_unavailable_none_profile_is_fine()
    {
        var fake = new FakeFluidMotionController();
        fake.SetSupported(Amd, false);
        var sm = Create(fake);
        Assert.Equal(SessionApplyResult.Unavailable, sm.Apply(Profiles.Make(), GamePid));
        Assert.Equal(SessionApplyResult.AlreadyInDesiredState, sm.Apply(Profiles.Make(mode: GenerationMode.None), GamePid));
        Assert.Equal(0, fake.SetCallCount);
    }

    [Fact]
    public void Unreadable_state_is_unavailable()
    {
        var fake = new FakeFluidMotionController { FailReads = true };
        var sm = Create(fake);
        Assert.Equal(SessionApplyResult.Unavailable, sm.Apply(Profiles.Make(), GamePid));
        Assert.False(File.Exists(JournalPath));
    }

    [Fact]
    public void End_fails_and_keeps_journal_when_restore_write_fails()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        var sm = Create(fake);
        sm.Apply(Profiles.Make(), GamePid);
        fake.FailWrites = true;

        Assert.Equal(SessionRestoreResult.Failed, sm.EndSession());
        Assert.True(File.Exists(JournalPath));

        fake.FailWrites = false;
        Assert.Equal(SessionRestoreResult.Restored, sm.EndSession());
    }

    [Fact]
    public void Emergency_disable_turns_off_and_ends_session()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        var sm = Create(fake);
        sm.Apply(Profiles.Make(), GamePid);

        sm.EmergencyDisable();

        Assert.False(fake.PeekEnabled(Amd));
        Assert.Null(sm.ActiveSession);
        Assert.False(File.Exists(JournalPath));
        Assert.Equal(SessionRestoreResult.NothingToRestore, sm.EndSession());
    }

    [Fact]
    public void Emergency_disable_without_session_turns_off_global_afmf()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: true);
        Assert.True(Create(fake).TryEmergencyDisable());
        Assert.False(fake.PeekEnabled(Amd));
    }

    [Fact]
    public void Driver_change_since_profile_test_raises_suggestion()
    {
        var fake = new FakeFluidMotionController();
        var sm = Create(fake);
        DiagnosticsSuggestion? raised = null;
        sm.DiagnosticsSuggested += (_, s) => raised = s;

        sm.Apply(Profiles.Make(driver: "32.0.21001.9024"), GamePid);
        Assert.False(sm.DiagnosticsRecommended);
        sm.EndSession();

        fake.SimulateDriverUpdate(Amd, "32.0.22000.1000");
        Assert.Equal(SessionApplyResult.Applied, sm.Apply(Profiles.Make(driver: "32.0.21001.9024"), GamePid));
        Assert.True(sm.DiagnosticsRecommended);
        Assert.NotNull(raised);
        Assert.Equal("32.0.21001.9024", raised!.PreviousDriverVersion);
        Assert.Equal("32.0.22000.1000", raised.CurrentDriverVersion);

        sm.ClearDiagnosticsRecommendation();
        Assert.False(sm.DiagnosticsRecommended);
    }

    [Fact]
    public void Driver_change_since_crashed_session_raises_suggestion()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        Create(fake).Apply(Profiles.Make(driver: null), GamePid);
        _alive.Remove(GamePid);
        fake.SimulateDriverUpdate(Amd, "33.0.0.1");

        var sm2 = Create(fake);
        sm2.RecoverUnfinishedSession();
        Assert.True(sm2.DiagnosticsRecommended);
        Assert.Equal(RecoveryResult.Restored, sm2.LastRecoveryResult);
    }
}

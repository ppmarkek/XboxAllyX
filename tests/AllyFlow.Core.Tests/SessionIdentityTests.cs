using System.Diagnostics;
using System.Text.Json.Nodes;
using AllyFlow.Core.Contracts;
using AllyFlow.Core.Fakes;
using AllyFlow.Core.Sessions;

namespace AllyFlow.Core.Tests;

/// <summary>Process identity (PID reuse, reboot), same-session re-apply, journal read errors and the exit watcher.</summary>
public sealed class SessionIdentityTests : IDisposable
{
    private const int Amd = 1;
    private const int GamePid = 4242;
    private const int OtherPid = 5151;

    private static readonly DateTimeOffset Boot = new(2025, 10, 20, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset GameStart = new(2025, 10, 20, 11, 59, 0, TimeSpan.Zero);

    private readonly TempDir _dir = new();
    private readonly HashSet<int> _alive = [GamePid];
    private readonly Dictionary<int, DateTimeOffset> _starts = new() { [GamePid] = GameStart };
    private readonly Dictionary<int, string> _images = new() { [GamePid] = "Hades" };
    private DateTimeOffset? _boot = Boot;
    private readonly FixedTime _time = new(new DateTimeOffset(2025, 10, 20, 12, 0, 0, TimeSpan.Zero));

    private string JournalPath => _dir.File("session-journal.json");

    private DelegateProcessProbe Probe() => new(
        pid => _alive.Contains(pid),
        pid => _starts.TryGetValue(pid, out var s) ? s : null,
        pid => _images.GetValueOrDefault(pid),
        () => _boot);

    private SessionManager Create(FakeFluidMotionController fake) => new(fake, new SessionManagerOptions
    {
        JournalPath = JournalPath,
        TimeProvider = _time,
        ProcessProbe = Probe(),
    });

    public void Dispose() => _dir.Dispose();

    private static SessionJournal Journal(int version = SessionJournal.CurrentVersion, DateTimeOffset? start = null,
        string? image = null, DateTimeOffset? boot = null) => new()
    {
        Version = version,
        OriginalValue = false,
        PlannedValue = true,
        GpuIndex = Amd,
        GpuName = "AMD Radeon(TM) Graphics",
        GpuDeviceId = "150E",
        DriverVersion = "32.0.21001.9024",
        GameKey = @"C:\Games\Hades\Hades.exe",
        ProcessId = GamePid,
        ProcessStartTime = start,
        ProcessImageName = image,
        BootTime = boot,
        Timestamp = GameStart,
    };

    // ------------------------------------------------------------------ ProcessLiveness rule

    [Fact]
    public void Liveness_matching_identity_is_alive()
    {
        Assert.True(ProcessLiveness.IsAlive(Journal(start: GameStart, image: "hades", boot: Boot), Probe()));
    }

    [Fact]
    public void Liveness_dead_when_no_process()
    {
        _alive.Clear();
        Assert.False(ProcessLiveness.IsAlive(Journal(start: GameStart, image: "Hades", boot: Boot), Probe()));
    }

    [Fact]
    public void Liveness_journal_from_previous_boot_is_dead_even_if_unverifiable()
    {
        _starts.Clear(); // start time unreadable (e.g. protected process)
        var j = Journal(image: "Hades", boot: Boot.AddDays(-1));
        Assert.False(ProcessLiveness.IsAlive(j, Probe()));
    }

    [Fact]
    public void Liveness_small_boot_time_jitter_is_tolerated()
    {
        _starts.Clear();
        Assert.True(ProcessLiveness.IsAlive(Journal(image: "Hades", boot: Boot.AddSeconds(30)), Probe()));
    }

    [Fact]
    public void Liveness_different_image_name_is_dead()
    {
        _starts.Clear();
        _images[GamePid] = "svchost";
        Assert.False(ProcessLiveness.IsAlive(Journal(image: "Hades", boot: Boot), Probe()));
    }

    [Fact]
    public void Liveness_different_start_time_is_dead()
    {
        Assert.False(ProcessLiveness.IsAlive(Journal(start: GameStart.AddMinutes(-5), image: "Hades", boot: Boot), Probe()));
    }

    [Fact]
    public void Liveness_unverifiable_start_with_matching_image_is_alive()
    {
        _starts.Clear();
        Assert.True(ProcessLiveness.IsAlive(Journal(start: GameStart, image: "Hades", boot: Boot), Probe()));
    }

    [Fact]
    public void Liveness_old_journal_without_identity_is_dead_when_start_cannot_be_verified()
    {
        _starts.Clear();
        Assert.False(ProcessLiveness.IsAlive(Journal(version: 1, start: GameStart), Probe()));
        Assert.False(ProcessLiveness.IsAlive(Journal(version: 1, start: null), Probe()));
    }

    [Fact]
    public void Liveness_old_journal_with_verifiable_start_uses_it()
    {
        Assert.True(ProcessLiveness.IsAlive(Journal(version: 1, start: GameStart), Probe()));
        Assert.False(ProcessLiveness.IsAlive(Journal(version: 1, start: GameStart.AddHours(-1)), Probe()));
    }

    [Fact]
    public void System_probe_observes_current_process_and_boot_time()
    {
        var probe = SystemProcessProbe.Instance;
        using var self = Process.GetCurrentProcess();
        ProcessObservation? seen = probe.Observe(self.Id);
        Assert.NotNull(seen);
        Assert.Equal(self.ProcessName, seen!.ImageName);
        Assert.NotNull(seen.StartTime);

        DateTimeOffset boot = probe.GetBootTime()!.Value;
        Assert.True(boot <= seen.StartTime!.Value.AddSeconds(5));
        Assert.True(boot < DateTimeOffset.UtcNow);

        var j = Journal(start: seen.StartTime, image: seen.ImageName, boot: boot) with { ProcessId = self.Id };
        Assert.True(ProcessLiveness.IsAlive(j, probe));
        Assert.False(ProcessLiveness.IsAlive(j with { BootTime = boot.AddDays(-3) }, probe));
        Assert.False(ProcessLiveness.IsAlive(j with { ProcessImageName = "definitely-not-this-process" }, probe));
    }

    [Fact]
    public void System_probe_returns_null_for_missing_process()
    {
        Assert.Null(SystemProcessProbe.Instance.Observe(int.MaxValue - 1));
    }

    // ------------------------------------------------------------------ SessionManager integration

    [Fact]
    public void Apply_records_process_identity_and_boot_time()
    {
        var sm = Create(new FakeFluidMotionController());
        sm.Apply(Profiles.Make(), GamePid);
        var node = JsonNode.Parse(File.ReadAllText(JournalPath))!.AsObject();
        Assert.Equal(SessionJournal.CurrentVersion, (int)node["version"]!);
        Assert.Equal("Hades", (string?)node["processImageName"]);
        Assert.Equal(Boot, node["bootTime"]!.GetValue<DateTimeOffset>());
        Assert.Equal(GameStart, node["processStartTime"]!.GetValue<DateTimeOffset>());
    }

    [Fact]
    public void After_reboot_reused_pid_does_not_keep_session_alive()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        _starts.Clear(); // start time never readable for this "protected" game
        Create(fake).Apply(Profiles.Make(), GamePid);
        Assert.True(fake.PeekEnabled(Amd));

        // Reboot: same PID now belongs to some other process with an unreadable start time.
        _boot = Boot.AddHours(30);
        _images[GamePid] = "Hades"; // even the same image name does not matter: another boot

        var sm2 = Create(fake);
        sm2.RecoverUnfinishedSession();
        Assert.Equal(RecoveryResult.Restored, sm2.LastRecoveryResult);
        Assert.False(fake.PeekEnabled(Amd));
        Assert.False(File.Exists(JournalPath));
    }

    [Fact]
    public void Reused_pid_with_other_image_does_not_block_other_game()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        _starts.Clear();
        Create(fake).Apply(Profiles.Make(), GamePid);
        _images[GamePid] = "explorer"; // game exited, PID reused
        _alive.Add(OtherPid);

        var sm2 = Create(fake);
        Assert.Equal(SessionApplyResult.AlreadyInDesiredState,
            sm2.Apply(Profiles.Make(@"C:\Games\Other\Other.exe", GenerationMode.None), OtherPid));
        Assert.False(fake.PeekEnabled(Amd)); // first game's AFMF reverted
        Assert.Equal(OtherPid, sm2.ActiveSession!.ProcessId);
    }

    [Fact]
    public void Old_v1_journal_with_unverifiable_start_is_recovered_as_dead()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        Create(fake).Apply(Profiles.Make(), GamePid);
        var node = JsonNode.Parse(File.ReadAllText(JournalPath))!.AsObject();
        node["version"] = 1;
        node.Remove("processImageName");
        node.Remove("bootTime");
        File.WriteAllText(JournalPath, node.ToJsonString());
        _starts.Clear(); // cannot verify now

        var sm2 = Create(fake);
        sm2.RecoverUnfinishedSession();
        Assert.Equal(RecoveryResult.Restored, sm2.LastRecoveryResult);
        Assert.False(fake.PeekEnabled(Amd));
    }

    [Fact]
    public void Same_pid_and_game_but_new_process_start_is_a_new_session()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        var sm = Create(fake);
        Assert.Equal(SessionApplyResult.Applied, sm.Apply(Profiles.Make(), GamePid)); // false -> true

        // Game restarted and got the same PID (new start time). The old session must be closed by the restore rule
        // first, so the new session does not carry the old one over.
        _starts[GamePid] = GameStart.AddMinutes(30);
        _time.Now = _time.Now.AddMinutes(31);

        Assert.Equal(SessionApplyResult.AlreadyInDesiredState, sm.Apply(Profiles.Make(mode: GenerationMode.None), GamePid));
        Assert.False(fake.PeekEnabled(Amd));
        Assert.Equal(_time.Now, sm.ActiveSession!.StartedAt);
        Assert.Equal(GameStart.AddMinutes(30), sm.ActiveSession.ProcessStartTime);
    }

    [Fact]
    public void Same_pid_game_and_start_is_the_same_session()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        var sm = Create(fake);
        var started = _time.Now;
        sm.Apply(Profiles.Make(), GamePid);
        _time.Now = started.AddMinutes(5);

        Assert.Equal(SessionApplyResult.Applied, sm.Apply(Profiles.Make(mode: GenerationMode.None), GamePid));
        Assert.Equal(started, sm.ActiveSession!.StartedAt);
        Assert.False(sm.ActiveSession.OriginalValue);
    }

    // ------------------------------------------------------------------ journal read errors

    private FileStream LockJournal() => new(JournalPath, FileMode.Open, FileAccess.Read, FileShare.None);

    [Fact]
    public void Unreadable_journal_is_kept_and_every_operation_refuses()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        Create(fake).Apply(Profiles.Make(), GamePid);
        _alive.Remove(GamePid);
        _alive.Add(OtherPid);
        int sets = fake.SetCallCount;

        var sm2 = Create(fake);
        using (LockJournal())
        {
            sm2.RecoverUnfinishedSession();
            Assert.Equal(RecoveryResult.Failed, sm2.LastRecoveryResult);
            Assert.NotNull(sm2.LastJournalError);

            Assert.Equal(SessionRestoreResult.Failed, sm2.EndSession());
            Assert.Equal(SessionApplyResult.VerifyFailed,
                sm2.Apply(Profiles.Make(@"C:\Games\Other\Other.exe", GenerationMode.None), OtherPid));
            Assert.Equal(sets, fake.SetCallCount);
            Assert.True(fake.PeekEnabled(Amd));
        }
        Assert.True(File.Exists(JournalPath));

        sm2.RecoverUnfinishedSession();
        Assert.Equal(RecoveryResult.Restored, sm2.LastRecoveryResult);
        Assert.Null(sm2.LastJournalError);
        Assert.False(fake.PeekEnabled(Amd));
    }

    [Fact]
    public void Emergency_disable_with_unreadable_journal_turns_off_but_keeps_journal()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        Create(fake).Apply(Profiles.Make(), GamePid);

        var sm2 = Create(fake);
        using (LockJournal())
        {
            Assert.True(sm2.TryEmergencyDisable());
        }
        Assert.False(fake.PeekEnabled(Amd));
        Assert.True(File.Exists(JournalPath));
    }

    // ------------------------------------------------------------------ exit watcher

    [Fact]
    public void Exit_watcher_reports_once_when_game_exits()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        var sm = Create(fake);
        using var watcher = new SessionExitWatcher(sm, startTimer: false);
        var exited = new List<SessionJournal>();
        watcher.GameExited += (_, j) => exited.Add(j);

        Assert.False(watcher.Poll()); // no session
        sm.Apply(Profiles.Make(), GamePid);
        Assert.False(watcher.Poll()); // game runs

        _alive.Remove(GamePid);
        Assert.True(watcher.Poll());
        Assert.False(watcher.Poll()); // reported once, even though the session is still open
        Assert.Single(exited);
        Assert.Equal(GamePid, exited[0].ProcessId);

        Assert.Equal(SessionRestoreResult.Restored, sm.EndSession());
        Assert.False(fake.PeekEnabled(Amd));
        Assert.False(watcher.Poll());

        // A later session of the same game is watched again.
        _alive.Add(GamePid);
        _starts[GamePid] = GameStart.AddHours(1);
        _time.Now = _time.Now.AddHours(1);
        sm.Apply(Profiles.Make(), GamePid);
        _alive.Remove(GamePid);
        Assert.True(watcher.Poll());
        Assert.Equal(2, exited.Count);
    }

    [Fact]
    public void Exit_watcher_detects_pid_reuse()
    {
        var sm = Create(new FakeFluidMotionController(afmfInitiallyEnabled: false));
        using var watcher = new SessionExitWatcher(sm, startTimer: false);
        sm.Apply(Profiles.Make(), GamePid);
        _starts[GamePid] = GameStart.AddMinutes(10); // game exited, PID reused at once
        Assert.True(watcher.Poll());
    }

    [Fact]
    public void Exit_watcher_timer_ends_session_in_background()
    {
        var fake = new FakeFluidMotionController(afmfInitiallyEnabled: false);
        var running = new[] { 1 }; // read by the timer thread
        var sm = new SessionManager(fake, new SessionManagerOptions
        {
            JournalPath = JournalPath,
            TimeProvider = _time,
            ProcessProbe = new DelegateProcessProbe(_ => Volatile.Read(ref running[0]) == 1, _ => GameStart, _ => "Hades", () => Boot),
        });
        sm.Apply(Profiles.Make(), GamePid);
        using var done = new ManualResetEventSlim();
        SessionRestoreResult? result = null;
        using var watcher = new SessionExitWatcher(sm, TimeSpan.FromMilliseconds(20));
        watcher.GameExited += (_, _) =>
        {
            result = sm.EndSession();
            done.Set();
        };

        Volatile.Write(ref running[0], 0);
        Assert.True(done.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(SessionRestoreResult.Restored, result);
        Assert.False(fake.PeekEnabled(Amd));
        Assert.Null(sm.ActiveSession);
    }
}

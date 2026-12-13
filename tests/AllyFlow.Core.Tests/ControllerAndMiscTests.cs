using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AllyFlow.Core.Adlx;
using AllyFlow.Core.Contracts;
using AllyFlow.Core.Fakes;
using AllyFlow.Core.Interop;
using AllyFlow.Core.Power;
using AllyFlow.Core.Sessions;

namespace AllyFlow.Core.Tests;

public sealed class AdlxControllerTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void Missing_native_dll_reports_unavailable_without_throwing()
    {
        if (NativeSmoke.Enabled) return; // DLL deliberately reachable in smoke mode
        // AllyFlow.Native.dll is not deployed next to the test assembly.
        Assert.False(File.Exists(Path.Combine(AppContext.BaseDirectory, "AllyFlow.Native.dll")),
            "Test assumes the native DLL is absent.");

        using var c = new AdlxFluidMotionController();
        Assert.False(c.IsAvailable);
        Assert.Contains("AllyFlow.Native", c.UnavailableReason);
        Assert.Empty(c.GetGpus());
        Assert.Null(c.SelectTargetGpu());
        Assert.False(c.IsAfmfSupported(0));
        Assert.Null(c.IsAfmfEnabled(0));
        Assert.False(c.TrySetAfmfEnabled(0, true));
        Assert.Null(c.TryGetGpuMetrics(0));
        Assert.False(c.Reinitialize());
        Assert.Equal(FrameGenState.Unavailable, FrameGenStateResolver.Resolve(c));
    }

    [Fact]
    public void Session_manager_over_missing_dll_is_unavailable()
    {
        using var dir = new TempDir();
        using var c = new AdlxFluidMotionController();
        var sm = new SessionManager(c, new SessionManagerOptions { JournalPath = dir.File("j.json") });
        sm.RecoverUnfinishedSession();
        Assert.Equal(SessionApplyResult.Unavailable, sm.Apply(Profiles.Make(), Environment.ProcessId));
    }

    /// <summary>Opt-in: set ALLYFLOW_NATIVE_SMOKE=1 and put the folder with AllyFlow.Native.dll on PATH.</summary>
    [Fact]
    public void Smoke_real_native_dll_when_enabled()
    {
        if (!NativeSmoke.Enabled) return;
        using var c = new AdlxFluidMotionController();
        output.WriteLine($"available={c.IsAvailable} reason={c.UnavailableReason} adlx={c.AdlxVersion} gpus={string.Join("; ", c.GetGpus())}");
        if (!c.IsAvailable)
        {
            // DLL loaded and answered (e.g. AF_ERR_NO_AMD_GPU / ADLX missing on a dev box).
            Assert.DoesNotContain("not found", c.UnavailableReason);
            return;
        }
        var gpu = c.SelectTargetGpu();
        if (gpu is null) return;
        bool supported = c.IsAfmfSupported(gpu.Index);
        Assert.Equal(supported, c.IsAfmfEnabled(gpu.Index) is not null);
    }

    [Fact]
    public void Native_struct_layout_matches_header()
    {
        Assert.Equal(304, Unsafe.SizeOf<AfGpuInfo>());
        Assert.Equal(288, (int)Marshal.OffsetOf<AfGpuInfo>(nameof(AfGpuInfo.UniqueId)));
        Assert.Equal(296, (int)Marshal.OffsetOf<AfGpuInfo>(nameof(AfGpuInfo.VramMb)));
        Assert.Equal(56, (int)Marshal.OffsetOf<AfGpuMetrics>(nameof(AfGpuMetrics.TimestampMs)));
        Assert.Equal(64, Unsafe.SizeOf<AfGpuMetrics>());
        Assert.Equal(20, Unsafe.SizeOf<AfAfmfTuning>());
        Assert.Equal(16, (int)Marshal.OffsetOf<AfAfmfTuning>(nameof(AfAfmfTuning.FastMotionResponse)));
    }

    [Fact]
    public void DecodeUtf8_stops_at_nul()
    {
        byte[] buf = [.. "Radeon™"u8, 0, (byte)'x', (byte)'y'];
        Assert.Equal("Radeon™", NativeMethods.DecodeUtf8(buf));
    }
}

public sealed class GpuSelectionTests
{
    private static GpuInfo G(int i, string vendor, bool integrated) => new(i, $"gpu{i}", vendor, "0", "1", "1", integrated, 100 + i);

    [Fact]
    public void Prefers_integrated_amd_then_any_amd()
    {
        Assert.Equal(2, GpuSelection.SelectTarget([G(0, "10DE", false), G(1, "1002", false), G(2, "1002", true)])!.Index);
        Assert.Equal(1, GpuSelection.SelectTarget([G(0, "8086", true), G(1, "0x1002", false)])!.Index);
        Assert.Null(GpuSelection.SelectTarget([G(0, "8086", true), G(1, "10DE", false)]));
        Assert.Null(GpuSelection.SelectTarget([]));
    }

    [Fact]
    public void Fake_selects_integrated_radeon()
    {
        using var fake = new FakeFluidMotionController();
        var gpu = fake.SelectTargetGpu();
        Assert.NotNull(gpu);
        Assert.True(gpu!.IsIntegrated);
        Assert.Equal("1002", gpu.VendorId);
    }
}

public sealed class FrameGenStateResolverTests
{
    private static readonly DateTimeOffset Date = new(2025, 10, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(false, true, true, true, true, FrameGenState.Unavailable)]
    [InlineData(true, false, true, true, true, FrameGenState.Unavailable)]
    [InlineData(true, true, null, true, true, FrameGenState.Unavailable)]
    [InlineData(true, true, false, true, true, FrameGenState.Off)]
    [InlineData(true, true, true, false, false, FrameGenState.OnUnconfirmed)]
    [InlineData(true, true, true, true, false, FrameGenState.Working)]
    [InlineData(true, true, true, false, true, FrameGenState.Working)]
    public void Resolves(bool avail, bool supported, bool? enabled, bool telemetry, bool manual, FrameGenState expected) =>
        Assert.Equal(expected, FrameGenStateResolver.Resolve(avail, supported, enabled, telemetry, manual ? Date : null));

    [Fact]
    public void Resolves_from_controller()
    {
        using var fake = new FakeFluidMotionController(afmfInitiallyEnabled: true);
        Assert.Equal(FrameGenState.OnUnconfirmed, FrameGenStateResolver.Resolve(fake));
        Assert.Equal(FrameGenState.Working, FrameGenStateResolver.Resolve(fake, Profiles.Make(manual: Date)));
        Assert.Equal(FrameGenState.Working, FrameGenStateResolver.Resolve(fake, null, telemetryConfirmsGeneration: true));
        fake.SimulateExternalChange(1, false);
        Assert.Equal(FrameGenState.Off, FrameGenStateResolver.Resolve(fake, Profiles.Make(manual: Date)));
        Assert.Equal(FrameGenState.Unavailable, FrameGenStateResolver.Resolve(FakeFluidMotionController.CreateUnavailable()));
    }
}

public sealed class FakeControllerTests
{
    [Fact]
    public void Simulations_behave_as_documented()
    {
        using var fake = new FakeFluidMotionController();
        Assert.True(fake.TrySetAfmfEnabled(1, true));
        Assert.True(fake.IsAfmfEnabled(1));

        fake.FailWrites = true;
        Assert.False(fake.TrySetAfmfEnabled(1, false));
        Assert.True(fake.PeekEnabled(1));
        fake.FailWrites = false;

        fake.WritesDoNotStick = true;
        Assert.False(fake.TrySetAfmfEnabled(1, false));
        Assert.True(fake.PeekEnabled(1));
        fake.WritesDoNotStick = false;

        fake.SimulateExternalChange(1, false);
        Assert.False(fake.IsAfmfEnabled(1));

        fake.FailReads = true;
        Assert.Null(fake.IsAfmfEnabled(1));

        var u = FakeFluidMotionController.CreateUnavailable("no adlx");
        Assert.False(u.IsAvailable);
        Assert.Equal("no adlx", u.UnavailableReason);
        Assert.Empty(u.GetGpus());
    }
}

public sealed class PowerSourceMonitorTests
{
    [Fact]
    public void Change_outside_game_raises_event_without_suggestion()
    {
        var src = PowerSource.AC;
        using var m = new PowerSourceMonitor(Timeout.InfiniteTimeSpan, () => src);
        PowerSourceChangedEventArgs? e = null;
        m.PowerSourceChanged += (_, a) => e = a;

        m.Poll();
        Assert.Null(e);

        src = PowerSource.Battery;
        m.Poll();
        Assert.Equal(new PowerSourceChangedEventArgs(PowerSource.AC, PowerSource.Battery, false), e);
        Assert.Equal(PowerSource.Battery, m.Current);
        Assert.Null(m.NextLaunchSuggestion);
    }

    [Fact]
    public void Change_during_game_only_suggests_profile_for_next_launch()
    {
        var src = PowerSource.AC;
        using var m = new PowerSourceMonitor(Timeout.InfiniteTimeSpan, () => src);
        PowerSourceChangedEventArgs? e = null;
        m.PowerSourceChanged += (_, a) => e = a;

        m.BeginGameSession();
        src = PowerSource.Battery;
        m.Poll();
        Assert.True(e!.DuringGameSession);
        Assert.Equal(PowerSource.Battery, m.NextLaunchSuggestion);
        m.EndGameSession();
        Assert.Equal(PowerSource.Battery, m.NextLaunchSuggestion);
        m.AcknowledgeSuggestion();
        Assert.Null(m.NextLaunchSuggestion);
    }

    [Theory]
    [InlineData(0, 0, PowerSource.Battery)]
    [InlineData(1, 0, PowerSource.AC)]
    [InlineData(255, 0, PowerSource.AC)]
    [InlineData(0, 128, PowerSource.AC)]
    public void Maps_system_power_status(byte ac, byte flag, PowerSource expected) =>
        Assert.Equal(expected, PowerSourceMonitor.FromStatus(ac, flag));

    [Fact]
    public void Reads_real_system_status()
    {
        var s = PowerSourceMonitor.ReadSystemPowerSource();
        Assert.True(s is PowerSource.AC or PowerSource.Battery);
    }
}

internal static class NativeSmoke
{
    public static bool Enabled => Environment.GetEnvironmentVariable("ALLYFLOW_NATIVE_SMOKE") == "1";
}

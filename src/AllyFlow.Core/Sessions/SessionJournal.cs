using System.Diagnostics;

namespace AllyFlow.Core.Sessions;

/// <summary>
/// Written to disk (flushed) BEFORE the app changes AFMF, so a crash can be undone on next start.
/// </summary>
public sealed record SessionJournal
{
    /// <summary>Journal format. 2 = process identity (<see cref="ProcessImageName"/>, <see cref="BootTime"/>) recorded.</summary>
    public const int CurrentVersion = 2;

    /// <summary>Defaults to 1 so a journal without the field is treated as the oldest format; Apply writes <see cref="CurrentVersion"/>.</summary>
    public int Version { get; init; } = 1;
    public required bool OriginalValue { get; init; }
    public required bool PlannedValue { get; init; }
    public required int GpuIndex { get; init; }
    /// <summary>ADLX UniqueId (<see cref="AllyFlow.Core.Contracts.GpuInfo.UniqueId"/>). Used to find the adapter again after sleep.</summary>
    public int? GpuUniqueId { get; init; }
    public required string GpuName { get; init; }
    public required string GpuDeviceId { get; init; }
    public required string DriverVersion { get; init; }
    public required string GameKey { get; init; }
    public required int ProcessId { get; init; }
    /// <summary>Guards against PID reuse when checking whether the game is still running. Null if it could not be read.</summary>
    public DateTimeOffset? ProcessStartTime { get; init; }
    /// <summary>Process name of the game (without .exe), read at Apply. Null if it could not be read or in v1 journals.</summary>
    public string? ProcessImageName { get; init; }
    /// <summary>Boot time of the system the journal was written on. A journal from a previous boot has a dead game.</summary>
    public DateTimeOffset? BootTime { get; init; }
    /// <summary>Time of the last journal write.</summary>
    public required DateTimeOffset Timestamp { get; init; }
    /// <summary>When the session began (first Apply for this game process). Null in journals from older builds.</summary>
    public DateTimeOffset? StartedAt { get; init; }
}

/// <summary>What could be read about a running process. Null members mean "could not read" (e.g. access denied).</summary>
public sealed record ProcessObservation(DateTimeOffset? StartTime, string? ImageName);

/// <summary>Reads process identity for <see cref="ProcessLiveness"/>.</summary>
public interface IProcessProbe
{
    /// <summary>Boot time of the current system, or null if unknown.</summary>
    DateTimeOffset? GetBootTime();
    /// <summary>Identity of a running process, or null if no such process runs.</summary>
    ProcessObservation? Observe(int processId);
}

/// <summary>
/// Decides whether the game process recorded in a journal is still the one running under its PID.
/// <list type="bullet">
/// <item>No process with the PID: dead.</item>
/// <item>Journal from another boot (boot times differ by more than <see cref="BootTimeTolerance"/>): dead.</item>
/// <item>Different image name: dead (PID reused by another program).</item>
/// <item>Start time known on both sides: alive only if equal within <see cref="StartTimeTolerance"/>.</item>
/// <item>Start time cannot be verified: alive for v2 journals (boot and image already matched as far as readable);
///   dead for v1 journals, which carry nothing else to verify.</item>
/// </list>
/// </summary>
public static class ProcessLiveness
{
    public static readonly TimeSpan StartTimeTolerance = TimeSpan.FromSeconds(1);
    /// <summary>Boot time is derived from the wall clock minus uptime, so clock corrections shift it slightly.</summary>
    public static readonly TimeSpan BootTimeTolerance = TimeSpan.FromMinutes(2);

    public static bool IsAlive(SessionJournal j, IProcessProbe probe)
    {
        ArgumentNullException.ThrowIfNull(j);
        ArgumentNullException.ThrowIfNull(probe);

        if (j.BootTime is { } journalBoot && probe.GetBootTime() is { } nowBoot &&
            (journalBoot - nowBoot).Duration() > BootTimeTolerance)
            return false;

        ProcessObservation? seen = probe.Observe(j.ProcessId);
        if (seen is null) return false;

        if (j.ProcessImageName is { } expectedName && seen.ImageName is { } actualName &&
            !string.Equals(expectedName, actualName, StringComparison.OrdinalIgnoreCase))
            return false;

        if (j.ProcessStartTime is { } expectedStart && seen.StartTime is { } actualStart)
            return (actualStart - expectedStart).Duration() < StartTimeTolerance;

        return j.Version >= 2;
    }
}

public sealed class SystemProcessProbe : IProcessProbe
{
    public static SystemProcessProbe Instance { get; } = new();

    /// <summary>Wall clock minus <see cref="Environment.TickCount64"/> (GetTickCount64, which includes sleep time).</summary>
    public DateTimeOffset? GetBootTime() =>
        DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    public ProcessObservation? Observe(int processId)
    {
        Process p;
        try
        {
            p = Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return null; // no such process
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        using (p)
        {
            try
            {
                if (p.HasExited) return null;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or NotSupportedException)
            {
                // Cannot open the process (e.g. protected/elevated): it exists, identity is checked below.
            }
            catch (InvalidOperationException)
            {
                return null;
            }

            string? name;
            try { name = p.ProcessName; } // from the system process list, needs no access rights
            catch (InvalidOperationException) { return null; } // exited meanwhile
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or NotSupportedException) { name = null; }

            DateTimeOffset? start;
            try { start = new DateTimeOffset(p.StartTime); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
                                           or NotSupportedException)
            {
                start = null;
            }
            return new ProcessObservation(start, name);
        }
    }
}

/// <summary>Delegate-based probe for tests. By default reports a process with unknown start time and name.</summary>
public sealed class DelegateProcessProbe(
    Func<int, bool> isAlive,
    Func<int, DateTimeOffset?>? startTime = null,
    Func<int, string?>? imageName = null,
    Func<DateTimeOffset?>? bootTime = null) : IProcessProbe
{
    public DateTimeOffset? GetBootTime() => bootTime?.Invoke();

    public ProcessObservation? Observe(int processId) =>
        isAlive(processId) ? new ProcessObservation(startTime?.Invoke(processId), imageName?.Invoke(processId)) : null;
}

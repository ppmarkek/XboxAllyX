using System.Diagnostics;

namespace AllyFlow.Core.Sessions;

/// <summary>
/// Written to disk (flushed) BEFORE the app changes AFMF, so a crash can be undone on next start.
/// </summary>
public sealed record SessionJournal
{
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
    /// <summary>Guards against PID reuse when checking whether the game is still running.</summary>
    public DateTimeOffset? ProcessStartTime { get; init; }
    /// <summary>Time of the last journal write.</summary>
    public required DateTimeOffset Timestamp { get; init; }
    /// <summary>When the session began (first Apply for this game process). Null in journals from older builds.</summary>
    public DateTimeOffset? StartedAt { get; init; }
}

/// <summary>Checks whether the game process from a journal is still running.</summary>
public interface IProcessProbe
{
    /// <summary>Start time of a live process, or null if unknown (e.g. access denied).</summary>
    DateTimeOffset? GetStartTime(int processId);
    /// <summary>True if <paramref name="processId"/> is running and (when known) started at <paramref name="expectedStartTime"/>.</summary>
    bool IsAlive(int processId, DateTimeOffset? expectedStartTime);
}

public sealed class SystemProcessProbe : IProcessProbe
{
    public static SystemProcessProbe Instance { get; } = new();

    public DateTimeOffset? GetStartTime(int processId)
    {
        try
        {
            using var p = Process.GetProcessById(processId);
            return new DateTimeOffset(p.StartTime);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    public bool IsAlive(int processId, DateTimeOffset? expectedStartTime)
    {
        try
        {
            using var p = Process.GetProcessById(processId);
            if (p.HasExited) return false;
            if (expectedStartTime is null) return true;
            DateTimeOffset start;
            try { start = new DateTimeOffset(p.StartTime); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                return true; // cannot verify (e.g. elevated process): assume it is the same one
            }
            return (start - expectedStartTime.Value).Duration() < TimeSpan.FromSeconds(1);
        }
        catch (ArgumentException)
        {
            return false; // no such process
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return true; // exists but inaccessible
        }
    }
}

/// <summary>Delegate-based probe for tests.</summary>
public sealed class DelegateProcessProbe(Func<int, bool> isAlive, Func<int, DateTimeOffset?>? startTime = null) : IProcessProbe
{
    public DateTimeOffset? GetStartTime(int processId) => startTime?.Invoke(processId);
    public bool IsAlive(int processId, DateTimeOffset? expectedStartTime) => isAlive(processId);
}

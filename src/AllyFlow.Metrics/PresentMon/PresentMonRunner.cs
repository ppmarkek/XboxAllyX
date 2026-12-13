using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using AllyFlow.Metrics.Frames;

namespace AllyFlow.Metrics.PresentMon;

/// <summary>Records presents of one process for a fixed time. Implemented by <see cref="PresentMonRunner"/>; fakeable in tests.</summary>
public interface IFrameCaptureSource
{
    Task<FrameCapture> CaptureAsync(int processId, TimeSpan duration, CancellationToken ct = default);
}

public enum PresentMonErrorKind
{
    ExecutableNotFound,
    /// <summary>Not elevated and not in "Performance Log Users".</summary>
    AccessDenied,
    SessionAlreadyRunning,
    ProcessFailed,
    Timeout,
}

public sealed class PresentMonException(PresentMonErrorKind kind, string message, string? stderr = null, int? exitCode = null)
    : Exception(message)
{
    public PresentMonErrorKind Kind { get; } = kind;
    public string? StandardError { get; } = stderr;
    public int? ExitCode { get; } = exitCode;
}

public sealed class PresentMonOptions
{
    public const string PinnedVersion = "2.6.1";
    public const string PinnedFileName = "PresentMon-" + PinnedVersion + "-x64.exe";

    /// <summary>Full path to the console exe. Null: env ALLYFLOW_PRESENTMON, then tools\presentmon\ next to the app.</summary>
    public string? ExecutablePath { get; init; }
    /// <summary>Prefix of the ETW session name; a GUID is appended per run so parallel captures don't collide.</summary>
    public string SessionNamePrefix { get; init; } = "AllyFlow";
    /// <summary>
    /// Adds <c>--track_frame_type</c> (beta in 2.6.1). Generated frames show up only if the driver emits
    /// Intel-PresentMon provider events; for AFMF this is unconfirmed and must be checked on the device.
    /// </summary>
    public bool TrackFrameType { get; init; } = true;
    /// <summary>Where the per-run CSV is written. Default: %TEMP%\AllyFlow\presentmon.</summary>
    public string? WorkDirectory { get; init; }
    public bool KeepCsv { get; init; }
    /// <summary>Extra time PresentMon gets to start/flush beyond the capture duration before it is killed.</summary>
    public TimeSpan ExitGrace { get; init; } = TimeSpan.FromSeconds(20);
    /// <summary>Skip the admin / Performance Log Users pre-check (PresentMon still reports access denied).</summary>
    public bool SkipRightsCheck { get; init; }
}

/// <summary>
/// Runs the PresentMon 2.x console app (flags verified against v2.6.1 PresentMon/CommandLine.cpp):
/// <c>--process_id N --output_file F --timed S --terminate_after_timed --stop_existing_session
/// --session_name AllyFlow-GUID --no_console_stats [--track_frame_type]</c>.
/// On cancel the process tree is killed and the ETW session is stopped with <c>--terminate_existing_session</c>.
/// </summary>
public sealed class PresentMonRunner(PresentMonOptions? options = null) : IFrameCaptureSource
{
    private readonly PresentMonOptions _o = options ?? new PresentMonOptions();

    /// <summary>The last CSV path written (kept only when <see cref="PresentMonOptions.KeepCsv"/>).</summary>
    public string? LastCsvPath { get; private set; }

    public string? ResolveExecutable()
    {
        if (_o.ExecutablePath is { } p) return File.Exists(p) ? p : null;
        var env = Environment.GetEnvironmentVariable("ALLYFLOW_PRESENTMON");
        if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
        var local = Path.Combine(AppContext.BaseDirectory, "tools", "presentmon", PresentMonOptions.PinnedFileName);
        return File.Exists(local) ? local : null;
    }

    /// <summary>True when the current user may start a realtime ETW session (admin or Performance Log Users).</summary>
    public static bool HasCaptureRights(out string reason)
    {
        if (!OperatingSystem.IsWindows()) { reason = "PresentMon runs only on Windows."; return false; }
        using var id = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(id);
        if (principal.IsInRole(WindowsBuiltInRole.Administrator)) { reason = "elevated"; return true; }
        // S-1-5-32-559 = BUILTIN\Performance Log Users. Membership counts only after sign-out/sign-in.
        if (principal.IsInRole(new SecurityIdentifier("S-1-5-32-559"))) { reason = "Performance Log Users"; return true; }
        reason = AccessDeniedMessage;
        return false;
    }

    internal const string AccessDeniedMessage =
        "PresentMon needs administrator rights or membership in the \"Performance Log Users\" group. " +
        "Run Ally Flow as administrator, or add your account to the group " +
        "(lusrmgr.msc or: net localgroup \"Performance Log Users\" %USERNAME% /add) and sign out and back in.";

    /// <summary>Builds the argument list. Public for diagnostics and tests.</summary>
    public IReadOnlyList<string> BuildArguments(int processId, TimeSpan duration, string outputCsv, string sessionName)
    {
        int seconds = Math.Max(1, (int)Math.Ceiling(duration.TotalSeconds)); // --timed takes whole seconds (UINT)
        var a = new List<string>
        {
            "--process_id", processId.ToString(CultureInfo.InvariantCulture),
            "--output_file", outputCsv,
            "--timed", seconds.ToString(CultureInfo.InvariantCulture),
            "--terminate_after_timed",
            "--stop_existing_session",
            "--session_name", sessionName,
            "--no_console_stats",
        };
        if (_o.TrackFrameType) a.Add("--track_frame_type");
        return a;
    }

    /// <summary>Runs <c>--help</c> and returns the version from its first line ("PresentMon 2.6.1"). No capture.</summary>
    public async Task<string?> GetVersionAsync(CancellationToken ct = default)
    {
        var exe = ResolveExecutable() ?? throw NotFound();
        var r = await RunAsync(exe, ["--help"], TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
        var m = Regex.Match(r.Stderr + "\n" + r.Stdout, @"PresentMon\s+(\d+\.\d+\.\d+)");
        return m.Success ? m.Groups[1].Value : null;
    }

    public async Task<FrameCapture> CaptureAsync(int processId, TimeSpan duration, CancellationToken ct = default)
    {
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        var exe = ResolveExecutable() ?? throw NotFound();
        if (!_o.SkipRightsCheck && !HasCaptureRights(out var why))
            throw new PresentMonException(PresentMonErrorKind.AccessDenied, why);

        var dir = _o.WorkDirectory ?? Path.Combine(Path.GetTempPath(), "AllyFlow", "presentmon");
        Directory.CreateDirectory(dir);
        var session = $"{_o.SessionNamePrefix}-{Guid.NewGuid():N}";
        var csv = Path.Combine(dir, session + ".csv");

        try
        {
            var r = await RunAsync(exe, BuildArguments(processId, duration, csv, session), duration + _o.ExitGrace, ct,
                onKilled: () => StopSession(exe, session)).ConfigureAwait(false);
            ThrowOnFailure(r);
            if (!File.Exists(csv)) return FrameCapture.Empty; // no presents from the process during the interval
            var capture = PresentMonCsvParser.ParseFile(csv);
            LastCsvPath = _o.KeepCsv ? csv : null;
            return capture;
        }
        finally
        {
            if (!_o.KeepCsv) TryDelete(csv);
        }
    }

    internal static void ThrowOnFailure(ProcessResult r)
    {
        if (r.TimedOut)
            throw new PresentMonException(PresentMonErrorKind.Timeout, "PresentMon did not exit in time and was killed.", r.Stderr, r.ExitCode);
        if (r.ExitCode == 0) return;
        if (r.Stderr.Contains("access denied", StringComparison.OrdinalIgnoreCase)
            || r.Stderr.Contains("Performance Log Users", StringComparison.OrdinalIgnoreCase))
            throw new PresentMonException(PresentMonErrorKind.AccessDenied, AccessDeniedMessage, r.Stderr, r.ExitCode);
        if (r.Stderr.Contains("already running", StringComparison.OrdinalIgnoreCase))
            throw new PresentMonException(PresentMonErrorKind.SessionAlreadyRunning, "A PresentMon session with this name is already running.", r.Stderr, r.ExitCode);
        throw new PresentMonException(PresentMonErrorKind.ProcessFailed,
            $"PresentMon exited with code {r.ExitCode}: {FirstLine(r.Stderr)}", r.Stderr, r.ExitCode);
    }

    private static void StopSession(string exe, string session)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe)
            {
                ArgumentList = { "--terminate_existing_session", "--session_name", session },
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true,
            });
            if (p is not null && !p.WaitForExit(10_000)) p.Kill(entireProcessTree: true);
        }
        catch { /* best effort: the session may never have started */ }
    }

    internal sealed record ProcessResult(int ExitCode, string Stdout, string Stderr, bool TimedOut);

    private static async Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, TimeSpan timeout,
        CancellationToken ct, Action? onKilled = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (stdout) stdout.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.AppendLine(e.Data); };
        try { p.Start(); }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new PresentMonException(PresentMonErrorKind.ProcessFailed, $"Cannot start PresentMon: {e.Message}");
        }
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        try
        {
            await p.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            onKilled?.Invoke();
            ct.ThrowIfCancellationRequested();
            return new ProcessResult(-1, stdout.ToString(), stderr.ToString(), TimedOut: true);
        }
        p.WaitForExit(); // flush async output readers
        return new ProcessResult(p.ExitCode, stdout.ToString(), stderr.ToString(), TimedOut: false);
    }

    private static PresentMonException NotFound() => new(PresentMonErrorKind.ExecutableNotFound,
        $"{PresentMonOptions.PinnedFileName} not found. Run src\\AllyFlow.Metrics\\tools\\fetch-presentmon.ps1 " +
        "or set ALLYFLOW_PRESENTMON to the exe path.");

    private static string FirstLine(string s) =>
        s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
         .FirstOrDefault(l => l.StartsWith("error", StringComparison.OrdinalIgnoreCase)) ?? s.Trim();

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

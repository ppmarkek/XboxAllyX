using System.Diagnostics;
using System.Text;

namespace AllyFlow.Metrics.Frames;

/// <summary>
/// Records the «Intel-PresentMon» ETW provider (driver frame-type reports) into an .etl file with the built-in
/// logman.exe, next to a PresentMon capture. Needs the same rights as PresentMon (administrator or Performance Log Users).
/// One session at a time: a session left by a crashed run is stopped before a new one starts.
/// </summary>
public sealed class FrameTypeTrace
{
    public const string SessionName = "AllyFlow-FrameTypes";
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(15);

    private FrameTypeTrace(string etlPath) => EtlPath = etlPath;

    /// <summary>The file passed to logman; see <see cref="StopAsync"/> for the file actually written.</summary>
    public string EtlPath { get; }

    /// <summary>Starts recording. Trace is null when logman refused (no rights, no logman); Error says why.</summary>
    public static async Task<(FrameTypeTrace? Trace, string? Error)> StartAsync(string etlPath, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(etlPath)!);
        await RunAsync(["stop", SessionName, "-ets"], ct).ConfigureAwait(false); // leftover session; failure is expected
        var r = await RunAsync(
            ["start", SessionName, "-p", FrameTypeEvents.ProviderId.ToString("B").ToUpperInvariant(), "0xffffffffffffffff", "0xff",
             "-o", etlPath, "-ets"], ct).ConfigureAwait(false);
        return r.ExitCode == 0
            ? (new FrameTypeTrace(etlPath), null)
            : (null, $"logman start: {Describe(r.ExitCode)}. {r.Output}".Trim());
    }

    /// <summary>Stops recording. Path is the written file, or null with Error when nothing was written.</summary>
    public async Task<(string? Path, string? Error)> StopAsync()
    {
        // Not cancellable: the session must not outlive the check.
        var r = await RunAsync(["stop", SessionName, "-ets"], CancellationToken.None).ConfigureAwait(false);
        string? written = File.Exists(EtlPath) ? EtlPath : FindVersioned();
        if (written is not null) return (written, null);
        return (null, r.ExitCode == 0 ? "logman не записал файл" : $"logman stop: {Describe(r.ExitCode)}. {r.Output}".Trim());
    }

    /// <summary>logman may append a sequence number to the file name.</summary>
    private string? FindVersioned()
    {
        string? dir = System.IO.Path.GetDirectoryName(EtlPath);
        if (dir is null || !Directory.Exists(dir)) return null;
        string stem = System.IO.Path.GetFileNameWithoutExtension(EtlPath);
        return new DirectoryInfo(dir).GetFiles(stem + "*.etl").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName;
    }

    private sealed record Result(int ExitCode, string Output);

    private static async Task<Result> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        string exe = System.IO.Path.Combine(Environment.SystemDirectory, "logman.exe");
        if (!File.Exists(exe)) return new Result(-1, "logman.exe не найден");
        var console = ConsoleEncoding();
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = console, StandardErrorEncoding = console,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return new Result(-1, "logman не запустился");
            var stdout = p.StandardOutput.ReadToEndAsync(ct);
            var stderr = p.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(CommandTimeout);
            try
            {
                await p.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return new Result(-1, "logman не ответил вовремя");
            }
            string text = (await stdout.ConfigureAwait(false) + " " + await stderr.ConfigureAwait(false)).Trim();
            return new Result(p.ExitCode, OneLine(text));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException)
        {
            return new Result(-1, ex.Message);
        }
    }

    private static string OneLine(string s)
    {
        var line = string.Join(' ', s.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return line.Length > 200 ? line[..200] : line;
    }

    /// <summary>logman writes redirected output in the OEM code page (866 on Russian Windows).</summary>
    private static Encoding ConsoleEncoding()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return Encoding.UTF8;
        }
    }

    /// <summary>logman exits with an HRESULT; the common ones in plain words.</summary>
    internal static string Describe(int exitCode) => unchecked((uint)exitCode) switch
    {
        0x80070005 => "нет прав администратора",
        0x800700B7 => "сессия записи уже существует",
        0x80300106 => "сессия записи не найдена",
        _ => "код 0x" + unchecked((uint)exitCode).ToString("X8", System.Globalization.CultureInfo.InvariantCulture),
    };
}

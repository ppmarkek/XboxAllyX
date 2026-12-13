using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace AllyFlow.App.Services;

/// <summary>
/// Administrator rights. PresentMon (generation check and FPS measurement) needs them, or membership in the
/// «Пользователи журналов производительности» group, to start its ETW session. By default Ally Flow asks Windows for them
/// at start: one UAC prompt for the same account. If the user says no, the app keeps working without them.
/// </summary>
public static class Elevation
{
    /// <summary>Marks an instance started by <see cref="Relaunch"/>. It never asks again, so a prompt cannot loop.</summary>
    public const string RelaunchedArg = "--elevated";
    /// <summary>Start without asking for administrator rights.</summary>
    public const string NoElevateArg = "--no-elevate";
    /// <summary>PID of the instance being replaced; the new one waits until it has exited.</summary>
    public const string AfterPidArg = "--after-pid";
    /// <summary>Game key whose card opens after the start.</summary>
    public const string GameArg = "--game";
    /// <summary>Set to 1 to never ask for administrator rights at start.</summary>
    public const string NoElevateEnvVar = "ALLYFLOW_NO_ELEVATE";

    public enum RelaunchResult { Started, Declined, Failed }

    private const int TokenElevationTypeClass = 18; // TOKEN_INFORMATION_CLASS.TokenElevationType
    private const int TokenElevationTypeLimited = 3;
    private const int ErrorCancelled = 1223;          // the user chose «Нет» in the UAC prompt
    private const int AsfwAny = -1;

    /// <summary>The process runs with an administrator token.</summary>
    public static bool IsElevated { get; } = ReadIsElevated();

    /// <summary>
    /// The user is an administrator whose token UAC filtered, so «Да» in the prompt elevates the same account.
    /// False for standard users: elevating them needs another account, with its own profile and settings.
    /// </summary>
    public static bool CanElevate { get; } = !IsElevated && ReadElevationType() == TokenElevationTypeLimited;

    /// <summary>Russian note about the start-up attempt (declined, failed), for the journal; null otherwise.</summary>
    public static string? StartupNote { get; private set; }

    /// <summary>True when the user said «Нет» to the prompt at start.</summary>
    public static bool DeclinedAtStartup { get; private set; }

    /// <summary>
    /// Asks Windows for administrator rights by starting an elevated copy. True when the copy runs, so this instance must
    /// exit. False when rights are not wanted or not possible, the prompt was declined, or the copy died at once.
    /// </summary>
    public static bool TryElevateAtStartup(StartupOptions options, bool enabledInSettings)
    {
        if (IsElevated || !CanElevate || options.Relaunched || options.NoElevate || !enabledInSettings) return false;
        if (Environment.GetEnvironmentVariable(NoElevateEnvVar) == "1") return false;
        // Dev stubs never touch the driver or PresentMon.
        if (Environment.GetEnvironmentVariable(AppServices.DevServicesEnvVar) == "1") return false;

        var args = new List<string> { RelaunchedArg };
        if (options.GameKey is { } game) { args.Add(GameArg); args.Add(game); }

        var result = Relaunch(args, out Process? copy, out string? error);
        using (copy)
        {
            switch (result)
            {
                case RelaunchResult.Declined:
                    DeclinedAtStartup = true;
                    StartupNote = "Права администратора не получены: в запросе Windows выбрано «Нет». " +
                                  "Проверка генерации и замер FPS недоступны, пока Ally Flow не перезапущен с правами.";
                    return false;
                case RelaunchResult.Failed:
                    StartupNote = "Не удалось запросить права администратора: " + error;
                    return false;
            }
            if (copy is not null && DiedAtStart(copy, out int code))
            {
                StartupNote = $"Копия Ally Flow с правами администратора сразу завершилась (код {code}). Работаем без прав администратора.";
                return false;
            }
            return true;
        }
    }

    /// <summary>Starts an elevated copy that waits for this instance and opens <paramref name="gameKey"/>, then closes this one.</summary>
    public static RelaunchResult RestartElevated(string? gameKey, out string? error)
    {
        var args = new List<string> { RelaunchedArg, AfterPidArg, Environment.ProcessId.ToString(CultureInfo.InvariantCulture) };
        if (!string.IsNullOrEmpty(gameKey)) { args.Add(GameArg); args.Add(gameKey); }
        var result = Relaunch(args, out Process? copy, out error);
        copy?.Dispose();
        if (result == RelaunchResult.Started) App.MainWindow?.Close();
        return result;
    }

    /// <summary>Starts this exe with the «runas» verb: Windows shows the UAC prompt.</summary>
    public static RelaunchResult Relaunch(IReadOnlyList<string> args, out Process? process, out string? error)
    {
        process = null;
        error = null;
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            error = "путь к AllyFlow.App.exe неизвестен.";
            return RelaunchResult.Failed;
        }

        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = AppContext.BaseDirectory,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            AllowSetForegroundWindow(AsfwAny); // the elevated copy may take the foreground after the prompt
            process = Process.Start(psi);
            return RelaunchResult.Started;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return RelaunchResult.Declined;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            error = ex.Message;
            return RelaunchResult.Failed;
        }
    }

    /// <summary>Waits until the elevated copy shows a window (at most 10 s). True if it exited with an error before that.</summary>
    private static bool DiedAtStart(Process copy, out int exitCode)
    {
        exitCode = 0;
        long deadline = Environment.TickCount64 + 10_000;
        try
        {
            while (Environment.TickCount64 < deadline)
            {
                if (copy.WaitForExit(200))
                {
                    exitCode = copy.ExitCode;
                    return exitCode != 0;
                }
                copy.Refresh();
                if (copy.MainWindowHandle != IntPtr.Zero) return false;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // No access to the elevated process: assume it runs.
        }
        return false;
    }

    private static bool ReadIsElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static int ReadElevationType()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return GetTokenInformation(id.Token, TokenElevationTypeClass, out int type, sizeof(int), out _) ? type : 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returnLength);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}

/// <summary>Ally Flow command line. Unknown arguments are ignored.</summary>
public sealed record StartupOptions(bool Relaunched, bool NoElevate, int? AfterPid, string? GameKey)
{
    /// <param name="args">As from <see cref="Environment.GetCommandLineArgs"/>: the first item is the program.</param>
    public static StartupOptions Parse(IReadOnlyList<string> args)
    {
        bool relaunched = false, noElevate = false;
        int? afterPid = null;
        string? game = null;
        for (int i = 1; i < args.Count; i++)
        {
            switch (args[i])
            {
                case Elevation.RelaunchedArg: relaunched = true; break;
                case Elevation.NoElevateArg: noElevate = true; break;
                case Elevation.AfterPidArg when i + 1 < args.Count:
                    if (int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid)) afterPid = pid;
                    break;
                case Elevation.GameArg when i + 1 < args.Count:
                    game = args[++i];
                    break;
            }
        }
        return new StartupOptions(relaunched, noElevate, afterPid, string.IsNullOrWhiteSpace(game) ? null : game);
    }

    /// <summary>After a restart: waits (at most 15 s) for the replaced instance to exit and release the single-instance lock.</summary>
    public void WaitForPreviousInstance()
    {
        if (AfterPid is not { } pid || pid == Environment.ProcessId) return;
        try
        {
            using var previous = Process.GetProcessById(pid);
            previous.WaitForExit(TimeSpan.FromSeconds(15));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // Already gone.
        }
    }
}

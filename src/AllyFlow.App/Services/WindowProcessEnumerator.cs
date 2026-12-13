using System.Diagnostics;
using System.Text;
using AllyFlow.App.Native;
using AllyFlow.Core.Contracts;

namespace AllyFlow.App.Services;

/// <summary>A process that owns a visible top-level window. Read-only: we never open it for writing.</summary>
public sealed record RunningWindowProcess(
    int ProcessId,
    string ProcessName,
    string WindowTitle,
    /// <summary>Exe path when the file itself is readable.</summary>
    string? AccessibleExePath,
    /// <summary>Image path as reported by Windows, even if the folder is ACL-protected (WindowsApps).</summary>
    string? ReportedExePath,
    string? Aumid,
    string? PackageFamilyName)
{
    /// <summary>
    /// AUMID first for packaged (MSIX / Xbox) games: their exe path contains the package version and changes with
    /// every update. Then the exe path; then the reported path; then the process name.
    /// </summary>
    public GameId ToGameId()
    {
        var key = Aumid ?? AccessibleExePath ?? ReportedExePath ?? GameKeys.ProcessPrefix + ProcessName;
        var name = string.IsNullOrWhiteSpace(WindowTitle) ? ProcessName : WindowTitle;
        return new GameId(key, name);
    }

    public string KeyKindText => Texts.KeyKind(ToGameId().Key);
    public string DetailText => $"{ProcessName}.exe · PID {ProcessId} · {KeyKindText}";

    public bool Matches(string gameKey) =>
        string.Equals(gameKey, AccessibleExePath, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(gameKey, ReportedExePath, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(gameKey, Aumid, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(gameKey, GameKeys.ProcessPrefix + ProcessName, StringComparison.OrdinalIgnoreCase);
}

public static class WindowProcessEnumerator
{
    // Shell / overlay processes that own visible windows but are never games.
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "ApplicationFrameHost", "TextInputHost", "SystemSettings", "ShellExperienceHost",
        "StartMenuExperienceHost", "SearchHost", "SearchApp", "LockApp", "Widgets", "GameBar",
        "GameBarFTServer", "XboxGameBarWidgets", "ArmouryCrate", "ArmouryCrateSE", "ArmouryCrate.UserSessionHelper",
        "RadeonSoftware", "AMDRSServ", "AMDRSSrcExt", "msedgewebview2",
    };

    public static IReadOnlyList<RunningWindowProcess> GetVisibleWindowProcesses()
    {
        int own = Environment.ProcessId;
        var found = new Dictionary<int, RunningWindowProcess>();
        var seen = new HashSet<int>();

        // A disappearing or protected process must not throw across the native callback.
        Win32.EnumWindowsProc cb = (hwnd, _) =>
        {
            try { return Visit(hwnd); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
                or UnauthorizedAccessException or InvalidOperationException or ArgumentException
                or System.NotSupportedException or IOException) { return true; }
        };
        bool Visit(IntPtr hwnd)
        {
            if (!Win32.IsWindowVisible(hwnd)) return true;
            if (Win32.GetWindow(hwnd, Win32.GW_OWNER) != IntPtr.Zero) return true;
            if ((Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE).ToInt64() & Win32.WS_EX_TOOLWINDOW) != 0) return true;
            if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;

            int len = Win32.GetWindowTextLength(hwnd);
            if (len <= 0) return true;
            var sb = new StringBuilder(len + 1);
            Win32.GetWindowText(hwnd, sb, sb.Capacity);

            Win32.GetWindowThreadProcessId(hwnd, out uint upid);
            int pid = (int)upid;
            if (pid == own || !seen.Add(pid)) return true;

            var info = Describe(pid, sb.ToString());
            if (info is not null) found[pid] = info;
            return true;
        }
        Win32.EnumWindows(cb, IntPtr.Zero);
        GC.KeepAlive(cb);

        return found.Values.OrderBy(p => p.WindowTitle, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static RunningWindowProcess? FindRunning(string gameKey) =>
        GetVisibleWindowProcesses().FirstOrDefault(p => p.Matches(gameKey));

    private static RunningWindowProcess? Describe(int pid, string title)
    {
        string name;
        try
        {
            using var p = Process.GetProcessById(pid);
            name = p.ProcessName;
        }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }

        if (Excluded.Contains(name)) return null;

        string? path = null, aumid = null, family = null;
        var h = Win32.OpenProcess(Win32.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h != IntPtr.Zero)
        {
            try
            {
                var sb = new StringBuilder(1024);
                uint size = (uint)sb.Capacity;
                if (Win32.QueryFullProcessImageName(h, 0, sb, ref size)) path = sb.ToString();
                aumid = ReadString(h, Win32.GetApplicationUserModelId);
                family = ReadString(h, Win32.GetPackageFamilyName);
            }
            finally { Win32.CloseHandle(h); }
        }

        string? accessible = null;
        try
        {
            if (path is not null && File.Exists(path)) accessible = path;
        }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }

        return new RunningWindowProcess(pid, name, title, accessible, path, aumid, family);
    }

    private delegate int StringQuery(IntPtr h, ref uint length, StringBuilder? buffer);

    private static string? ReadString(IntPtr h, StringQuery query)
    {
        uint len = 0;
        if (query(h, ref len, null) != Win32.ERROR_INSUFFICIENT_BUFFER || len == 0) return null;
        var sb = new StringBuilder((int)len);
        return query(h, ref len, sb) == Win32.ERROR_SUCCESS ? sb.ToString() : null;
    }
}

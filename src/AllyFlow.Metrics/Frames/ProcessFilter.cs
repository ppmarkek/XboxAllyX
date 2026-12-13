namespace AllyFlow.Metrics.Frames;

/// <summary>
/// Separates the game's frames from launchers, overlays and the shell.
/// Selection order: explicit process id, then explicit name, then the non-launcher process with most frames.
/// Within the chosen process, only the swap chain with the most frames is kept (drops overlay swap chains).
/// </summary>
public sealed class ProcessFilter
{
    /// <summary>Executables that present frames but are never the game.</summary>
    public static IReadOnlySet<string> DefaultLauncherNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "steam.exe", "steamwebhelper.exe", "EpicGamesLauncher.exe", "EpicWebHelper.exe",
        "GalaxyClient.exe", "GalaxyClient Helper.exe", "Battle.net.exe",
        "EADesktop.exe", "EABackgroundService.exe", "Origin.exe", "UbisoftConnect.exe", "upc.exe",
        "RockstarService.exe", "XboxPcApp.exe", "XboxApp.exe", "GameBar.exe", "GameBarFTServer.exe",
        "ArmouryCrate.exe", "ArmouryCrateSE.exe", "ArmouryCrate.UserSessionHelper.exe",
        "RadeonSoftware.exe", "AMDRSServ.exe", "AMDRSSrcExt.exe",
        "Playnite.DesktopApp.exe", "Playnite.FullscreenApp.exe", "Discord.exe", "msedgewebview2.exe",
        "dwm.exe", "explorer.exe", "ShellExperienceHost.exe", "StartMenuExperienceHost.exe", "TextInputHost.exe",
        "AllyFlow.exe", "AllyFlow.App.exe", "<unknown>", "<error>",
    };

    public int? ProcessId { get; init; }
    public string? ProcessName { get; init; }
    public IReadOnlySet<string> ExcludedNames { get; init; } = DefaultLauncherNames;
    public bool KeepOnlyMainSwapChain { get; init; } = true;

    public bool IsLauncher(string processName) => ExcludedNames.Contains(processName);

    /// <summary>Returns the frames of the selected game process; empty when nothing matches.</summary>
    public IReadOnlyList<FrameRecord> Apply(IReadOnlyList<FrameRecord> frames)
    {
        IEnumerable<FrameRecord> selected;
        if (ProcessId is { } pid)
            selected = frames.Where(f => f.ProcessId == pid);
        else if (!string.IsNullOrEmpty(ProcessName))
            selected = frames.Where(f => f.ProcessName.Equals(ProcessName, StringComparison.OrdinalIgnoreCase));
        else
        {
            var best = frames.Where(f => !IsLauncher(f.ProcessName))
                .GroupBy(f => f.ProcessId)
                .OrderByDescending(g => g.Count())
                .FirstOrDefault();
            if (best is null) return [];
            selected = best;
        }

        var list = selected.ToList();
        if (!KeepOnlyMainSwapChain || list.Count == 0) return list;

        var chains = list.GroupBy(f => f.SwapChain ?? "").ToList();
        if (chains.Count <= 1) return list;
        var main = chains.OrderByDescending(g => g.Count()).First().Key;
        return list.Where(f => (f.SwapChain ?? "") == main).ToList();
    }
}

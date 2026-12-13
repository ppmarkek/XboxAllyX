using System.Text.Json;
using AllyFlow.Core.Contracts;
using AllyFlow.Core.Storage;

namespace AllyFlow.Core.Profiles;

/// <summary>On-disk shape of profiles.json.</summary>
public sealed class ProfileFile
{
    public int Version { get; set; } = 1;
    public List<GameProfile> Profiles { get; set; } = [];
}

/// <summary>
/// <see cref="IProfileStore"/> backed by a JSON file (default %LOCALAPPDATA%\AllyFlow\profiles.json).
/// One profile per (game key, power source); game keys compare case-insensitively (Windows paths, AUMIDs).
/// Writes are atomic. A corrupt file is moved aside (see <see cref="LastCorruptBackupPath"/>) and the store
/// starts empty. Thread-safe within one process.
/// </summary>
public sealed class JsonProfileStore : IProfileStore
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _time;
    private List<GameProfile>? _cache;

    public JsonProfileStore(string? filePath = null, TimeProvider? timeProvider = null)
    {
        FilePath = filePath ?? DefaultPath;
        _time = timeProvider ?? TimeProvider.System;
    }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AllyFlow", "profiles.json");

    public string FilePath { get; }

    /// <summary>Set when a corrupt file was found and moved aside during load.</summary>
    public string? LastCorruptBackupPath { get; private set; }

    public event EventHandler<string>? CorruptFileRecovered;

    public IReadOnlyList<GameProfile> LoadAll()
    {
        lock (_lock) return EnsureLoaded().ToList();
    }

    public GameProfile? Find(string gameKey, PowerSource power)
    {
        ArgumentNullException.ThrowIfNull(gameKey);
        lock (_lock) return EnsureLoaded().FirstOrDefault(p => Matches(p, gameKey, power));
    }

    public void Save(GameProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(profile.Game);
        lock (_lock)
        {
            var list = EnsureLoaded().ToList();
            int idx = list.FindIndex(p => Matches(p, profile.Game.Key, profile.Power));
            if (idx >= 0) list[idx] = profile; else list.Add(profile);
            Persist(list);
            _cache = list;
        }
    }

    public void Delete(string gameKey, PowerSource power)
    {
        ArgumentNullException.ThrowIfNull(gameKey);
        lock (_lock)
        {
            var list = EnsureLoaded().ToList();
            if (list.RemoveAll(p => Matches(p, gameKey, power)) == 0) return;
            Persist(list);
            _cache = list;
        }
    }

    /// <summary>Drops the in-memory cache; next call re-reads the file.</summary>
    public void Reload()
    {
        lock (_lock) _cache = null;
    }

    private static bool Matches(GameProfile p, string key, PowerSource power) =>
        p.Power == power && string.Equals(p.Game.Key, key, StringComparison.OrdinalIgnoreCase);

    private List<GameProfile> EnsureLoaded() => _cache ??= ReadFile();

    private List<GameProfile> ReadFile()
    {
        if (!File.Exists(FilePath)) return [];
        string? backup = null;
        try
        {
            byte[] bytes = File.ReadAllBytes(FilePath);
            var file = JsonSerializer.Deserialize(bytes, AllyFlowJsonContext.Default.ProfileFile)
                       ?? throw new JsonException("profiles.json is null.");
            return (file.Profiles ?? [])
                .Where(p => p?.Game?.Key is not null)
                .Select(Normalize)
                .ToList();
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            backup = AtomicFile.BackupCorrupt(FilePath, _time.GetUtcNow());
        }
        LastCorruptBackupPath = backup;
        if (backup is not null) CorruptFileRecovered?.Invoke(this, backup);
        return [];
    }

    /// <summary>Fills collections that an older/hand-edited file may omit.</summary>
    private static GameProfile Normalize(GameProfile p) => p with
    {
        Game = p.Game with { DisplayName = p.Game.DisplayName ?? p.Game.Key },
        InGameRecommendations = p.InGameRecommendations ?? [],
        Runs = (p.Runs ?? []).Where(r => r is not null).Select(r => r.Notes is null ? r with { Notes = [] } : r).ToList(),
    };

    private void Persist(List<GameProfile> list)
    {
        var file = new ProfileFile { Profiles = list };
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(file, AllyFlowJsonContext.Default.ProfileFile);
        AtomicFile.WriteAllBytes(FilePath, bytes);
    }
}

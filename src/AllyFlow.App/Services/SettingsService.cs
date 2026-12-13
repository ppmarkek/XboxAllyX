using System.Text.Json;
using System.Text.Json.Serialization;
using AllyFlow.App.Input;
using AllyFlow.Core.Adlx;

namespace AllyFlow.App.Services;

public sealed class AppSettings
{
    public GamepadButtons PanicButtons { get; set; } =
        GamepadButtons.View | GamepadButtons.Menu | GamepadButtons.LB | GamepadButtons.RB;
    public int PanicHoldMs { get; set; } = 1000;

    public bool PanicKeyCtrl { get; set; } = true;
    public bool PanicKeyAlt { get; set; } = true;
    public bool PanicKeyShift { get; set; }
    public bool PanicKeyWin { get; set; }
    /// <summary>One of F5..F12.</summary>
    public string PanicKey { get; set; } = "F12";

    public bool MinimizeDuringMeasurement { get; set; } = true;
    public int MeasurementSeconds { get; set; } = 60;

    // «Интерфейс» section.
    /// <summary>WinUI element sounds (focus clicks). Off by default: the game may be audible behind the panel.</summary>
    public bool UiSounds { get; set; }
    /// <summary>In-app reduce motion, on top of the Windows «Animation effects» setting.</summary>
    public bool ReduceMotion { get; set; }
    /// <summary>Controller hints on the bottom bar.</summary>
    public bool ShowButtonHints { get; set; } = true;

    /// <summary>Ask Windows for administrator rights at start (one UAC prompt). PresentMon needs them for frame capture.</summary>
    public bool RunElevated { get; set; } = true;

    /// <summary>
    /// AFMF 2.1 options as they were before «Настроить AFMF для 25–30 к/с»; the restore button writes them back.
    /// Null when the low-fps tuning was not applied by Ally Flow (or was already restored).
    /// </summary>
    public AfmfTuning? AfmfTuningBeforeLowFps { get; set; }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}

/// <summary>Local JSON settings in %LOCALAPPDATA%\AllyFlow. No network access.</summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly JournalService _journal;

    public SettingsService(string path, JournalService journal)
    {
        _path = path;
        _journal = journal;
        Current = Load();
    }

    public AppSettings Current { get; private set; }
    public event Action<AppSettings>? Changed;

    /// <summary>
    /// <see cref="AppSettings.RunElevated"/> read straight from the file, for start-up before the journal exists.
    /// Missing or unreadable file: true (the default).
    /// </summary>
    public static bool PeekRunElevated(string path)
    {
        try
        {
            if (!File.Exists(path)) return true;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return !(doc.RootElement.ValueKind == JsonValueKind.Object
                     && doc.RootElement.TryGetProperty(nameof(AppSettings.RunElevated), out var v)
                     && v.ValueKind == JsonValueKind.False);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public void Save(AppSettings s)
    {
        Current = s.Clone();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _journal.Error("Не удалось сохранить настройки: " + ex.Message);
        }
        Changed?.Invoke(Current);
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Json) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _journal.Warn("Настройки повреждены или недоступны, используются значения по умолчанию: " + ex.Message);
        }
        return new AppSettings();
    }
}

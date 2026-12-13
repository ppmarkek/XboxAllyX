using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;

namespace AllyFlow.App.Services;

public sealed record JournalEntry(DateTimeOffset At, string Level, string Message)
{
    public string TimeText => At.ToLocalTime().ToString("dd.MM HH:mm:ss");
    public string LevelText => Level switch
    {
        "warn" => "Внимание",
        "error" => "Ошибка",
        _ => "Инфо",
    };

    /// <summary>Segoe Fluent glyph per level: info circle, warning triangle, error badge — shape differs, not only color.</summary>
    public string LevelGlyph => Level switch
    {
        "warn" => "\uE7BA",
        "error" => "\uEA39",
        _ => "\uE946",
    };
}

/// <summary>User-facing journal of app actions. Kept in memory and appended to a local text file.</summary>
public sealed class JournalService
{
    private const int MaxEntries = 500;
    private readonly DispatcherQueue _ui;
    private readonly string _filePath;
    private readonly object _fileLock = new();

    public JournalService(DispatcherQueue ui, string filePath)
    {
        _ui = ui;
        _filePath = filePath;
    }

    public ObservableCollection<JournalEntry> Entries { get; } = new();
    public string FilePath => _filePath;

    public void Info(string message) => Add("info", message);
    public void Warn(string message) => Add("warn", message);
    public void Error(string message) => Add("error", message);

    private void Add(string level, string message)
    {
        var entry = new JournalEntry(DateTimeOffset.Now, level, message);
        AppendToFile(entry);
        if (_ui.HasThreadAccess) Insert(entry);
        else _ui.TryEnqueue(() => Insert(entry));
    }

    private void Insert(JournalEntry entry)
    {
        Entries.Insert(0, entry);
        while (Entries.Count > MaxEntries) Entries.RemoveAt(Entries.Count - 1);
    }

    private void AppendToFile(JournalEntry e)
    {
        try
        {
            lock (_fileLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
                File.AppendAllText(_filePath, $"{e.At:O}\t{e.Level}\t{e.Message}{Environment.NewLine}");
            }
        }
        catch (IOException) { /* journal file is best effort */ }
        catch (UnauthorizedAccessException) { }
    }
}

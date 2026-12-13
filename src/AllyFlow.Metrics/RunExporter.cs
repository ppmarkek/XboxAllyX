using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AllyFlow.Core.Contracts;
using AllyFlow.Metrics.Frames;

namespace AllyFlow.Metrics;

/// <summary>JSON file layout of one exported run.</summary>
public sealed record RunDocument(
    int SchemaVersion,
    RunSummary Summary,
    PresentMonCsvFormat CsvFormat,
    bool SensorsPolled,
    int SourceFrameCount,
    int GeneratedFrameCount,
    int DisplayedFrameCount,
    IReadOnlyList<string> Notes,
    IReadOnlyList<FrameRecord> Frames);

public sealed record ExportedRun(string JsonPath, string SummaryCsvPath, string FramesCsvPath);

/// <summary>
/// Writes runs locally: <c>{stamp}_{process}_{pid}_{mode}.json</c> (summary + raw frames),
/// <c>.summary.csv</c> (one row, each metric with its source) and <c>.frames.csv</c> (raw frame times).
/// Default folder: %LOCALAPPDATA%\AllyFlow\runs.
/// </summary>
public sealed class RunExporter(string? directory = null)
{
    public const int SchemaVersion = 1;

    public static string DefaultDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AllyFlow", "runs");

    public string Directory { get; } = directory ?? DefaultDirectory;

    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private static readonly string[] MetricNames =
    [
        nameof(RunSummary.SourceFps), nameof(RunSummary.FrameTimeMedianMs), nameof(RunSummary.FrameTimeP99Ms),
        nameof(RunSummary.DisplayedFps), nameof(RunSummary.GpuUsagePercent), nameof(RunSummary.GpuTemperatureC),
        nameof(RunSummary.ChipPowerW), nameof(RunSummary.SystemPowerW),
    ];

    public ExportedRun Export(RunResult run)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var s = run.Summary;
        var baseName = $"{s.StartedAt:yyyyMMdd-HHmmss}_{SafeName(s.ProcessName)}_{s.ProcessId}_{s.Mode}";
        var basePath = Path.Combine(Directory, baseName);
        for (int i = 2; File.Exists(basePath + ".json"); i++) basePath = Path.Combine(Directory, $"{baseName}-{i}");

        var json = basePath + ".json";
        var sumCsv = basePath + ".summary.csv";
        var framesCsv = basePath + ".frames.csv";

        var doc = new RunDocument(SchemaVersion, s, run.CsvFormat, run.SensorsPolled, run.Stats.SourceFrameCount,
            run.Stats.GeneratedFrameCount, run.Stats.DisplayedFrameCount, run.Notes, run.Frames);
        File.WriteAllText(json, JsonSerializer.Serialize(doc, JsonOptions), Encoding.UTF8);
        File.WriteAllText(sumCsv, SummaryCsv(s), Encoding.UTF8);
        WriteFramesCsv(framesCsv, run.Frames);
        return new ExportedRun(json, sumCsv, framesCsv);
    }

    public static RunDocument LoadJson(string path) =>
        JsonSerializer.Deserialize<RunDocument>(File.ReadAllText(path), JsonOptions)
        ?? throw new InvalidDataException($"Empty run document: {path}");

    public static string SummaryCsv(RunSummary s)
    {
        var header = new List<string> { "ProcessName", "ProcessId", "StartedAt", "DurationSeconds", "Power", "Mode" };
        var row = new List<string>
        {
            s.ProcessName, s.ProcessId.ToString(CultureInfo.InvariantCulture), s.StartedAt.ToString("O", CultureInfo.InvariantCulture),
            s.Duration.TotalSeconds.ToString("R", CultureInfo.InvariantCulture), s.Power.ToString(), s.Mode.ToString(),
        };
        var values = Metrics(s);
        for (int i = 0; i < MetricNames.Length; i++)
        {
            header.Add(MetricNames[i]);
            header.Add(MetricNames[i] + "Source");
            row.Add(Num(values[i].Value));
            row.Add(values[i].Source.ToString());
        }
        return string.Join(',', header.Select(Escape)) + "\r\n" + string.Join(',', row.Select(Escape)) + "\r\n";
    }

    public static void WriteFramesCsv(string path, IReadOnlyList<FrameRecord> frames)
    {
        using var w = new StreamWriter(path, false, Encoding.UTF8);
        w.Write("Index,ProcessName,ProcessId,SwapChain,TimeSeconds,FrameTimeMs,DisplayMs,Displayed,FrameType,PresentMode\r\n");
        for (int i = 0; i < frames.Count; i++)
        {
            var f = frames[i];
            w.Write(string.Join(',',
                i.ToString(CultureInfo.InvariantCulture), Escape(f.ProcessName), f.ProcessId.ToString(CultureInfo.InvariantCulture),
                Escape(f.SwapChain ?? ""), Num(f.TimeSeconds), Num(f.FrameTimeMs), Num(f.DisplayMs),
                f.Displayed switch { true => "1", false => "0", null => "" }, Escape(f.FrameType ?? ""), Escape(f.PresentMode ?? "")));
            w.Write("\r\n");
        }
    }

    /// <summary>Reads a file written by <see cref="WriteFramesCsv"/>. Empty cells become null.</summary>
    public static IReadOnlyList<FrameRecord> ReadFramesCsv(string path)
    {
        var result = new List<FrameRecord>();
        foreach (var line in File.ReadLines(path).Skip(1))
        {
            if (line.Length == 0) continue;
            var f = PresentMonCsvParser.SplitLine(line);
            result.Add(new FrameRecord(f[1], int.Parse(f[2], CultureInfo.InvariantCulture), NullIfEmpty(f[3]),
                ParseNum(f[4]), ParseNum(f[5]), ParseNum(f[6]),
                f[7] switch { "1" => true, "0" => false, _ => null }, NullIfEmpty(f[8]))
            {
                PresentMode = f.Count > 9 ? NullIfEmpty(f[9]) : null, // files from before 0.1.0-beta.8 lack the column
            });
        }
        return result;
    }

    private static MetricValue<double>[] Metrics(RunSummary s) =>
    [
        s.SourceFps, s.FrameTimeMedianMs, s.FrameTimeP99Ms, s.DisplayedFps,
        s.GpuUsagePercent, s.GpuTemperatureC, s.ChipPowerW, s.SystemPowerW,
    ];

    private static string Num(double? v) => v?.ToString("R", CultureInfo.InvariantCulture) ?? "";
    private static double? ParseNum(string s) => s.Length == 0 ? null : double.Parse(s, CultureInfo.InvariantCulture);
    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    private static string Escape(string s) =>
        s.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    private static string SafeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "unknown";
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var c in Path.GetFileNameWithoutExtension(name)) sb.Append(invalid.Contains(c) || c == ' ' ? '_' : c);
        return sb.Length == 0 ? "unknown" : sb.ToString();
    }
}

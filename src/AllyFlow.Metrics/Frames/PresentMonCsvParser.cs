using System.Globalization;

namespace AllyFlow.Metrics.Frames;

/// <summary>
/// Reads PresentMon CSV output. Tolerates the 1.x, 2.0–2.3 and 2.4+ column sets
/// (header names checked against PresentMon v2.6.1 PresentMon/CsvOutput.cpp).
/// Missing optional columns produce null values, never zeros.
/// </summary>
public static class PresentMonCsvParser
{
    // Ordered by preference. Matching is case-insensitive, so "msBetweenPresents" (1.x) matches too.
    private static readonly string[] FrameTimeColumns = ["MsBetweenPresents", "FrameTime", "MsBetweenAppStart"];
    private static readonly string[] DisplayColumns = ["MsBetweenDisplayChange", "DisplayedTime"];
    private static readonly (string Name, double ToSeconds)[] TimeColumns =
    [
        ("TimeInSeconds", 1.0),
        ("CPUStartTimeInSeconds", 1.0),
        ("TimeInMs", 0.001),
        ("CPUStartTimeInMs", 0.001),
    ];

    public static FrameCapture Parse(string csvText) => Parse(new StringReader(csvText));

    public static FrameCapture ParseFile(string path)
    {
        using var reader = new StreamReader(path, detectEncodingFromByteOrderMarks: true);
        return Parse(reader);
    }

    public static FrameCapture Parse(TextReader reader)
    {
        string? headerLine;
        do { headerLine = reader.ReadLine(); } while (headerLine is not null && headerLine.Trim().Length == 0);
        if (headerLine is null) return FrameCapture.Empty;

        var header = SplitLine(headerLine.TrimStart('\uFEFF'));
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < header.Count; i++) index.TryAdd(header[i].Trim(), i);

        int app = Find(index, "Application");
        int pid = Find(index, "ProcessID");
        if (app < 0 && pid < 0) throw new FormatException("Not a PresentMon CSV: no Application/ProcessID column.");
        int swap = Find(index, "SwapChainAddress");
        int frameTime = FindFirst(index, FrameTimeColumns);
        int display = FindFirst(index, DisplayColumns);
        int dropped = Find(index, "Dropped");
        int frameType = Find(index, "FrameType");
        int presentMode = Find(index, "PresentMode");
        int time = -1;
        double timeScale = 1;
        foreach (var (name, scale) in TimeColumns)
        {
            time = Find(index, name);
            if (time >= 0) { timeScale = scale; break; }
        }

        var format = DetectFormat(header, index);
        var frames = new List<FrameRecord>();
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Trim().Length == 0) continue;
            var f = SplitLine(line);
            if (f.Count < header.Count) continue; // truncated last line or a non-CSV message

            int? processId = pid >= 0 && int.TryParse(f[pid], NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : null;
            if (processId is null) continue;

            double? ft = Num(f, frameTime);
            double? disp = Num(f, display);
            if (disp is <= 0) disp = null; // 1.x writes 0 for dropped frames, 2.x writes NA
            bool? displayed = dropped >= 0
                ? Num(f, dropped) is { } d ? d == 0 : null
                : display >= 0 ? disp is not null : null;
            if (displayed == false) disp = null;

            frames.Add(new FrameRecord(
                ProcessName: app >= 0 ? f[app].Trim() : "",
                ProcessId: processId.Value,
                SwapChain: swap >= 0 ? f[swap].Trim() : null,
                TimeSeconds: Num(f, time) * timeScale,
                FrameTimeMs: ft,
                DisplayMs: disp,
                Displayed: displayed,
                FrameType: frameType >= 0 ? f[frameType].Trim() : null)
            {
                PresentMode = presentMode >= 0 && f[presentMode].Trim() is { Length: > 0 } pm ? pm : null,
            });
        }

        return new FrameCapture(format, display >= 0 || dropped >= 0, frameType >= 0, frames);
    }

    private static PresentMonCsvFormat DetectFormat(List<string> header, Dictionary<string, int> index)
    {
        if (index.ContainsKey("Dropped") || header.Contains("msBetweenPresents", StringComparer.Ordinal))
            return PresentMonCsvFormat.V1;
        if (index.ContainsKey("FrameTime")) return PresentMonCsvFormat.V2;
        if (index.ContainsKey("MsBetweenPresents")) return PresentMonCsvFormat.V3;
        return PresentMonCsvFormat.Unknown;
    }

    private static int Find(Dictionary<string, int> index, string name) => index.TryGetValue(name, out var i) ? i : -1;

    private static int FindFirst(Dictionary<string, int> index, string[] names)
    {
        foreach (var n in names) if (index.TryGetValue(n, out var i)) return i;
        return -1;
    }

    private static double? Num(List<string> f, int i)
    {
        if (i < 0 || i >= f.Count) return null;
        var s = f[i].Trim();
        if (s.Length == 0 || s.Equals("NA", StringComparison.OrdinalIgnoreCase)) return null;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
    }

    /// <summary>Splits a CSV line. PresentMon does not quote, but quoted fields are handled anyway.</summary>
    internal static List<string> SplitLine(string line)
    {
        var result = new List<string>();
        var sb = new System.Text.StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else quoted = false;
                }
                else sb.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { result.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        result.Add(sb.ToString());
        return result;
    }
}

using AllyFlow.Core.Contracts;

namespace AllyFlow.Core.Tests;

internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AllyFlowTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }
    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch { /* best effort */ }
    }
}

internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

internal static class Profiles
{
    public static GameProfile Make(string key = @"C:\Games\Hades\Hades.exe", GenerationMode mode = GenerationMode.Afmf,
        PowerSource power = PowerSource.AC, string? driver = "32.0.21001.9024", DateTimeOffset? manual = null) =>
        new(new GameId(key, System.IO.Path.GetFileNameWithoutExtension(key)), power, mode, [], driver, [], null, manual);
}

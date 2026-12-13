using AllyFlow.Core.Contracts;
using AllyFlow.Core.Profiles;

namespace AllyFlow.Core.Tests;

public sealed class ProfileStoreTests : IDisposable
{
    private readonly TempDir _dir = new();
    private string FilePath => _dir.File("profiles.json");
    public void Dispose() => _dir.Dispose();

    private static GameProfile FullProfile()
    {
        var run = new RunSummary("Hades.exe", 1234, new DateTimeOffset(2025, 10, 1, 10, 0, 0, TimeSpan.FromHours(3)),
            TimeSpan.FromSeconds(60), PowerSource.Battery, GenerationMode.Afmf,
            new MetricValue<double>(58.4, MetricSource.PresentMon),
            new MetricValue<double>(17.1, MetricSource.PresentMon),
            new MetricValue<double>(24.9, MetricSource.PresentMon),
            MetricValue<double>.Missing,
            new MetricValue<double>(91, MetricSource.Adlx),
            MetricValue<double>.Missing,
            new MetricValue<double>(17.5, MetricSource.Adlx),
            new MetricValue<double>(21.0, MetricSource.Windows),
            ["Нет столбцов отображения: отображаемый FPS не измерен."]);
        return new GameProfile(
            new GameId(@"C:\Games\Hades\Hades.exe", "Hades — тест"),
            PowerSource.Battery,
            GenerationMode.Afmf,
            ["VSync: off", "Motion blur: off"],
            "32.0.21001.9024",
            [run],
            new QualityRating(1, 2, "чисто", new DateTimeOffset(2025, 10, 1, 11, 0, 0, TimeSpan.Zero)),
            new DateTimeOffset(2025, 10, 1, 11, 5, 0, TimeSpan.Zero));
    }

    private static void AssertSame(GameProfile expected, GameProfile actual)
    {
        Assert.Equal(expected.Game, actual.Game);
        Assert.Equal(expected.Power, actual.Power);
        Assert.Equal(expected.Mode, actual.Mode);
        Assert.Equal(expected.InGameRecommendations, actual.InGameRecommendations);
        Assert.Equal(expected.DriverVersionAtTest, actual.DriverVersionAtTest);
        // Records compare lists by reference, so compare Notes separately.
        Assert.Equal(expected.Runs.Select(r => r with { Notes = [] }), actual.Runs.Select(r => r with { Notes = [] }));
        Assert.Equal(expected.Runs.Select(r => r.Notes), actual.Runs.Select(r => r.Notes));
        Assert.Equal(expected.Rating, actual.Rating);
        Assert.Equal(expected.AfmfManuallyConfirmedAt, actual.AfmfManuallyConfirmedAt);
    }

    [Fact]
    public void Round_trip_through_a_new_instance()
    {
        var p = FullProfile();
        new JsonProfileStore(FilePath).Save(p);

        var store2 = new JsonProfileStore(FilePath);
        var loaded = Assert.Single(store2.LoadAll());
        AssertSame(p, loaded);
        Assert.NotNull(store2.Find(@"c:\games\hades\HADES.EXE", PowerSource.Battery)); // case-insensitive key
        Assert.Null(store2.Find(p.Game.Key, PowerSource.AC));

        string json = File.ReadAllText(FilePath);
        Assert.Contains("\"Afmf\"", json);        // enums as strings
        Assert.Contains("\"PresentMon\"", json);
    }

    [Fact]
    public void Runs_without_notes_from_older_files_load_with_empty_notes()
    {
        new JsonProfileStore(FilePath).Save(FullProfile());
        var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;
        root["profiles"]![0]!["runs"]![0]!.AsObject().Remove("notes");
        File.WriteAllText(FilePath, root.ToJsonString());

        var run = Assert.Single(Assert.Single(new JsonProfileStore(FilePath).LoadAll()).Runs);
        Assert.NotNull(run.Notes);
        Assert.Empty(run.Notes);
    }

    [Fact]
    public void Save_replaces_same_game_and_power_and_keeps_others()
    {
        var store = new JsonProfileStore(FilePath);
        var p = FullProfile();
        store.Save(p);
        store.Save(p with { Power = PowerSource.AC, Mode = GenerationMode.None });
        store.Save(p with { Mode = GenerationMode.InGame });

        var all = new JsonProfileStore(FilePath).LoadAll();
        Assert.Equal(2, all.Count);
        Assert.Equal(GenerationMode.InGame, all.Single(x => x.Power == PowerSource.Battery).Mode);
        Assert.Equal(GenerationMode.None, all.Single(x => x.Power == PowerSource.AC).Mode);
    }

    [Fact]
    public void Delete_removes_only_matching_profile()
    {
        var store = new JsonProfileStore(FilePath);
        var p = FullProfile();
        store.Save(p);
        store.Save(p with { Power = PowerSource.AC });
        store.Delete(p.Game.Key, PowerSource.Battery);

        var all = new JsonProfileStore(FilePath).LoadAll();
        Assert.Equal(PowerSource.AC, Assert.Single(all).Power);
    }

    [Fact]
    public void Corrupt_file_is_backed_up_and_store_starts_empty()
    {
        File.WriteAllText(FilePath, "{\"version\":1,\"profiles\":[{\"game\":");
        var store = new JsonProfileStore(FilePath);
        string? evt = null;
        store.CorruptFileRecovered += (_, path) => evt = path;

        Assert.Empty(store.LoadAll());
        Assert.NotNull(store.LastCorruptBackupPath);
        Assert.Equal(store.LastCorruptBackupPath, evt);
        Assert.True(File.Exists(store.LastCorruptBackupPath));
        Assert.Equal("{\"version\":1,\"profiles\":[{\"game\":", File.ReadAllText(store.LastCorruptBackupPath!));
        Assert.False(File.Exists(FilePath));

        store.Save(FullProfile()); // store keeps working
        Assert.Single(new JsonProfileStore(FilePath).LoadAll());
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[1,2,3]")]
    [InlineData("\u0000\u0001garbage")]
    public void Various_garbage_is_tolerated(string content)
    {
        File.WriteAllText(FilePath, content);
        Assert.Empty(new JsonProfileStore(FilePath).LoadAll());
    }

    [Fact]
    public void Missing_file_and_directory_are_fine()
    {
        string path = Path.Combine(_dir.Path, "nested", "dir", "profiles.json");
        var store = new JsonProfileStore(path);
        Assert.Empty(store.LoadAll());
        store.Save(FullProfile());
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Atomic_write_leaves_no_temp_files()
    {
        var store = new JsonProfileStore(FilePath);
        for (int i = 0; i < 5; i++) store.Save(FullProfile() with { DriverVersionAtTest = i.ToString() });
        Assert.Equal(["profiles.json"], Directory.GetFiles(_dir.Path).Select(f => Path.GetFileName(f)!).ToArray());
    }

    [Fact]
    public void Default_path_is_under_local_app_data()
    {
        Assert.EndsWith(Path.Combine("AllyFlow", "profiles.json"), JsonProfileStore.DefaultPath);
        Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), JsonProfileStore.DefaultPath);
    }
}

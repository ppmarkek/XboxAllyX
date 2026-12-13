using AllyFlow.Core.Contracts;

namespace AllyFlow.App.DevServices;

/// <summary>Profiles kept in memory only; lost on exit. Replace with JsonProfileStore.</summary>
public sealed class InMemoryProfileStore : IProfileStore
{
    private readonly object _gate = new();
    private readonly Dictionary<(string, PowerSource), GameProfile> _items = new();

    private static (string, PowerSource) K(string key, PowerSource p) => (key.ToUpperInvariant(), p);

    public IReadOnlyList<GameProfile> LoadAll()
    {
        lock (_gate) return _items.Values.ToList();
    }

    public GameProfile? Find(string gameKey, PowerSource power)
    {
        lock (_gate) return _items.GetValueOrDefault(K(gameKey, power));
    }

    public void Save(GameProfile profile)
    {
        lock (_gate) _items[K(profile.Game.Key, profile.Power)] = profile;
    }

    public void Delete(string gameKey, PowerSource power)
    {
        lock (_gate) _items.Remove(K(gameKey, power));
    }
}

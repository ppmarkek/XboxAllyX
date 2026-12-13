namespace AllyFlow.Core.Sessions;

public enum AfmfChangeOrigin
{
    /// <summary>Ally Flow wrote the value (switch, session apply or restore, panic combo).</summary>
    App,
    /// <summary>The value changed without Ally Flow: AMD Software, Armoury Crate SE or another tool.</summary>
    External,
}

/// <param name="At">When the app made the change, or when it first noticed an external one.</param>
/// <param name="Trigger">What the app did, for the UI. Null for external changes.</param>
public sealed record AfmfChange(bool Enabled, DateTimeOffset At, AfmfChangeOrigin Origin, string? Trigger);

/// <summary>
/// Remembers the last AFMF value read from the driver and says who changed it. The app reports a reading taken right after
/// its own action with <see cref="NoteAppAction"/>; any other difference seen by <see cref="Observe"/> is external.
/// Not thread-safe: use it from one thread (the UI thread).
/// </summary>
public sealed class AfmfChangeTracker
{
    /// <summary>Last value read from the driver, or null before the first successful reading.</summary>
    public bool? Known { get; private set; }

    public AfmfChange? LastChange { get; private set; }

    /// <summary>
    /// A regular reading (status polling). Returns the change when the value differs from the last known one.
    /// The first reading is only a baseline. Unreadable values (null) keep the last known one.
    /// </summary>
    public AfmfChange? Observe(bool? enabled, DateTimeOffset at)
    {
        if (enabled is not { } value) return null;
        bool? known = Known;
        Known = value;
        if (known is null || known == value) return null;
        return LastChange = new AfmfChange(value, at, AfmfChangeOrigin.External, null);
    }

    /// <summary>
    /// A reading taken right after an app action that may have written AFMF. A difference is credited to the app.
    /// </summary>
    /// <param name="before">Value the action read before writing, if it has one; otherwise the last known value is used.</param>
    public AfmfChange? NoteAppAction(bool? enabled, DateTimeOffset at, string trigger, bool? before = null)
    {
        if (enabled is not { } value) return null;
        bool? known = before ?? Known;
        Known = value;
        if (known is null || known == value) return null;
        return LastChange = new AfmfChange(value, at, AfmfChangeOrigin.App, trigger);
    }
}

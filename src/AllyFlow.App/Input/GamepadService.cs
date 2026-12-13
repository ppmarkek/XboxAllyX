using System.Diagnostics;
using AllyFlow.App.Native;
using Microsoft.UI.Dispatching;

namespace AllyFlow.App.Input;

public enum GamepadAction { Up, Down, Left, Right, Accept, Back, PrevTab, NextTab, X, Y }

public enum GamepadPollMode
{
    /// <summary>No polling at all (window in background and no active session).</summary>
    Stopped,
    /// <summary>Window in foreground: UI navigation + panic combo, ~60 Hz.</summary>
    Foreground,
    /// <summary>Window minimized / in background during a session: panic combo only, 10 Hz, no UI work.</summary>
    ComboOnly,
}

/// <summary>Polls XInput on a thread-pool timer and raises navigation actions on the UI thread.</summary>
public sealed class GamepadService : IDisposable
{
    private const int ForegroundIntervalMs = 16;
    private const int BackgroundIntervalMs = 100;
    private const int RescanIntervalMs = 2000;
    private const int RepeatDelayMs = 400;
    private const int RepeatIntervalMs = 130;
    private const short StickThreshold = 18000;
    private const byte TriggerThreshold = 128;

    private readonly DispatcherQueue _ui;
    private readonly Timer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly long[] _nextRepeat = new long[4];
    private int _ticking;
    private readonly bool[] _connected = new bool[4];
    private volatile bool _hasController;
    public event Action<bool>? ConnectionChanged;
    private long _nextScanAt;
    private GamepadButtons _prev;
    private bool _prevUp, _prevDown, _prevLeft, _prevRight;
    private long _comboSince = -1;
    private bool _comboFired;
    private volatile GamepadPollMode _mode = GamepadPollMode.Stopped;

    public GamepadService(DispatcherQueue ui)
    {
        _ui = ui;
        _timer = new Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public event Action<GamepadAction>? ActionRaised;
    public event Action? PanicComboTriggered;

    public GamepadButtons PanicCombo { get; set; }
    public int PanicHoldMs { get; set; } = 1000;
    public GamepadPollMode Mode => _mode;
    public bool IsConnected => _hasController;

    public void SetMode(GamepadPollMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        // Avoid edge events from buttons held while switching (e.g. the game used A).
        _prev = GamepadButtons.None;
        _prevUp = _prevDown = _prevLeft = _prevRight = false;
        _comboSince = -1;
        _comboFired = false;
        _nextScanAt = 0;
        int interval = mode switch
        {
            GamepadPollMode.Foreground => ForegroundIntervalMs,
            GamepadPollMode.ComboOnly => BackgroundIntervalMs,
            _ => Timeout.Infinite,
        };
        _timer.Change(interval == Timeout.Infinite ? Timeout.Infinite : 0, interval);
    }

    private void Tick()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            var mode = _mode;
            if (mode == GamepadPollMode.Stopped) return;
            long now = _clock.ElapsedMilliseconds;
            bool scan = now >= _nextScanAt;
            if (scan) _nextScanAt = now + RescanIntervalMs;
            GamepadButtons buttons = 0;
            bool any = false, panicHeld = false;
            for (int i = 0; i < _connected.Length; ++i)
            {
                if (!scan && !_connected[i]) continue;
                _connected[i] = XInput.XInputGetState((uint)i, out var state) == XInput.ERROR_SUCCESS;
                if (!_connected[i]) continue;
                any = true;
                var pad = state.Gamepad;
                var keys = (GamepadButtons)pad.wButtons;
                if (pad.bLeftTrigger > TriggerThreshold) keys |= GamepadButtons.LT;
                if (pad.bRightTrigger > TriggerThreshold) keys |= GamepadButtons.RT;
                // Emergency combinations must be held on one physical controller.
                panicHeld |= PanicCombo != 0 && (keys & PanicCombo) == PanicCombo;
                if (pad.sThumbLY > StickThreshold) keys |= GamepadButtons.DPadUp;
                if (pad.sThumbLY < -StickThreshold) keys |= GamepadButtons.DPadDown;
                if (pad.sThumbLX < -StickThreshold) keys |= GamepadButtons.DPadLeft;
                if (pad.sThumbLX > StickThreshold) keys |= GamepadButtons.DPadRight;
                buttons |= keys;
            }
            if (_hasController != any)
            {
                _hasController = any;
                _ui.TryEnqueue(() => ConnectionChanged?.Invoke(any));
            }
            CheckPanicCombo(panicHeld ? PanicCombo : GamepadButtons.None, now);

            if (mode == GamepadPollMode.Foreground && !IsHoldingCombo(buttons))
                Navigate(buttons, now);

            _prev = buttons;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ObjectDisposedException)
        {
            _mode = GamepadPollMode.Stopped;
            try { _timer.Change(Timeout.Infinite, Timeout.Infinite); }
            catch (ObjectDisposedException) { /* closed while polling */ }
        }
        finally
        {
            Volatile.Write(ref _ticking, 0);
        }
    }

    /// <summary>While 2+ combo buttons are held, suppress navigation so LB/RB/View don't switch tabs mid-combo.</summary>
    private bool IsHoldingCombo(GamepadButtons buttons)
    {
        var combo = PanicCombo;
        return GamepadButtonNames.Count(combo) >= 2 && GamepadButtonNames.Count(buttons & combo) >= 2;
    }

    private void CheckPanicCombo(GamepadButtons buttons, long now)
    {
        var combo = PanicCombo;
        if (combo == GamepadButtons.None || (buttons & combo) != combo)
        {
            _comboSince = -1;
            _comboFired = false;
            return;
        }
        if (_comboSince < 0) _comboSince = now;
        if (!_comboFired && now - _comboSince >= PanicHoldMs)
        {
            _comboFired = true;
            _ui.TryEnqueue(() => PanicComboTriggered?.Invoke());
        }
    }

    private void Navigate(GamepadButtons b, long now)
    {
        bool up = b.HasFlag(GamepadButtons.DPadUp);
        bool down = b.HasFlag(GamepadButtons.DPadDown);
        bool left = b.HasFlag(GamepadButtons.DPadLeft);
        bool right = b.HasFlag(GamepadButtons.DPadRight);

        Direction(0, up, ref _prevUp, GamepadAction.Up, now);
        Direction(1, down, ref _prevDown, GamepadAction.Down, now);
        Direction(2, left, ref _prevLeft, GamepadAction.Left, now);
        Direction(3, right, ref _prevRight, GamepadAction.Right, now);

        var pressed = b & ~_prev;
        if (pressed.HasFlag(GamepadButtons.A)) Raise(GamepadAction.Accept);
        if (pressed.HasFlag(GamepadButtons.B)) Raise(GamepadAction.Back);
        if (pressed.HasFlag(GamepadButtons.X)) Raise(GamepadAction.X);
        if (pressed.HasFlag(GamepadButtons.Y)) Raise(GamepadAction.Y);
        if (pressed.HasFlag(GamepadButtons.LB)) Raise(GamepadAction.PrevTab);
        if (pressed.HasFlag(GamepadButtons.RB)) Raise(GamepadAction.NextTab);
    }

    private void Direction(int i, bool held, ref bool prevHeld, GamepadAction action, long now)
    {
        if (held && !prevHeld)
        {
            Raise(action);
            _nextRepeat[i] = now + RepeatDelayMs;
        }
        else if (held && now >= _nextRepeat[i])
        {
            Raise(action);
            _nextRepeat[i] = now + RepeatIntervalMs;
        }
        prevHeld = held;
    }

    private void Raise(GamepadAction a) => _ui.TryEnqueue(() =>
    {
        if (_mode == GamepadPollMode.Foreground) ActionRaised?.Invoke(a);
    });

    public void Dispose()
    {
        _mode = GamepadPollMode.Stopped;
        _timer.Dispose();
    }
}

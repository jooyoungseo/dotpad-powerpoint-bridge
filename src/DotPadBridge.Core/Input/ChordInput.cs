namespace DotPadBridge.Core.Input;

/// <summary>
/// State-based chord recognizer for individual key-down/key-up events.
/// A chord is every key pressed between the first key-down and the moment all keys are
/// released. Nothing fires while any key is held, so a key that is part of a chord never
/// runs its single-key action first. Key-ups without a matching key-down are ignored;
/// a chord held longer than <see cref="StuckTimeoutMs"/> is discarded (lost key-up).
/// Not thread-safe: <see cref="KeyInputArbiter"/> serializes access.
/// </summary>
public sealed class ChordRecognizer
{
    private DotPadKeys _down;
    private DotPadKeys _union;
    private long _startedAt;

    public long StuckTimeoutMs { get; init; } = 10_000;

    public DotPadKeys Held => _down;

    public void KeyDown(DotPadKeys key, long nowMs)
    {
        DiscardIfStuck(nowMs);
        if (_down == DotPadKeys.None)
        {
            _union = DotPadKeys.None;
            _startedAt = nowMs;
        }

        _down |= key;
        _union |= key;
    }

    /// <summary>Returns the completed chord when the last held key is released.</summary>
    public DotPadKeys? KeyUp(DotPadKeys key, long nowMs)
    {
        if (DiscardIfStuck(nowMs) || (_down & key) == 0)
        {
            return null;
        }

        _down &= ~key;
        if (_down != DotPadKeys.None)
        {
            return null;
        }

        DotPadKeys chord = _union;
        _union = DotPadKeys.None;
        return chord == DotPadKeys.None ? null : chord;
    }

    public void Reset()
    {
        _down = DotPadKeys.None;
        _union = DotPadKeys.None;
    }

    private bool DiscardIfStuck(long nowMs)
    {
        if (_down != DotPadKeys.None && nowMs - _startedAt > StuckTimeoutMs)
        {
            Reset();
            return true;
        }

        return false;
    }
}

public enum KeySource
{
    IndividualKeys,
    LegacyCombination,
}

/// <summary>
/// Combines the SDK's two key paths without double execution.
/// <list type="bullet">
/// <item>Individual key-down/up (SDK 3.0.1+) feed <see cref="ChordRecognizer"/>; this is the only
/// path that can express the four-key chords (the legacy enum has no code for them: ELSE).</item>
/// <item>The legacy combined callback is used only until the first individual key event of the
/// current connection; after that every legacy event is dropped (and counted), because both
/// callbacks report the same physical press. A key-down always precedes the legacy release
/// report of the same press, so the first press is not executed twice.</item>
/// </list>
/// Thread-safe; callbacks may arrive on any SDK thread.
/// </summary>
public sealed class KeyInputArbiter
{
    private readonly object _lock = new();
    private readonly ChordRecognizer _recognizer = new();
    private bool _individualMode;

    public event Action<DotPadKeys, KeySource>? ChordCompleted;

    public int DroppedLegacyEvents { get; private set; }

    public int IgnoredLegacyElse { get; private set; }

    public bool IndividualMode
    {
        get
        {
            lock (_lock)
            {
                return _individualMode;
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _individualMode = false;
            _recognizer.Reset();
            DroppedLegacyEvents = 0;
            IgnoredLegacyElse = 0;
        }
    }

    public void OnKeyDown(DotPadKeys key, long nowMs)
    {
        lock (_lock)
        {
            _individualMode = true;
            _recognizer.KeyDown(key, nowMs);
        }
    }

    public void OnKeyUp(DotPadKeys key, long nowMs)
    {
        DotPadKeys? chord;
        lock (_lock)
        {
            _individualMode = true;
            chord = _recognizer.KeyUp(key, nowMs);
        }

        if (chord is { } completed)
        {
            ChordCompleted?.Invoke(completed, KeySource.IndividualKeys);
        }
    }

    /// <param name="chord">Mapped legacy code, or null for DOT_KEY_CODE_ELSE / unknown.</param>
    public void OnLegacy(DotPadKeys? chord)
    {
        lock (_lock)
        {
            if (_individualMode)
            {
                DroppedLegacyEvents++;
                return;
            }

            if (chord is null)
            {
                IgnoredLegacyElse++;
                return;
            }
        }

        ChordCompleted?.Invoke(chord.Value, KeySource.LegacyCombination);
    }
}

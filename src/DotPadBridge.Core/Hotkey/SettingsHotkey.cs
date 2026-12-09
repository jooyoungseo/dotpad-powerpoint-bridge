using DotPadBridge.Core.Diagnostics;

namespace DotPadBridge.Core.Hotkey;

public enum HotkeyState
{
    Disabled,
    WaitingForPowerPoint,
    Registered,
    Conflict,
}

/// <summary>What the settings hotkey needs from Windows (RegisterHotKey, window and process lookups).</summary>
public interface IHotkeyPlatform
{
    /// <summary>Registers Ctrl+, system-wide. 0 = registered, otherwise the Windows error code
    /// (1409: another program already has it).</summary>
    int Register();

    void Unregister();

    /// <summary>The id of the process that owns a window; 0 when the window no longer exists.</summary>
    uint ProcessOf(nint window);

    /// <summary>The process's name without ".exe", or null when it cannot be read
    /// (<paramref name="failure"/> then says why). Must not throw.</summary>
    string? ProcessName(uint processId, out string? failure);

    /// <summary>The window that is in front right now.</summary>
    nint ForegroundWindow { get; }
}

/// <summary>
/// Decides when Ctrl+, (which opens the settings window) is registered: only while a
/// PowerPoint window is in front, so the key is never taken away from another program.
/// <para>
/// Every decision is written to the log, always: which window came to the front (its number
/// and its process number), whether it was PowerPoint, and what happened to the hotkey. The
/// log never names another program and never holds a window title. This is how a hotkey that
/// "did nothing" in the field can be explained afterwards: no event, a window not recognised
/// as PowerPoint, a registration Windows refused, or a key press that never arrived.
/// </para>
/// <para>
/// Whether a window is PowerPoint is asked each time. A remembered answer per process id would
/// go wrong when Windows gives the id of an ended process to a new one.
/// </para>
/// </summary>
public sealed class SettingsHotkey
{
    private const string Area = "hotkey";
    private const string PowerPointProcess = "POWERPNT";
    private const int AlreadyRegistered = 1409; // ERROR_HOTKEY_ALREADY_REGISTERED

    private readonly IHotkeyPlatform _platform;
    private readonly IBridgeLog _log;
    private bool _enabled;
    private bool _registered;
    private string? _lastForegroundLine;

    public SettingsHotkey(IHotkeyPlatform platform, IBridgeLog log)
    {
        _platform = platform;
        _log = log;
    }

    /// <summary>Ctrl+, was pressed; the argument is the window in front (where focus goes back to).</summary>
    public event Action<nint>? Pressed;

    public event Action<HotkeyState>? StateChanged;

    public HotkeyState State { get; private set; } = HotkeyState.Disabled;

    /// <summary>The last foreground window that belonged to PowerPoint.</summary>
    public nint LastPowerPointWindow { get; private set; }

    /// <summary>Turns the hotkey on or off (the setting) and looks at the window in front now.</summary>
    public void SetEnabled(bool enabled)
    {
        if (enabled != _enabled)
        {
            _log.Info(Area, enabled
                ? "enabled: Ctrl+, is registered while a PowerPoint window is in front"
                : "disabled by the setting");
        }

        _enabled = enabled;
        Update(_platform.ForegroundWindow);
    }

    /// <summary>Another window came to the front (EVENT_SYSTEM_FOREGROUND).</summary>
    public void OnForegroundChanged(nint window) => Update(window);

    /// <summary>Windows delivered the hotkey (WM_HOTKEY).</summary>
    public void OnHotkey()
    {
        nint foreground = _platform.ForegroundWindow;
        _log.Info(Area, $"Ctrl+, pressed; foreground window=0x{foreground:X}");
        Pressed?.Invoke(foreground);
    }

    /// <summary>Program exit: gives the hotkey back without reporting a state change.</summary>
    public void Release()
    {
        if (_registered)
        {
            _platform.Unregister();
            _registered = false;
            _log.Info(Area, "unregistered Ctrl+, (program exit)");
        }
    }

    private void Update(nint window)
    {
        uint process = window == 0 ? 0 : _platform.ProcessOf(window);
        string? failure = null;
        string? name = process == 0 ? null : _platform.ProcessName(process, out failure);
        bool powerPoint = string.Equals(name, PowerPointProcess, StringComparison.OrdinalIgnoreCase);
        if (powerPoint)
        {
            LastPowerPointWindow = window;
        }

        bool warn = false;
        string what = window == 0 ? "no window"
            : process == 0 ? "a window that is gone"
            : powerPoint ? "PowerPoint"
            : name is not null ? "another program"
            : $"unknown (the process name could not be read: {failure})";
        if (window != 0 && process != 0 && name is null)
        {
            warn = true;
        }

        string action;
        bool acted = true;
        bool want = _enabled && powerPoint;
        if (want && !_registered)
        {
            int error = _platform.Register();
            _registered = error == 0;
            SetState(_registered ? HotkeyState.Registered : HotkeyState.Conflict);
            if (_registered)
            {
                action = "registered Ctrl+,";
            }
            else
            {
                warn = true;
                action = $"could not register Ctrl+, (Windows error {error}{(error == AlreadyRegistered ? ": another program has it" : string.Empty)})";
            }
        }
        else if (!want && _registered)
        {
            _platform.Unregister();
            _registered = false;
            SetState(_enabled ? HotkeyState.WaitingForPowerPoint : HotkeyState.Disabled);
            action = "unregistered Ctrl+,";
        }
        else
        {
            acted = false;
            if (!want)
            {
                SetState(_enabled ? HotkeyState.WaitingForPowerPoint : HotkeyState.Disabled);
            }

            action = _registered ? "Ctrl+, stays registered" : "Ctrl+, not registered";
        }

        // The same window again with nothing to do (for example a settings save): one line is enough.
        string seen = $"window=0x{window:X} process={process}: {what}";
        if (!acted && seen == _lastForegroundLine)
        {
            return;
        }

        _lastForegroundLine = seen;

        // An event describes the past. Say so when the window in front is another one by now.
        nint current = _platform.ForegroundWindow;
        string line = $"foreground {seen}; {action}; state {State}"
            + (current == window ? string.Empty : $"; the foreground is now 0x{current:X}");
        if (warn)
        {
            _log.Warn(Area, line);
        }
        else
        {
            _log.Info(Area, line);
        }
    }

    private void SetState(HotkeyState state)
    {
        if (state != State)
        {
            State = state;
            StateChanged?.Invoke(state);
        }
    }
}

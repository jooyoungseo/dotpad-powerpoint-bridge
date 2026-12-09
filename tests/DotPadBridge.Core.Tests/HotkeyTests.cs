using DotPadBridge.Core.Diagnostics;
using DotPadBridge.Core.Hotkey;

namespace DotPadBridge.Core.Tests;

/// <summary>Windows as the hotkey sees it: windows, their processes, and RegisterHotKey.</summary>
public sealed class FakeHotkeyPlatform : IHotkeyPlatform
{
    private readonly Dictionary<nint, uint> _windows = [];
    private readonly Dictionary<uint, string?> _processes = [];

    public int RegisterResult { get; set; }

    public int RegisterCalls { get; private set; }

    public int UnregisterCalls { get; private set; }

    public int NameLookups { get; private set; }

    public nint ForegroundWindow { get; set; }

    /// <summary>A window of a process. A null name means the name cannot be read.</summary>
    public nint Window(nint window, uint processId, string? processName)
    {
        _windows[window] = processId;
        _processes[processId] = processName;
        return window;
    }

    public void Destroy(nint window) => _windows.Remove(window);

    public int Register()
    {
        RegisterCalls++;
        return RegisterResult;
    }

    public void Unregister() => UnregisterCalls++;

    public uint ProcessOf(nint window) => _windows.GetValueOrDefault(window);

    public string? ProcessName(uint processId, out string? failure)
    {
        NameLookups++;
        string? name = _processes.GetValueOrDefault(processId);
        failure = name is null ? "ArgumentException" : null;
        return name;
    }
}

public sealed class RecordingLog : IBridgeLog
{
    public List<(string Level, string Area, string Message)> Lines { get; } = [];

    public void Info(string area, string message) => Lines.Add(("INFO", area, message));

    public void Warn(string area, string message) => Lines.Add(("WARN", area, message));

    public void Error(string area, string message, Exception? exception = null) => Lines.Add(("ERROR", area, message));

    public void Content(string area, Func<string> message) { }

    public IEnumerable<string> Hotkey => Lines.Where(l => l.Area == "hotkey").Select(l => l.Message);
}

public class SettingsHotkeyTests
{
    private const nint PowerPointWindow = 0x1A2B, SecondPowerPointWindow = 0x1A2C, OtherWindow = 0x3C4D;

    private static (SettingsHotkey Hotkey, FakeHotkeyPlatform Platform, RecordingLog Log, List<HotkeyState> States) Create()
    {
        var platform = new FakeHotkeyPlatform();
        platform.Window(PowerPointWindow, 24500, "POWERPNT");
        platform.Window(SecondPowerPointWindow, 24500, "POWERPNT");
        platform.Window(OtherWindow, 1234, "secret-app");
        var log = new RecordingLog();
        var hotkey = new SettingsHotkey(platform, log);
        var states = new List<HotkeyState>();
        hotkey.StateChanged += states.Add;
        return (hotkey, platform, log, states);
    }

    private static void Front(SettingsHotkey hotkey, FakeHotkeyPlatform platform, nint window)
    {
        platform.ForegroundWindow = window;
        hotkey.OnForegroundChanged(window);
    }

    [Fact]
    public void The_hotkey_is_registered_only_while_PowerPoint_is_in_front()
    {
        var (hotkey, platform, _, states) = Create();
        platform.ForegroundWindow = OtherWindow;
        hotkey.SetEnabled(true);
        Assert.Equal(HotkeyState.WaitingForPowerPoint, hotkey.State);
        Assert.Equal(0, platform.RegisterCalls);

        Front(hotkey, platform, PowerPointWindow);
        Assert.Equal(HotkeyState.Registered, hotkey.State);
        Assert.Equal(1, platform.RegisterCalls);
        Assert.Equal(PowerPointWindow, hotkey.LastPowerPointWindow);

        Front(hotkey, platform, SecondPowerPointWindow); // another PowerPoint window: nothing to do
        Assert.Equal(1, platform.RegisterCalls);
        Assert.Equal(SecondPowerPointWindow, hotkey.LastPowerPointWindow);

        Front(hotkey, platform, OtherWindow); // Ctrl+, goes back to the other program at once
        Assert.Equal(HotkeyState.WaitingForPowerPoint, hotkey.State);
        Assert.Equal(1, platform.UnregisterCalls);
        Assert.Equal(SecondPowerPointWindow, hotkey.LastPowerPointWindow);
        Assert.Equal([HotkeyState.WaitingForPowerPoint, HotkeyState.Registered, HotkeyState.WaitingForPowerPoint], states);
    }

    [Fact]
    public void Enabling_while_PowerPoint_is_already_in_front_registers_at_once()
    {
        var (hotkey, platform, _, _) = Create();
        platform.ForegroundWindow = PowerPointWindow;
        hotkey.SetEnabled(true);
        Assert.Equal(HotkeyState.Registered, hotkey.State);
        hotkey.SetEnabled(true); // saving settings again changes nothing
        Assert.Equal(1, platform.RegisterCalls);
    }

    [Fact]
    public void A_registration_that_fails_is_a_conflict_and_is_tried_again_the_next_time()
    {
        var (hotkey, platform, log, _) = Create();
        platform.RegisterResult = 1409; // ERROR_HOTKEY_ALREADY_REGISTERED
        hotkey.SetEnabled(true);
        Front(hotkey, platform, PowerPointWindow);
        Assert.Equal(HotkeyState.Conflict, hotkey.State);
        Assert.Contains(log.Lines, l => l.Area == "hotkey" && l.Level == "WARN" && l.Message.Contains("1409", StringComparison.Ordinal));

        Front(hotkey, platform, OtherWindow);
        Assert.Equal(HotkeyState.WaitingForPowerPoint, hotkey.State);
        Assert.Equal(0, platform.UnregisterCalls); // nothing was registered

        platform.RegisterResult = 0; // the other program let go of Ctrl+,
        Front(hotkey, platform, PowerPointWindow);
        Assert.Equal(HotkeyState.Registered, hotkey.State);
        Assert.Equal(2, platform.RegisterCalls);
    }

    [Fact]
    public void Disabling_unregisters_and_PowerPoint_no_longer_registers_it()
    {
        var (hotkey, platform, _, _) = Create();
        platform.ForegroundWindow = PowerPointWindow;
        hotkey.SetEnabled(true);
        hotkey.SetEnabled(false);
        Assert.Equal(HotkeyState.Disabled, hotkey.State);
        Assert.Equal(1, platform.UnregisterCalls);
        Front(hotkey, platform, OtherWindow);
        Front(hotkey, platform, PowerPointWindow);
        Assert.Equal(HotkeyState.Disabled, hotkey.State);
        Assert.Equal(1, platform.RegisterCalls);
    }

    [Fact]
    public void Pressing_the_hotkey_reports_the_window_that_is_in_front()
    {
        var (hotkey, platform, _, _) = Create();
        var pressed = new List<nint>();
        hotkey.Pressed += pressed.Add;
        platform.ForegroundWindow = PowerPointWindow;
        hotkey.SetEnabled(true);
        hotkey.OnHotkey();
        Assert.Equal([PowerPointWindow], pressed);
    }

    [Fact]
    public void No_window_a_window_that_is_gone_and_an_unreadable_process_are_not_PowerPoint()
    {
        var (hotkey, platform, log, _) = Create();
        hotkey.SetEnabled(true);
        Front(hotkey, platform, PowerPointWindow);

        Front(hotkey, platform, 0); // the foreground can be empty for a moment
        Assert.Equal(HotkeyState.WaitingForPowerPoint, hotkey.State);

        Front(hotkey, platform, PowerPointWindow);
        platform.Destroy(SecondPowerPointWindow);
        Front(hotkey, platform, SecondPowerPointWindow); // an event for a window that no longer exists
        Assert.Equal(HotkeyState.WaitingForPowerPoint, hotkey.State);

        nint unreadable = platform.Window(0x7777, 4, null);
        Front(hotkey, platform, unreadable);
        Assert.Equal(HotkeyState.WaitingForPowerPoint, hotkey.State);
        Assert.Contains(log.Lines, l => l.Area == "hotkey" && l.Level == "WARN" && l.Message.Contains("ArgumentException", StringComparison.Ordinal));
        Assert.Equal(2, platform.RegisterCalls);
    }

    [Fact]
    public void A_process_id_that_another_program_gets_later_is_not_mistaken_for_PowerPoint()
    {
        // Windows hands the ids of ended processes to new ones. Remembering "id 24500 is
        // PowerPoint" would take Ctrl+, away from whatever program gets that id next, and
        // remembering "id 1234 is not PowerPoint" would leave the hotkey dead in a PowerPoint
        // that starts with it.
        var (hotkey, platform, _, _) = Create();
        hotkey.SetEnabled(true);
        Front(hotkey, platform, PowerPointWindow);
        Front(hotkey, platform, OtherWindow);

        nint reusedByOther = platform.Window(0x5001, 24500, "notepad"); // PowerPoint ended; its id went to another program
        Front(hotkey, platform, reusedByOther);
        Assert.Equal(HotkeyState.WaitingForPowerPoint, hotkey.State);
        Assert.Equal(1, platform.RegisterCalls);

        nint newPowerPoint = platform.Window(0x5002, 1234, "powerpnt"); // and a new PowerPoint got the other program's id
        Front(hotkey, platform, newPowerPoint);
        Assert.Equal(HotkeyState.Registered, hotkey.State);
        Assert.Equal(newPowerPoint, hotkey.LastPowerPointWindow);
    }

    [Fact]
    public void Every_decision_is_logged_with_numbers_only()
    {
        // The log is how a failure in the field is explained afterwards: which window came to
        // the front, whether it was PowerPoint, and what happened to Ctrl+,. It must not say
        // which other programs the user works with: no process names, no window titles.
        var (hotkey, platform, log, _) = Create();
        platform.ForegroundWindow = OtherWindow;
        hotkey.SetEnabled(true);
        Front(hotkey, platform, PowerPointWindow);
        hotkey.OnHotkey();
        Front(hotkey, platform, OtherWindow);
        hotkey.Release();

        string[] lines = [.. log.Hotkey];
        Assert.Contains(lines, l => l.Contains("enabled", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("window=0x1A2B", StringComparison.Ordinal) && l.Contains("process=24500", StringComparison.Ordinal)
            && l.Contains("PowerPoint", StringComparison.Ordinal) && l.Contains("registered Ctrl+,", StringComparison.Ordinal) && l.Contains("Registered", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Ctrl+, pressed", StringComparison.Ordinal) && l.Contains("0x1A2B", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("window=0x3C4D", StringComparison.Ordinal) && l.Contains("process=1234", StringComparison.Ordinal)
            && l.Contains("another program", StringComparison.Ordinal) && l.Contains("unregistered Ctrl+,", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("secret-app", StringComparison.OrdinalIgnoreCase));
        Assert.All(log.Lines, l => Assert.Equal("hotkey", l.Area));
    }

    [Fact]
    public void An_event_for_a_window_that_is_no_longer_in_front_says_so_in_the_log()
    {
        // Foreground events arrive after the fact. If the window in the event is not the one
        // in front any more, the log shows both, so a wrong decision can be traced to it.
        var (hotkey, platform, log, _) = Create();
        hotkey.SetEnabled(true);
        platform.ForegroundWindow = PowerPointWindow;
        hotkey.OnForegroundChanged(OtherWindow); // late event: PowerPoint is already in front again
        Assert.Contains(log.Hotkey, l => l.Contains("window=0x3C4D", StringComparison.Ordinal) && l.Contains("now 0x1A2B", StringComparison.Ordinal));
    }

    [Fact]
    public void The_same_event_twice_is_logged_once_and_program_exit_releases_the_hotkey()
    {
        var (hotkey, platform, log, states) = Create();
        hotkey.SetEnabled(true);
        Front(hotkey, platform, PowerPointWindow);
        int lines = log.Lines.Count;
        Front(hotkey, platform, PowerPointWindow);
        Front(hotkey, platform, PowerPointWindow);
        Assert.Equal(lines, log.Lines.Count);

        int changes = states.Count;
        hotkey.Release();
        Assert.Equal(1, platform.UnregisterCalls);
        Assert.Equal(changes, states.Count); // no status text is rewritten while the program closes
        hotkey.Release();
        Assert.Equal(1, platform.UnregisterCalls);
    }
}

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using DotPadBridge.Core.Diagnostics;
using DotPadBridge.Core.Hotkey;

namespace DotPadBridge.App.Interop;

/// <summary>
/// Ctrl+, (Ctrl + comma, VK_OEM_COMMA) opens the settings window while PowerPoint is the
/// foreground application.
/// <list type="bullet">
/// <item>The hotkey is registered only while a POWERPNT.EXE window is in the foreground
/// (EVENT_SYSTEM_FOREGROUND hook) and unregistered as soon as another program comes forward,
/// so Ctrl+, is not taken away from other applications.</item>
/// <item>MOD_CONTROL alone: Ctrl+Shift+, (PowerPoint's decrease-font-size, Ctrl+&lt;) and every
/// NVDA/JAWS command (which use the NVDA/Insert key) are untouched.</item>
/// <item>If RegisterHotKey fails (another program owns Ctrl+,), the state is reported as a
/// conflict and the tray icon / starting the program again remain as entry points.</item>
/// </list>
/// The decisions, and the log line written for each of them, are in <see cref="SettingsHotkey"/>
/// (unit-tested in Core). This class is the Windows side: the message-only window that receives
/// WM_HOTKEY, the foreground hook, RegisterHotKey and the process lookup.
/// </summary>
public sealed class HotkeyManager : IHotkeyPlatform, IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModControl = 0x0002, ModNoRepeat = 0x4000;
    private const uint VkOemComma = 0xBC;
    private const uint EventSystemForeground = 0x0003, WinEventOutOfContext = 0x0000;
    private const int HotkeyId = 0xD07;

    private delegate void WinEventDelegate(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(nint hwnd, int id);

    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventDelegate callback, uint pid, uint tid, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(nint hook);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    private readonly HwndSource _source;
    private readonly WinEventDelegate _callback; // kept alive for the hook's lifetime
    private readonly SettingsHotkey _hotkey;
    private readonly IBridgeLog _log;
    private nint _hook;

    public HotkeyManager(IBridgeLog log)
    {
        _log = log;
        _source = new HwndSource(new HwndSourceParameters("DotPadBridgeHotkeys") { WindowStyle = 0, ParentWindow = new nint(-3) /* HWND_MESSAGE */ });
        _source.AddHook(WndProc);
        _callback = OnForeground;
        _hotkey = new SettingsHotkey(this, log);
    }

    public event Action<nint>? Pressed
    {
        add => _hotkey.Pressed += value;
        remove => _hotkey.Pressed -= value;
    }

    public event Action<HotkeyState>? StateChanged
    {
        add => _hotkey.StateChanged += value;
        remove => _hotkey.StateChanged -= value;
    }

    public HotkeyState State => _hotkey.State;

    /// <summary>The last foreground window that belonged to PowerPoint.</summary>
    public nint LastPowerPointWindow => _hotkey.LastPowerPointWindow;

    public void SetEnabled(bool enabled)
    {
        if (enabled && _hook == 0)
        {
            _hook = SetWinEventHook(EventSystemForeground, EventSystemForeground, 0, _callback, 0, 0, WinEventOutOfContext);
            if (_hook == 0)
            {
                _log.Warn("hotkey", "The foreground hook could not be installed, so Ctrl+, will not follow PowerPoint coming to the front.");
            }
        }
        else if (!enabled && _hook != 0)
        {
            UnhookWinEvent(_hook);
            _hook = 0;
        }

        _hotkey.SetEnabled(enabled);
    }

    private void OnForeground(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint thread, uint time) => _hotkey.OnForegroundChanged(hwnd);

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            _hotkey.OnHotkey();
        }

        return 0;
    }

    // ---------------------------------------------------------------- IHotkeyPlatform

    int IHotkeyPlatform.Register()
    {
        if (RegisterHotKey(_source.Handle, HotkeyId, ModControl | ModNoRepeat, VkOemComma))
        {
            return 0;
        }

        int error = Marshal.GetLastPInvokeError();
        return error == 0 ? -1 : error; // never report success for a call that failed
    }

    void IHotkeyPlatform.Unregister() => UnregisterHotKey(_source.Handle, HotkeyId);

    uint IHotkeyPlatform.ProcessOf(nint window)
    {
        GetWindowThreadProcessId(window, out uint pid);
        return pid;
    }

    string? IHotkeyPlatform.ProcessName(uint processId, out string? failure)
    {
        try
        {
            using var process = Process.GetProcessById((int)processId);
            failure = null;
            return process.ProcessName;
        }
        catch (Exception ex)
        {
            failure = ex.GetType().Name;
            return null;
        }
    }

    nint IHotkeyPlatform.ForegroundWindow => GetForegroundWindow();

    public void Dispose()
    {
        _hotkey.Release();
        if (_hook != 0)
        {
            UnhookWinEvent(_hook);
            _hook = 0;
        }

        _source.Dispose();
    }
}

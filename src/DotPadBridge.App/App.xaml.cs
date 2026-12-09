using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using DotPadBridge.App.Interop;
using DotPadBridge.Core.Localization;

namespace DotPadBridge.App;

/// <summary>
/// Entry points to the settings window (none of them is the only one):
/// Ctrl+, while PowerPoint is in front, starting the program again, and the tray icon.
/// The program runs in the background while presenting; it never steals focus on its own.
/// </summary>
public partial class App : Application
{
    private SingleInstance? _instance;
    private BridgeHost? _host;
    private SettingsWindow? _window;
    private HotkeyManager? _hotkeys;
    private TrayIcon? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _instance = SingleInstance.TryAcquire();
        if (_instance is null)
        {
            Shutdown(); // the running instance shows its settings window
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            _host?.Log.Error("ui", "Unhandled UI exception", args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => _host?.Log.Error("app", "Unhandled exception", args.ExceptionObject as Exception);

        try
        {
            _host = new BridgeHost();
        }
        catch (Exception ex)
        {
            // The settings may not have been read: use the Windows display language.
            UiLanguage language = UiLanguageResolver.Resolve(UiLanguageSetting.System, CultureInfo.CurrentUICulture);
            MessageBox.Show(UiText.Format(TextId.StartupFailed, language, UiMessage.FromException(ex)), "DotPad PowerPoint Bridge", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        _window = new SettingsWindow(_host);
        _hotkeys = new HotkeyManager(_host.Log);
        _hotkeys.StateChanged += state => _window.SetHotkeyState(state);
        _hotkeys.Pressed += foreground => ShowSettings(foreground, "Ctrl+,");
        _hotkeys.SetEnabled(_host.Current.HotkeyEnabled);
        _window.SetHotkeyState(_hotkeys.State);
        _window.SettingsSaved += settings =>
        {
            _hotkeys.SetEnabled(settings.HotkeyEnabled);
            _tray?.SetLanguage(_host.Language); // the window has already switched
        };
        _tray = new TrayIcon(
            open: () => Dispatcher.BeginInvoke(() => ShowSettings(_hotkeys.LastPowerPointWindow, "the tray icon")),
            disconnect: () => Task.Run(() => _host.Transport.Disconnect()),
            exit: () => Dispatcher.BeginInvoke(() => Shutdown()),
            language: _host.Language);
        _instance.OnShowRequested(() => Dispatcher.BeginInvoke(() => ShowSettings(Foreground.GetForegroundWindow(), "starting the program again")));
        _host.Start();
        ShowSettings(0, "program start");
    }

    /// <param name="reason">Which of the entry points asked (for the log).</param>
    private void ShowSettings(nint returnFocusTo, string reason)
    {
        if (_window is null)
        {
            return;
        }

        nint own = new WindowInteropHelper(_window).Handle;
        nint back = returnFocusTo == own ? 0 : returnFocusTo;
        // Always logged, with the hotkey lines: a key press that opened nothing shows up as a
        // "pressed" line without this one after it.
        _host?.Log.Info("ui", $"settings window opened by {reason}; focus will go back to window=0x{back:X}");
        _window.ShowSettings(back);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _hotkeys?.Dispose();
        _window?.CloseForExit();
        _host?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }
}

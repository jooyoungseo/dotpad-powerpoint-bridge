using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DotPadBridge.App.Interop;
using DotPadBridge.Core.Braille;
using DotPadBridge.Core.Content;
using DotPadBridge.Core.Engine;
using DotPadBridge.Core.Hotkey;
using DotPadBridge.Core.Layout;
using DotPadBridge.Core.Localization;
using DotPadBridge.Core.Presentation;
using DotPadBridge.Core.Settings;
using DotPadBridge.Core.Timing;
using DotPadBridge.Windows.Device;
using DotPadBridge.Windows.PowerPoint;

namespace DotPadBridge.App;

/// <summary>
/// Accessible settings window. Staged settings (table, engine, duration, reading options,
/// language, advanced) apply only on Save; Cancel, Escape and the close button discard them.
/// Target selection, scanning, connecting, notes and timer buttons act immediately. When hidden
/// the window is not in the UI Automation tree (Hide), and focus goes back to the window that
/// had it before the settings opened (normally PowerPoint).
/// <para>
/// Every text comes from the English/Korean tables (<see cref="UiText"/>).
/// <see cref="ApplyLanguage"/> sets all of them, at start-up and again when a saved language
/// change takes effect; notices and status boxes are kept as messages or rebuilt from the last
/// statuses, so nothing stays in the previous language.
/// </para>
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly BridgeHost _host;
    private readonly DispatcherTimer _refresh;
    private UiLanguage _language;
    private EngineStatus? _engine;
    private TransportStatus? _transport;
    private AdapterStatus? _adapter;
    private EngineNotice? _lastNotice;
    private IReadOnlyList<UiMessage> _notice = [];
    private HotkeyState _hotkeyState;
    private nint _returnFocusTo;
    private bool _dirtyEngine, _dirtyTransport, _dirtyAdapter;
    private bool _exiting;

    private sealed record Choice<T>(T Value, string Text)
    {
        public override string ToString() => Text;
    }

    private sealed record TargetItem(string Key, string Name, string Text)
    {
        public override string ToString() => Text;
    }

    private sealed record DeviceItem(ConnectionKind Kind, string Name)
    {
        public override string ToString() => KindName(Kind) + ": " + Name;
    }

    public SettingsWindow(BridgeHost host)
    {
        _host = host;
        _language = host.Language;
        InitializeComponent();
        ApplyLanguage();
        LoadSettings(host.Current);
        if (host.StartupProblems.Count > 0)
        {
            ShowNotice(host.StartupProblems, announce: false);
        }

        _refresh = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Flush(), Dispatcher);
        _refresh.Start();
        host.Engine.StatusChanged += s =>
        {
            _engine = s;
            _dirtyEngine = true;
        };
        host.Transport.StatusChanged += s =>
        {
            _transport = s;
            _dirtyTransport = true;
        };
        host.PowerPoint.StatusChanged += s =>
        {
            _adapter = s;
            _dirtyAdapter = true;
        };
        _transport = host.Transport.Status;
        _dirtyTransport = true;
        Closing += OnClosing;
    }

    // ------------------------------------------------------------------ language

    /// <summary>The text of <paramref name="id"/> in the window's language, placeholders filled in.</summary>
    private string T(TextId id, params object?[] args) => UiText.Format(id, _language, args);

    private static string KindName(ConnectionKind kind) => kind == ConnectionKind.Usb ? "USB" : "Bluetooth";

    /// <summary>A label with an access key, and the same text without the marker as its control's accessible name.</summary>
    private void SetLabel(Label label, Control target, TextId id)
    {
        string text = T(id);
        label.Content = text;
        AutomationProperties.SetName(target, UiText.Plain(text));
    }

    private void SetButton(ContentControl button, TextId id, TextId? help = null)
    {
        button.Content = T(id);
        if (help is { } helpId)
        {
            AutomationProperties.SetHelpText(button, T(helpId));
        }
    }

    /// <summary>Refills a combo box in the current language and keeps its selection.</summary>
    private static void Fill<TValue>(ComboBox combo, IEnumerable<Choice<TValue>> choices)
    {
        bool hadSelection = combo.SelectedItem is Choice<TValue>;
        TValue? selected = combo.SelectedItem is Choice<TValue> current ? current.Value : default;
        combo.Items.Clear();
        foreach (Choice<TValue> choice in choices)
        {
            combo.Items.Add(choice);
        }

        if (hadSelection)
        {
            Select(combo, (Choice<TValue> c) => EqualityComparer<TValue>.Default.Equals(c.Value, selected));
        }
    }

    /// <summary>
    /// Writes every text of the window in <see cref="BridgeHost.Language"/>: title, section
    /// headers, labels, accessible names, help texts and combo items, then the texts that depend
    /// on state (hotkey line, schedule, notice, the four status boxes). Access keys are the same
    /// letters in both languages. Automation ids (the x:Name of each control) never change.
    /// </summary>
    private void ApplyLanguage()
    {
        _language = _host.Language;
        Title = T(TextId.WindowTitle);

        TargetGroup.Header = T(TextId.GroupTarget);
        SetLabel(TargetLabel, TargetList, TextId.TargetListLabel);
        AutomationProperties.SetHelpText(TargetList, T(TextId.TargetListHelp));
        SetButton(FollowButton, TextId.FollowButton, TextId.FollowHelp);
        SetButton(RefreshButton, TextId.RefreshButton);
        AutomationProperties.SetName(PresentationStatus, T(TextId.PresentationStatusName));

        ConnectionGroup.Header = T(TextId.GroupConnection);
        ConnectionHelp.Text = T(TextId.ConnectionHelp);
        SetButton(BluetoothRadio, TextId.BluetoothRadio);
        SetButton(UsbRadio, TextId.UsbRadio);
        SetButton(ScanButton, TextId.ScanButton);
        SetButton(StopScanButton, TextId.StopScanButton);
        SetLabel(DeviceLabel, DeviceList, TextId.DeviceListLabel);
        SetButton(ConnectButton, TextId.ConnectButton);
        SetButton(DisconnectButton, TextId.DisconnectButton);
        AutomationProperties.SetName(ConnectionStatus, T(TextId.ConnectionStatusName));

        BrailleGroup.Header = T(TextId.GroupBraille);
        SetLabel(TableLabel, TableCombo, TextId.TableLabel);
        Fill(TableCombo, BrailleTables.All.Select(table => new Choice<string>(table.Key, T(table.Name))));
        SetLabel(KoreanEngineLabel, KoreanEngineCombo, TextId.KoreanEngineLabel);
        Fill(KoreanEngineCombo,
        [
            new Choice<KoreanEngine>(KoreanEngine.LiblouisKoG2, T(TextId.EngineLiblouis)),
            new Choice<KoreanEngine>(KoreanEngine.DotPadSdk, T(TextId.EngineSdk)),
        ]);
        TableHelp.Text = T(TextId.TableHelp);

        TimerGroup.Header = T(TextId.GroupTimer);
        SetLabel(DurationLabel, DurationBox, TextId.DurationLabel);
        AutomationProperties.SetName(TimerStatus, T(TextId.TimerStatusName));
        SetButton(TimerToggleButton, TextId.TimerToggleButton, TextId.TimerToggleHelp);
        SetButton(TimerResetButton, TextId.TimerResetButton);

        OutputGroup.Header = T(TextId.GroupOutput);
        AutomationProperties.SetName(OutputStatus, T(TextId.OutputStatusName));
        AutomationProperties.SetHelpText(NotesButton, T(TextId.NotesHelp));
        SetNotesButton(_engine?.Mode ?? DisplayMode.Previews);

        AdvancedGroup.Header = T(TextId.GroupAdvanced);
        SetLabel(ReadingOrderLabel, ReadingOrderCombo, TextId.ReadingOrderLabel);
        Fill(ReadingOrderCombo,
        [
            new Choice<ReadingOrderMode>(ReadingOrderMode.Auto, T(TextId.ReadingOrderAuto)),
            new Choice<ReadingOrderMode>(ReadingOrderMode.ShapeOrder, T(TextId.ReadingOrderShape)),
        ]);
        SetButton(ColumnsCheck, TextId.ColumnsCheck, TextId.ColumnsHelp);
        SetLabel(LanguageLabel, LanguageCombo, TextId.LanguageLabel);
        Fill(LanguageCombo,
        [
            new Choice<UiLanguageSetting>(UiLanguageSetting.System, T(TextId.LanguageSystem)),
            new Choice<UiLanguageSetting>(UiLanguageSetting.Korean, T(TextId.LanguageKorean)),
            new Choice<UiLanguageSetting>(UiLanguageSetting.English, T(TextId.LanguageEnglish)),
        ]);
        LanguageHelp.Text = T(TextId.LanguageHelp);
        AutomationProperties.SetHelpText(LanguageCombo, T(TextId.LanguageHelp));
        SetButton(HotkeyCheck, TextId.HotkeyCheck);
        SetButton(AudioCheck, TextId.AudioCheck);
        SetButton(ContentLogCheck, TextId.ContentLogCheck, TextId.ContentLogHelp);
        SetButton(LogFolderButton, TextId.LogFolderButton);

        KeysGroup.Header = T(TextId.GroupKeys);
        AutomationProperties.SetName(KeyHelp, T(TextId.KeyHelpName));
        KeyHelp.Text = T(TextId.KeyHelp);

        SetButton(SaveButton, TextId.SaveButton, TextId.SaveHelp);
        SetButton(CancelButton, TextId.CancelButton, TextId.CancelHelp);
        SetButton(ExitButton, TextId.ExitButton, TextId.ExitHelp);

        // Texts that depend on state: render them again from what they were made of.
        SetHotkeyState(_hotkeyState);
        UpdateSchedule();
        RenderNotice();
        _dirtyAdapter = _adapter is not null;
        _dirtyTransport = _transport is not null;
        _dirtyEngine = _engine is not null;
        Flush();
    }

    // ------------------------------------------------------------------ show / hide

    /// <summary>Shows and activates the window, remembering where focus should go back to.</summary>
    public void ShowSettings(nint returnFocusTo)
    {
        if (!IsVisible)
        {
            _returnFocusTo = returnFocusTo;
            LoadSettings(_host.Current); // discard edits left from a previous cancel
        }

        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Flush();
        (TargetList.Items.Count > 0 ? TargetList : (Control)FollowButton).Focus();
        if (_lastNotice is not null)
        {
            ShowNotice([_lastNotice.Message], announce: true);
        }
    }

    private void HideSettings()
    {
        Hide(); // removed from the UI Automation tree while hidden
        _host.Log.Info("ui", $"settings window hidden; focus goes back to window=0x{_returnFocusTo:X}");
        Interop.Foreground.Restore(_returnFocusTo);
        _returnFocusTo = 0;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting)
        {
            return;
        }

        e.Cancel = true; // the close button behaves like Cancel
        LoadSettings(_host.Current);
        HideSettings();
    }

    public void CloseForExit()
    {
        _exiting = true;
        _refresh.Stop();
        Close();
    }

    // ------------------------------------------------------------------ settings

    private void LoadSettings(BridgeSettings s)
    {
        Select(TableCombo, (Choice<string> c) => c.Value == s.Table.Key);
        Select(KoreanEngineCombo, (Choice<KoreanEngine> c) => c.Value == s.KoreanEngine);
        Select(ReadingOrderCombo, (Choice<ReadingOrderMode> c) => c.Value == s.ReadingOrder);
        Select(LanguageCombo, (Choice<UiLanguageSetting> c) => c.Value == s.Language);
        DurationBox.Text = s.Duration.Text;
        ColumnsCheck.IsChecked = s.ColumnsSideBySide;
        HotkeyCheck.IsChecked = s.HotkeyEnabled;
        AudioCheck.IsChecked = s.AudioCues;
        ContentLogCheck.IsChecked = s.ContentLogging;
        if (s.LastConnectionKind == nameof(ConnectionKind.Usb))
        {
            UsbRadio.IsChecked = true;
        }
        else
        {
            BluetoothRadio.IsChecked = true;
        }

        AutomationProperties.SetItemStatus(DurationBox, string.Empty);
        UpdateSchedule();
    }

    private static void Select<T>(ComboBox combo, Func<T, bool> match)
    {
        foreach (object item in combo.Items)
        {
            if (item is T typed && match(typed))
            {
                combo.SelectedItem = item;
                return;
            }
        }

        combo.SelectedIndex = 0;
    }

    private static T Selected<T>(ComboBox combo) => ((Choice<T>)combo.SelectedItem).Value;

    private void OnSave(object sender, RoutedEventArgs e) => Save();

    private void Save()
    {
        if (!DurationParser.TryParse(DurationBox.Text, out ParsedDuration? duration) || duration is null)
        {
            AutomationProperties.SetItemStatus(DurationBox, T(TextId.DurationInvalidStatus));
            ShowNotice(TextId.NoticeInvalidDuration, announce: true);
            DurationBox.Focus();
            DurationBox.SelectAll();
            return;
        }

        var settings = _host.Current with
        {
            BrailleTable = Selected<string>(TableCombo),
            KoreanEngine = Selected<KoreanEngine>(KoreanEngineCombo),
            TimerDuration = duration.Text,
            ReadingOrder = Selected<ReadingOrderMode>(ReadingOrderCombo),
            ColumnsSideBySide = ColumnsCheck.IsChecked == true,
            HotkeyEnabled = HotkeyCheck.IsChecked == true,
            AudioCues = AudioCheck.IsChecked == true,
            ContentLogging = ContentLogCheck.IsChecked == true,
            Language = Selected<UiLanguageSetting>(LanguageCombo),
        };
        try
        {
            _host.Apply(settings);
        }
        catch (Exception ex)
        {
            // Apply puts the settings into effect before it writes the file.
            ShowNotice(TextId.NoticeSettingsFileFailed, announce: true, UiMessage.FromException(ex));
        }

        if (_host.Language != _language)
        {
            ApplyLanguage();
        }

        SettingsSaved?.Invoke(settings);
        AutomationProperties.SetItemStatus(DurationBox, string.Empty);
        DurationBox.Text = duration.Text;
        HideSettings();
    }

    public event Action<BridgeSettings>? SettingsSaved;

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        LoadSettings(_host.Current);
        HideSettings();
    }

    private void OnExit(object sender, RoutedEventArgs e) => Application.Current.Shutdown();

    private void OnDurationChanged(object sender, TextChangedEventArgs e)
    {
        string text = DurationBox.Text;
        if (text.Length == 4 && text.All(char.IsAsciiDigit))
        {
            // Same as the web version: four digits get a colon (0130 -> 01:30).
            DurationBox.Text = text[..2] + ":" + text[2..];
            DurationBox.CaretIndex = DurationBox.Text.Length;
            return;
        }

        AutomationProperties.SetItemStatus(DurationBox, string.Empty);
        UpdateSchedule();
    }

    private void OnDurationLostFocus(object sender, RoutedEventArgs e)
    {
        if (DurationParser.TryParse(DurationBox.Text, out var d) && d is not null)
        {
            DurationBox.Text = d.Text;
        }

        UpdateSchedule();
    }

    private void OnDurationKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Save();
        }
    }

    private UiCount Pulses(int percent) => new(percent / 25, TextId.ShortVibrationOne, TextId.ShortVibrationMany);

    private void UpdateSchedule()
    {
        string text;
        if (DurationParser.TryParse(DurationBox.Text, out var d) && d is not null)
        {
            string milestones = string.Join(", ", PresentationTimer.Milestones.Select(p =>
                T(TextId.ScheduleMilestone, p, new UiDuration(d.Milliseconds * p / 100), Pulses(p))));
            text = T(TextId.ScheduleValid, new UiDuration(d.Milliseconds), milestones);
        }
        else
        {
            text = T(TextId.ScheduleInvalid);
        }

        ScheduleText.Text = text;
        AutomationProperties.SetHelpText(DurationBox, text);
    }

    // ------------------------------------------------------------------ immediate actions

    private void OnFollow(object sender, RoutedEventArgs e)
    {
        if (TargetList.SelectedItem is TargetItem target)
        {
            _host.PowerPoint.SelectTarget(target.Key);
            ShowNotice(TextId.NoticeFollowing, announce: true, target.Name);
        }
        else
        {
            ShowNotice(TextId.NoticeChoosePresentation, announce: true);
            TargetList.Focus();
        }
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => _host.PowerPoint.RefreshTargets();

    private ConnectionKind Kind => UsbRadio.IsChecked == true ? ConnectionKind.Usb : ConnectionKind.Bluetooth;

    private void RunInBackground(Action action, TextId failure)
    {
        Task.Run(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Dispatcher.BeginInvoke(() => ShowNotice(failure, announce: true, UiMessage.FromException(ex)));
            }
        });
    }

    private void OnScan(object sender, RoutedEventArgs e)
    {
        ConnectionKind kind = Kind;
        RunInBackground(() => _host.Transport.StartScan(kind), TextId.NoticeScanFailed);
        ShowNotice(kind == ConnectionKind.Bluetooth ? TextId.NoticeScanningBluetooth : TextId.NoticeScanningUsb, announce: true);
    }

    private void OnStopScan(object sender, RoutedEventArgs e) => RunInBackground(() => _host.Transport.StopScan(), TextId.NoticeStopScanFailed);

    private void OnConnect(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceItem device)
        {
            ShowNotice(TextId.NoticeChooseDevice, announce: true);
            DeviceList.Focus();
            return;
        }

        _host.RememberDevice(device.Kind, device.Name);
        RunInBackground(() => _host.Transport.Connect(device.Kind, device.Name), TextId.NoticeConnectFailed);
        ShowNotice(TextId.NoticeConnecting, announce: true, device.ToString());
    }

    private void OnDisconnect(object sender, RoutedEventArgs e) => RunInBackground(() => _host.Transport.Disconnect(), TextId.NoticeDisconnectFailed);

    private void OnToggleNotes(object sender, RoutedEventArgs e) => _host.Engine.PostToggleNotes();

    private void OnTimerToggle(object sender, RoutedEventArgs e) => _host.Engine.PostToggleTimer();

    private void OnTimerReset(object sender, RoutedEventArgs e) => _host.Engine.PostResetTimer();

    private void OnOpenLogs(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_host.Log.LogDirectory}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowNotice(TextId.NoticeLogFolderFailed, announce: true, UiMessage.FromException(ex), _host.Log.LogDirectory);
        }
    }

    // ------------------------------------------------------------------ status display

    public void SetHotkeyState(HotkeyState state)
    {
        _hotkeyState = state;
        HotkeyText.Text = T(state switch
        {
            HotkeyState.Registered => TextId.HotkeyRegistered,
            HotkeyState.WaitingForPowerPoint => TextId.HotkeyWaiting,
            HotkeyState.Conflict => TextId.HotkeyConflict,
            _ => TextId.HotkeyOff,
        });
    }

    private void SetNotesButton(DisplayMode mode)
    {
        NotesButton.Content = T(mode == DisplayMode.Notes ? TextId.NotesButtonToPreviews : TextId.NotesButtonToNotes);
        AutomationProperties.SetItemStatus(NotesButton, T(mode switch
        {
            DisplayMode.Notes => TextId.NotesStatusNotes,
            DisplayMode.CurrentOnly => TextId.NotesStatusCurrentOnly,
            _ => TextId.NotesStatusPreviews,
        }));
    }

    private void Flush()
    {
        if (_dirtyAdapter && _adapter is { } a)
        {
            _dirtyAdapter = false;
            UpdateTargets(a);
        }

        if (_dirtyTransport && _transport is { } t)
        {
            _dirtyTransport = false;
            UpdateTransport(t);
        }

        if (_dirtyEngine && _engine is { } s)
        {
            _dirtyEngine = false;
            UpdateEngine(s);
        }
    }

    private void UpdateTargets(AdapterStatus a)
    {
        var items = a.Targets.Select(t =>
        {
            string state = !t.ShowRunning ? T(TextId.TargetEditing)
                : T(t.Fullscreen ? TextId.TargetShowFullscreen : TextId.TargetShowWindowed);
            string slides = new UiCount(t.SlideCount, TextId.SlideCountOne, TextId.SlideCountMany).Format(_language);
            string text = $"{t.Name}{(t.Key == a.TargetKey ? T(TextId.TargetFollowing) : string.Empty)} — {state}, {slides}{(t.PresenterView ? T(TextId.TargetPresenterView) : string.Empty)}";
            return new TargetItem(t.Key, t.Name, text);
        }).ToList();
        if (!items.SequenceEqual(TargetList.Items.Cast<TargetItem>()))
        {
            string? selected = (TargetList.SelectedItem as TargetItem)?.Key ?? a.TargetKey;
            TargetList.Items.Clear();
            foreach (var item in items)
            {
                TargetList.Items.Add(item);
            }

            TargetList.SelectedItem = items.FirstOrDefault(i => i.Key == selected) ?? items.FirstOrDefault();
        }

        if (!a.PowerPointRunning && a.Targets.Count == 0)
        {
            PresentationStatus.Text = T(TextId.PresentationNone);
        }
    }

    private void UpdateTransport(TransportStatus t)
    {
        var devices = t.Discovered.Select(d => new DeviceItem(d.Kind, d.Name)).ToList();
        if (!devices.SequenceEqual(DeviceList.Items.Cast<DeviceItem>()))
        {
            var selected = DeviceList.SelectedItem as DeviceItem;
            DeviceList.Items.Clear();
            foreach (var d in devices)
            {
                DeviceList.Items.Add(d);
            }

            DeviceList.SelectedItem = devices.FirstOrDefault(d => d == selected)
                ?? devices.FirstOrDefault(d => d.Name == _host.Current.LastDeviceName)
                ?? devices.FirstOrDefault();
        }

        bool available = t.Phase != TransportPhase.SdkUnavailable;
        ScanButton.IsEnabled = available && t.Phase is TransportPhase.Idle or TransportPhase.Scanning;
        StopScanButton.IsEnabled = t.Phase == TransportPhase.Scanning;
        ConnectButton.IsEnabled = available && t.Phase is TransportPhase.Idle or TransportPhase.Scanning && DeviceList.Items.Count > 0;
        DisconnectButton.IsEnabled = t.Phase is TransportPhase.Connected or TransportPhase.Connecting;
        NotesButton.IsEnabled = t.Phase == TransportPhase.Connected;

        string kind = KindName(t.Kind ?? ConnectionKind.Bluetooth);
        var parts = new List<string>
        {
            t.Phase switch
            {
                TransportPhase.SdkUnavailable => T(TextId.ConnSdkUnavailable),
                TransportPhase.Idle => T(TextId.ConnIdle),
                TransportPhase.Scanning => T(TextId.ConnScanning, kind, t.Discovered.Count),
                TransportPhase.Connecting => T(TextId.ConnConnecting, t.DeviceName),
                _ => T(TextId.ConnConnected, kind, t.DeviceName),
            },
        };
        if (t.Phase == TransportPhase.Connected)
        {
            if (t.DisplayInfo is { } info)
            {
                parts.Add(info.Render(_language) + ".");
            }

            if (t.Firmware is not null)
            {
                parts.Add(T(TextId.ConnFirmware, t.Firmware));
            }

            if (t.Hardware is not null)
            {
                parts.Add(T(TextId.ConnHardware, t.Hardware));
            }

            parts.Add(T(t.IndividualKeys ? TextId.ConnKeysIndividual : TextId.ConnKeysLegacy));
            if (t.LineNonAcks > 0)
            {
                parts.Add(T(TextId.ConnNonAcks, t.LineNonAcks));
            }
        }

        if (t.Error is { } error)
        {
            parts.Add(T(TextId.StatusProblem, error));
        }

        SetIfChanged(ConnectionStatus, string.Join(" ", parts));
    }

    private void UpdateEngine(EngineStatus s)
    {
        PresentationSnapshot p = s.Snapshot;
        var b = new List<string>
        {
            p.TargetName is null ? T(TextId.PresNoTarget) : T(TextId.PresTarget, p.TargetName),
            p.Phase switch
            {
                PresentationPhase.NoPowerPoint => T(TextId.PresNoPowerPoint),
                PresentationPhase.NoTarget => T(TextId.PresChoose),
                PresentationPhase.TargetClosed => T(TextId.PresTargetClosed),
                PresentationPhase.Editing => T(TextId.PresEditing, p.Position, p.Total),
                PresentationPhase.ShowEnded => T(TextId.PresShowEnded),
                _ => T(TextId.PresShow,
                    T(p.Fullscreen ? TextId.PresFullscreen : TextId.PresWindowed),
                    p.ShowState is ShowViewState.BlackScreen or ShowViewState.WhiteScreen ? T(TextId.PresBlanked) : string.Empty,
                    p.Position, p.Total, p.Current?.SlideIndex, Math.Max(p.ClickIndex, 0), p.ReportedClickCount),
            },
        };
        if (p.Phase == PresentationPhase.SlideShow && p.PresenterView)
        {
            b.Add(T(TextId.PresPresenterView));
        }

        if (p.Phase is PresentationPhase.SlideShow or PresentationPhase.Editing)
        {
            string? next = p.NextSlide.Kind switch
            {
                NextSlideKind.Known => T(TextId.PresNextKnown, p.NextSlide.Slide?.SlideIndex),
                NextSlideKind.EndOfShow => T(TextId.PresNextEnd),
                NextSlideKind.Unknown => T(TextId.PresNextUnknown, p.NextSlide.Reason),
                _ => null,
            };
            if (next is not null)
            {
                b.Add(next);
            }
        }

        if (p.Problem is { } problem)
        {
            b.Add(T(TextId.StatusProblem, problem));
        }

        SetIfChanged(PresentationStatus, string.Join(" ", b));

        var o = new List<string>();
        if (s.Device is null)
        {
            o.Add(T(TextId.OutNoDevice));
        }

        o.Add(T(s.Mode switch
        {
            DisplayMode.Notes => TextId.OutModeNotes,
            DisplayMode.CurrentOnly => TextId.OutModeCurrentOnly,
            _ => TextId.OutModePreviews,
        }));
        if (s.Frame is { } f && f.Mode == s.Mode)
        {
            o.Add(s.Mode switch
            {
                DisplayMode.Notes => T(TextId.OutPagesNotes, f.Notes.Offset + 1, f.Notes.Count),
                DisplayMode.CurrentOnly => T(TextId.OutPagesCurrentOnly, f.Current.Offset + 1, f.Current.Count),
                _ => T(TextId.OutPagesPreviews, f.Current.Offset + 1, f.Current.Count, f.Upcoming.Offset + 1, f.Upcoming.Count),
            });
        }

        if (!string.IsNullOrEmpty(s.StatusLineText))
        {
            o.Add(T(TextId.OutStatusLine, s.StatusLineText));
        }

        if (s.Unsupported.Count > 0)
        {
            o.Add(T(TextId.OutUnsupported, string.Join(", ", s.Unsupported.Select(u => T(Describe(u))))));
        }

        if (s.HangulWithEnglishTable)
        {
            o.Add(T(TextId.OutHangulWarning));
        }

        o.Add(T(TextId.OutLatency, s.StateToRequestLatency, _host.PowerPoint.KeyToCommand.ToMessage(), _host.Output.RequestToComplete.ToMessage()));
        if (_host.Output.CompletionFallbackActive)
        {
            o.Add(T(TextId.OutCompletionFallback));
        }

        SetIfChanged(OutputStatus, string.Join(" ", o));
        SetNotesButton(s.Mode);

        SetIfChanged(TimerStatus, TimerDescription(s));
        if (s.Notice is { } notice && !ReferenceEquals(notice, _lastNotice))
        {
            _lastNotice = notice;
            ShowNotice([notice.Message], announce: IsVisible && notice.Severity != MessageSeverity.Info || IsActive);
        }
    }

    private static TextId Describe(UnsupportedAnimation u) => u switch
    {
        UnsupportedAnimation.Triggers => TextId.AnimTriggers,
        UnsupportedAnimation.UnknownTrigger => TextId.AnimUnknownTrigger,
        UnsupportedAnimation.Rewind => TextId.AnimRewind,
        UnsupportedAnimation.SubElementBuild => TextId.AnimSubElement,
        _ => TextId.AnimIncomplete,
    };

    private static string Clock(long ms)
    {
        long seconds = ms / 1000;
        return $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}";
    }

    private string TimerDescription(EngineStatus s)
    {
        TimerSnapshot t = s.Timer;
        long duration = t.DurationMs > 0 ? t.DurationMs : _host.Current.Duration.Milliseconds;
        string state = T(t.Running ? TextId.TimerRunning : t.Paused ? TextId.TimerPaused : t.Completed ? TextId.TimerCompleted : TextId.TimerNotStarted);
        var b = new List<string>
        {
            T(TextId.TimerSummary, state, Clock(t.ElapsedMs), new UiDuration(duration), Math.Floor(t.Percent).ToString(CultureInfo.InvariantCulture)),
        };
        if (s.NextMilestoneInMs is { } next)
        {
            int milestone = PresentationTimer.Milestones.First(m => m > t.Milestone);
            b.Add(T(TextId.TimerNextMilestone, milestone, Pulses(milestone), new UiClockTime(DateTime.Now.AddMilliseconds(next))));
        }
        else if (t.NeverStarted)
        {
            b.Add(T(TextId.TimerStartHint));
        }

        if (s.Device is null && (t.Running || t.Paused))
        {
            b.Add(T(TextId.TimerNoDevice));
        }

        return string.Join(" ", b);
    }

    private static void SetIfChanged(TextBox box, string text)
    {
        if (box.Text != text)
        {
            box.Text = text;
        }
    }

    // ------------------------------------------------------------------ notices

    private void ShowNotice(TextId id, bool announce, params object?[] args) => ShowNotice([new UiMessage(id, args)], announce);

    /// <summary>
    /// Shows a notice. It is kept as messages, not as text, so that it is written again in the
    /// new language when the language changes.
    /// </summary>
    private void ShowNotice(IReadOnlyList<UiMessage> messages, bool announce)
    {
        _notice = messages;
        RenderNotice();
        if (announce && IsVisible)
        {
            var peer = UIElementAutomationPeer.FromElement(NoticeText) ?? UIElementAutomationPeer.CreatePeerForElement(NoticeText);
            peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private void RenderNotice() => NoticeText.Text = string.Join(" ", _notice.Select(m => m.Render(_language)));
}

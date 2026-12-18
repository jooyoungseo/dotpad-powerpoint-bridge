using DotPadBridge.Core.Diagnostics;
using DotPadBridge.Core.Engine;
using DotPadBridge.Core.Input;
using DotPadBridge.Core.Localization;
using DotPadBridge.Core.Output;
using DotPadBridge.Core.Timing;
using DotPadBridge.Windows.Sdk;
using DotPadBridge.Windows.Threading;

namespace DotPadBridge.Windows.Device;

public enum ConnectionKind
{
    Bluetooth,
    Usb,
}

public enum TransportPhase
{
    SdkUnavailable,
    Idle,
    Scanning,
    Connecting,
    Connected,
}

public sealed record DiscoveredDevice(ConnectionKind Kind, string Name);

public sealed record TransportStatus(
    TransportPhase Phase,
    ConnectionKind? Kind,
    string? DeviceName,
    IReadOnlyList<DiscoveredDevice> Discovered,
    string? Firmware,
    string? Hardware,
    UiMessage? DisplayInfo,
    long Generation,
    UiMessage? Error,
    bool IndividualKeys,
    int DroppedLegacyEvents,
    int LineNonAcks);

/// <summary>
/// DotPad connection and output through the official SDK.
/// <list type="bullet">
/// <item>Connects only to the device the user picked; never auto-connects or reconnects, and
/// never takes over a device another program holds (a failed attempt explains that instead).</item>
/// <item>Every connection gets a generation. Output names its generation and handle; a write
/// for an older generation is refused even if it was queued before a reconnect.</item>
/// <item>A null handle (= all devices) is never used for output or vibration.</item>
/// <item>SDK callbacks never call back into the SDK; follow-up work is posted to the worker.</item>
/// </list>
/// </summary>
public sealed class DotPadTransport : IDotPadOutputDevice, IDotPadSdkEvents, IDisposable
{
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(8);

    private readonly StaWorker _worker;
    private readonly IDotPadSdk? _sdk;
    private readonly IMonotonicClock _clock;
    private readonly IBridgeLog _log;
    private readonly KeyInputArbiter _keys = new();
    private readonly object _lock = new();
    private readonly List<DiscoveredDevice> _discovered = [];
    private long _generationCounter;
    private Active? _active;
    private Pending? _pending;
    private ConnectionKind? _scanKind;
    private Timer? _scanStopTimer;
    private readonly UiMessage? _loadError;
    private UiMessage? _error;
    private string? _firmware;
    private string? _hardware;
    private UiMessage? _displayInfo;
    private long _lastCompleteAt = long.MinValue;
    private int _lineNonAcks;
    private int _loggedKeyBinaries;
    private bool _everConnected;

    /// <param name="loadError">Why the SDK is missing (when <paramref name="sdk"/> is null); stays in the status.</param>
    public DotPadTransport(StaWorker worker, IDotPadSdk? sdk, IMonotonicClock clock, IBridgeLog log, UiMessage? loadError = null)
    {
        _worker = worker;
        _sdk = sdk;
        _clock = clock;
        _log = log;
        _loadError = loadError;
        _keys.ChordCompleted += (chord, source) =>
        {
            _log.Info("keys", $"chord {DotPadKeyNames.Describe(chord)} via {source}");
            ChordCompleted?.Invoke(chord, _clock.NowMs);
        };
    }

    public TimeSpan BleConnectTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan UsbConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public event Action<TransportStatus>? StatusChanged;

    public event Action<DeviceSession>? Connected;

    /// <summary>Generation and reason (a message the window renders in its language).</summary>
    public event Action<long, UiMessage>? Lost;

    public event Action<DotPadKeys, long>? ChordCompleted;

    public bool SdkAvailable => _sdk is not null;

    public TransportStatus Status
    {
        get
        {
            lock (_lock)
            {
                TransportPhase phase = _sdk is null ? TransportPhase.SdkUnavailable
                    : _active is not null ? TransportPhase.Connected
                    : _pending is not null ? TransportPhase.Connecting
                    : _scanKind is not null ? TransportPhase.Scanning
                    : TransportPhase.Idle;
                return new TransportStatus(phase, _active?.Kind ?? _pending?.Kind ?? _scanKind, _active?.Name ?? _pending?.Name,
                    [.. _discovered], _firmware, _hardware, _displayInfo, _active?.Generation ?? 0, _error ?? _loadError,
                    _keys.IndividualMode, _keys.DroppedLegacyEvents, _lineNonAcks);
            }
        }
    }

    private void RaiseStatus()
    {
        try
        {
            StatusChanged?.Invoke(Status);
        }
        catch (Exception ex)
        {
            _log.Error("transport", "Status subscriber failed.", ex);
        }
    }

    private IDotPadSdk Sdk => _sdk ?? throw new LocalizedException(_loadError ?? new UiMessage(TextId.ConnSdkUnavailable));

    // ------------------------------------------------------------------ scanning

    public void StartScan(ConnectionKind kind)
    {
        lock (_lock)
        {
            if (_active is not null || _pending is not null)
            {
                throw new LocalizedException(new UiMessage(TextId.TransportBusyDisconnectFirst));
            }

            _discovered.Clear();
            _error = null;
            _scanKind = kind;
        }

        RaiseStatus();
        try
        {
            _worker.Invoke(() =>
            {
                if (kind == ConnectionKind.Bluetooth)
                {
                    Sdk.StartBleScan();
                }
                else
                {
                    Sdk.StartUsbScan();
                }
            }, CallTimeout);
        }
        catch (Exception ex)
        {
            lock (_lock)
            {
                _scanKind = null;
                _error = new UiMessage(TextId.TransportScanFailed, UiMessage.FromException(ex));
            }

            RaiseStatus();
            throw;
        }

        // BLE scans run until stopped; USB scans report ports right away. Bound both.
        _scanStopTimer?.Dispose();
        _scanStopTimer = new Timer(_ => StopScan(), null, kind == ConnectionKind.Bluetooth ? TimeSpan.FromSeconds(20) : TimeSpan.FromSeconds(4), Timeout.InfiniteTimeSpan);
    }

    public void StopScan()
    {
        ConnectionKind? kind;
        lock (_lock)
        {
            kind = _scanKind;
            _scanKind = null;
        }

        _scanStopTimer?.Dispose();
        _scanStopTimer = null;
        if (kind == ConnectionKind.Bluetooth && _sdk is not null)
        {
            try
            {
                _worker.Invoke(() => _sdk.StopBleScan(), CallTimeout);
            }
            catch (Exception ex)
            {
                _log.Warn("transport", $"BLE scan stop failed: {ex.Message}");
            }
        }

        RaiseStatus();
    }

    public void OnBleDeviceFound(string deviceName) => AddDiscovered(new DiscoveredDevice(ConnectionKind.Bluetooth, deviceName));

    public void OnUsbPortFound(string portName) => AddDiscovered(new DiscoveredDevice(ConnectionKind.Usb, portName));

    private void AddDiscovered(DiscoveredDevice device)
    {
        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(device.Name) || _discovered.Contains(device))
            {
                return;
            }

            _discovered.Add(device);
        }

        _log.Info("transport", $"discovered {device.Kind}: {device.Name}");
        RaiseStatus();
    }

    // ------------------------------------------------------------------ connection

    /// <summary>Connects to the device the user selected. Completion is reported by events.</summary>
    public void Connect(ConnectionKind kind, string name)
    {
        if (Status.Phase == TransportPhase.Scanning)
        {
            StopScan();
        }

        Pending pending;
        lock (_lock)
        {
            if (_active is not null || _pending is not null)
            {
                throw new LocalizedException(new UiMessage(TextId.TransportBusy));
            }

            _error = null;
            _firmware = _hardware = null;
            _displayInfo = null;
            pending = new Pending(++_generationCounter, kind, name, _clock.NowMs);
            _pending = pending;
        }

        RaiseStatus();
        TimeSpan timeout = kind == ConnectionKind.Bluetooth ? BleConnectTimeout : UsbConnectTimeout;
        pending.Timeout = new Timer(_ => FailPending(pending, new UiMessage(TextId.TransportConnectTimeout, (long)Math.Round(timeout.TotalSeconds))), null, timeout, Timeout.InfiniteTimeSpan);
        try
        {
            _worker.Invoke(() =>
            {
                if (kind == ConnectionKind.Bluetooth)
                {
                    Sdk.ConnectBle(name);
                }
                else
                {
                    Sdk.ConnectSerial(name);
                }
            }, CallTimeout);
            _log.Info("transport", $"connect requested: {kind} {name} (generation {pending.Generation})");
        }
        catch (Exception ex)
        {
            FailPending(pending, new UiMessage(TextId.TransportConnectRequestFailed, UiMessage.FromException(ex)));
        }
    }

    private void FailPending(Pending pending, UiMessage message)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(_pending, pending))
            {
                return;
            }

            _pending = null;
            _error = message;
        }

        pending.Timeout?.Dispose();
        _log.Warn("transport", message.ToString());
        RaiseStatus();
    }

    public void Disconnect()
    {
        Active? active;
        Pending? pending;
        lock (_lock)
        {
            active = _active;
            pending = _pending;
            _active = null; // output stops immediately
            _pending = null;
        }

        pending?.Timeout?.Dispose();
        if (active is not null)
        {
            _keys.Reset();
            lock (_lock)
            {
                Monitor.PulseAll(_lock);
            }

            Lost?.Invoke(active.Generation, new UiMessage(TextId.LostByUser));
            try
            {
                _worker.Invoke(() =>
                {
                    Sdk.ResetDisplay(active.Handle);
                    Sdk.ResetBrailleDisplay(active.Handle);
                    Sdk.Disconnect(active.Handle);
                }, CallTimeout);
            }
            catch (Exception ex)
            {
                _log.Warn("transport", $"Disconnect failed: {ex.Message}");
                lock (_lock)
                {
                    _error = new UiMessage(TextId.TransportDisconnectError, UiMessage.FromException(ex));
                }
            }
        }

        RaiseStatus();
    }

    public void OnMessage(nint deviceHandle, DotDataCode code, string? message)
    {
        switch (code)
        {
            case DotDataCode.Connected:
                OnConnected(deviceHandle);
                break;
            case DotDataCode.Disconnected:
                OnDisconnected(deviceHandle);
                break;
            case DotDataCode.DeviceFwVersion:
                lock (_lock)
                {
                    _firmware = message;
                }

                RaiseStatus();
                break;
            case DotDataCode.DeviceHwVersion:
                lock (_lock)
                {
                    _hardware = message;
                }

                RaiseStatus();
                break;
            case DotDataCode.ResponseDisplayLineNonAck:
                Interlocked.Increment(ref _lineNonAcks);
                break;
            case DotDataCode.CommandError:
                _log.Warn("sdk", $"COMMAND_ERROR from handle {deviceHandle}: {message}");
                break;
            default:
                if (code is not (DotDataCode.ResponseDisplayLineAck or DotDataCode.ResponseDisplayLineComplete))
                {
                    _log.Info("sdk", $"message {code} from handle {deviceHandle}");
                }

                break;
        }
    }

    private void OnConnected(nint handle)
    {
        Pending? accepted = null;
        bool retire = false;
        lock (_lock)
        {
            if (_pending is { } p && _active is null)
            {
                accepted = p;
                _pending = null;
                _active = new Active(p.Generation, handle, p.Kind, p.Name);
                _everConnected = true;
            }
            else if (_active?.Handle != handle)
            {
                retire = true; // late or unexpected connection (e.g. after a timeout)
            }
        }

        if (accepted is not null)
        {
            accepted.Timeout?.Dispose();
            _worker.Post(() => FinishConnect(accepted.Generation));
        }
        else if (retire && handle != 0)
        {
            _log.Warn("transport", $"Late CONNECTED for handle {handle}; disconnecting it.");
            _worker.Post(() =>
            {
                try
                {
                    _sdk?.Disconnect(handle);
                }
                catch (Exception ex)
                {
                    _log.Warn("transport", $"Retired handle disconnect failed: {ex.Message}");
                }
            });
        }
    }

    private void FinishConnect(long generation)
    {
        Active? active;
        lock (_lock)
        {
            active = _active?.Generation == generation ? _active : null;
        }

        if (active is null)
        {
            return;
        }

        UiMessage info;
        if (Sdk.TryGetDisplayInfo(active.Handle, out int width, out int height, out int braille))
        {
            info = new UiMessage(TextId.TransportDisplayInfo, width, height, braille);
            bool graphicOk = (width == 30 && height == 10) || (width == 60 && height == 40);
            bool unknown = width == 0 && height == 0;
            if (!graphicOk && !unknown)
            {
                lock (_lock)
                {
                    _error = new UiMessage(TextId.TransportUnsupportedDevice, info);
                }

                RaiseStatus();
                Disconnect();
                return;
            }

            if (unknown)
            {
                info = new UiMessage(TextId.TransportDisplayInfoAssumed, info);
            }
        }
        else
        {
            info = new UiMessage(TextId.TransportDisplayInfoUnread);
        }

        lock (_lock)
        {
            _displayInfo = info;
        }

        try
        {
            Sdk.RequestFirmwareVersion(active.Handle);
            Sdk.RequestHardwareVersion(active.Handle);
        }
        catch (Exception ex)
        {
            _log.Warn("transport", $"Version request failed: {ex.Message}");
        }

        _keys.Reset();
        _log.Info("transport", $"connected generation {generation}: {active.Kind} {active.Name} ({info})");
        RaiseStatus();
        Connected?.Invoke(new DeviceSession(generation, active.Name, active.Kind == ConnectionKind.Bluetooth ? "Bluetooth" : "USB"));
    }

    private void OnDisconnected(nint handle)
    {
        Active? lost = null;
        Pending? failed = null;
        lock (_lock)
        {
            if (_active is { } a && a.Handle == handle)
            {
                lost = a;
                _active = null;
                Monitor.PulseAll(_lock);
            }
            else if (_pending is { } p)
            {
                failed = p;
            }
        }

        if (lost is not null)
        {
            _keys.Reset();
            _log.Warn("transport", $"device disconnected (generation {lost.Generation})");
            Lost?.Invoke(lost.Generation, new UiMessage(TextId.LostDevice));
            lock (_lock)
            {
                _error = new UiMessage(TextId.TransportLost);
            }

            RaiseStatus();
        }
        else if (failed is not null)
        {
            FailPending(failed, new UiMessage(TextId.TransportRefused));
        }
    }

    // ------------------------------------------------------------------ keys

    private static DotPadKeys Map(DotPadSdkKey key) => key switch
    {
        DotPadSdkKey.Function1 => DotPadKeys.F1,
        DotPadSdkKey.Function2 => DotPadKeys.F2,
        DotPadSdkKey.Function3 => DotPadKeys.F3,
        DotPadSdkKey.Function4 => DotPadKeys.F4,
        DotPadSdkKey.PanningLeft => DotPadKeys.PanLeft,
        DotPadSdkKey.PanningRight => DotPadKeys.PanRight,
        _ => DotPadKeys.None,
    };

    public static DotPadKeys? MapLegacy(DotKeyCode code) => code switch
    {
        DotKeyCode.Function1 => DotPadKeys.F1,
        DotKeyCode.Function2 => DotPadKeys.F2,
        DotKeyCode.Function3 => DotPadKeys.F3,
        DotKeyCode.Function4 => DotPadKeys.F4,
        DotKeyCode.Function12 => DotPadKeys.F1 | DotPadKeys.F2,
        DotKeyCode.Function13 => DotPadKeys.F1 | DotPadKeys.F3,
        DotKeyCode.Function14 => DotPadKeys.F1 | DotPadKeys.F4,
        DotKeyCode.Function23 => KeyActionMapper.PreviewLayoutChord,
        DotKeyCode.Function24 => DotPadKeys.F2 | DotPadKeys.F4,
        DotKeyCode.Function34 => DotPadKeys.F3 | DotPadKeys.F4,
        DotKeyCode.PanningAll => DotPadKeys.PanLeft | DotPadKeys.PanRight,
        DotKeyCode.PanningLeft => DotPadKeys.PanLeft,
        DotKeyCode.PanningRight => DotPadKeys.PanRight,
        DotKeyCode.LeftPanningFunction1 => DotPadKeys.PanLeft | DotPadKeys.F1,
        DotKeyCode.RightPanningFunction4 => DotPadKeys.PanRight | DotPadKeys.F4,
        _ => null, // DOT_KEY_CODE_ELSE: not defined in the legacy enum
    };

    private bool IsActiveHandle(nint handle)
    {
        lock (_lock)
        {
            return _active is { } a && a.Handle == handle;
        }
    }

    private void LogKeyBinary(string kind, DotPadSdkKey key, string? binary)
    {
        // Key-state strings are not content; log the first ones to support hardware validation.
        if (Interlocked.Increment(ref _loggedKeyBinaries) <= 40)
        {
            _log.Info("keys", $"{kind} {key} binary='{binary}'");
        }
    }

    public void OnKeyDown(nint deviceHandle, DotPadSdkKey key, string? keyBinary)
    {
        if (!IsActiveHandle(deviceHandle))
        {
            return;
        }

        LogKeyBinary("down", key, keyBinary);
        _keys.OnKeyDown(Map(key), _clock.NowMs);
    }

    public void OnKeyUp(nint deviceHandle, DotPadSdkKey key, string? keyBinary)
    {
        if (!IsActiveHandle(deviceHandle))
        {
            return;
        }

        LogKeyBinary("up", key, keyBinary);
        _keys.OnKeyUp(Map(key), _clock.NowMs);
    }

    public void OnLegacyKey(nint deviceHandle, DotKeyCode code, string? message)
    {
        if (!IsActiveHandle(deviceHandle))
        {
            return;
        }

        _log.Info("keys", $"legacy {code}");
        _keys.OnLegacy(MapLegacy(code));
    }

    public void OnDisplayComplete(nint deviceHandle)
    {
        lock (_lock)
        {
            if (_active is { } a && a.Handle == deviceHandle)
            {
                _lastCompleteAt = _clock.NowMs;
                Monitor.PulseAll(_lock);
            }
        }
    }

    // ------------------------------------------------------------------ output

    private Active? Current(long generation)
    {
        lock (_lock)
        {
            return _active is { } a && a.Generation == generation ? a : null;
        }
    }

    private bool Run(long generation, Func<IDotPadSdk, nint, bool> call)
    {
        if (Current(generation) is null)
        {
            return false;
        }

        return _worker.Invoke(() =>
        {
            // Re-check on the worker: a reconnect between queueing and running must not leak.
            Active? active = Current(generation);
            return active is not null && call(Sdk, active.Handle);
        }, CallTimeout);
    }

    public bool WriteGraphic(long generation, byte[] graphic) => Run(generation, (sdk, handle) => sdk.DisplayData(handle, graphic));

    public bool WriteStatus(long generation, byte[] deviceCells) => Run(generation, (sdk, handle) => sdk.BrailleDisplayData(handle, deviceCells));

    public bool Vibrate(long generation, VibrationPattern pattern) =>
        Run(generation, (sdk, handle) => sdk.RequestVibrator(handle, pattern.OnMs, pattern.OffMs, pattern.Count));

    public bool WaitDisplayComplete(long generation, long sinceMs, TimeSpan timeout)
    {
        long deadline = _clock.NowMs + (long)timeout.TotalMilliseconds;
        lock (_lock)
        {
            while (_lastCompleteAt < sinceMs && _active?.Generation == generation)
            {
                long remaining = deadline - _clock.NowMs;
                if (remaining <= 0)
                {
                    return false;
                }

                Monitor.Wait(_lock, TimeSpan.FromMilliseconds(remaining));
            }

            return _lastCompleteAt >= sinceMs && _active?.Generation == generation;
        }
    }

    // ------------------------------------------------------------------ shutdown

    /// <summary>
    /// Vendor order: disconnect, then FreeLibrary. The DLL is freed only if no device was
    /// connected in this session (verified device-free load/unload/reload); after a real
    /// connection the SDK may still own background threads, so the DLL is left to process exit.
    /// </summary>
    public void Dispose()
    {
        try
        {
            StopScan();
            Disconnect();
            if (_sdk is not null)
            {
                _worker.Invoke(() => _sdk.DisconnectAllOwnedByThisProcess(), CallTimeout);
                if (!_everConnected)
                {
                    _worker.Invoke(() => _sdk.Unload(), CallTimeout);
                }
            }
        }
        catch (Exception ex)
        {
            _log.Warn("transport", $"Shutdown: {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(DotPadSdkLibrary.EventSink, this))
            {
                DotPadSdkLibrary.EventSink = null;
            }
        }
    }

    private sealed record Active(long Generation, nint Handle, ConnectionKind Kind, string Name);

    private sealed record Pending(long Generation, ConnectionKind Kind, string Name, long StartedAt)
    {
        public Timer? Timeout { get; set; }
    }
}

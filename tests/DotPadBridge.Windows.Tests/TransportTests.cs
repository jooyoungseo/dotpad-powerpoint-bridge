using System.Collections.Concurrent;
using DotPadBridge.Core.Diagnostics;
using DotPadBridge.Core.Engine;
using DotPadBridge.Core.Input;
using DotPadBridge.Core.Localization;
using DotPadBridge.Core.Output;
using DotPadBridge.Core.Timing;
using DotPadBridge.Windows.Device;
using DotPadBridge.Windows.Sdk;
using DotPadBridge.Windows.Threading;

namespace DotPadBridge.Windows.Tests;

/// <summary>Records SDK calls; never touches hardware.</summary>
public sealed class FakeSdk : IDotPadSdk
{
    public ConcurrentQueue<string> Calls { get; } = new();

    public (int W, int H, int B) DisplayInfo { get; set; } = (30, 10, 20);

    private void Log(string call, nint handle = -1)
    {
        if (handle == 0)
        {
            throw new InvalidOperationException("null handle would broadcast to every device");
        }

        Calls.Enqueue(handle == -1 ? call : $"{call}:{handle}");
    }

    public void StartBleScan() => Log("ble-scan");
    public void StopBleScan() => Log("ble-stop");
    public void StartUsbScan() => Log("usb-scan");
    public void ConnectBle(string deviceName) => Log("connect-ble:" + deviceName);
    public void ConnectSerial(string portName) => Log("connect-serial:" + portName);
    public bool Disconnect(nint deviceHandle) { Log("disconnect", deviceHandle); return true; }
    public bool DisconnectAllOwnedByThisProcess() { Log("disconnect-all"); return true; }

    public bool TryGetDisplayInfo(nint deviceHandle, out int width, out int height, out int braille)
    {
        Log("info", deviceHandle);
        (width, height, braille) = DisplayInfo;
        return true;
    }

    public bool RequestFirmwareVersion(nint deviceHandle) { Log("fw", deviceHandle); return true; }
    public bool RequestHardwareVersion(nint deviceHandle) { Log("hw", deviceHandle); return true; }
    public bool DisplayData(nint deviceHandle, ReadOnlySpan<byte> graphicCells) { Log("display", deviceHandle); return true; }
    public bool BrailleDisplayData(nint deviceHandle, ReadOnlySpan<byte> brailleCells) { Log("braille", deviceHandle); return true; }
    public bool ResetDisplay(nint deviceHandle) { Log("reset", deviceHandle); return true; }
    public bool ResetBrailleDisplay(nint deviceHandle) { Log("reset-braille", deviceHandle); return true; }
    public bool RequestVibrator(nint deviceHandle, int onMs, int offMs, int repeatCount) { Log($"vibrate({onMs},{offMs},{repeatCount})", deviceHandle); return true; }
    public void Unload() => Log("unload");
}

public sealed class TransportFixture : IDisposable
{
    public StaWorker Worker { get; } = new("test-transport");

    public void Dispose() => Worker.Dispose();
}

public class TransportTests : IClassFixture<TransportFixture>
{
    private readonly TransportFixture _fixture;

    public TransportTests(TransportFixture fixture) => _fixture = fixture;

    private static async Task Until(Func<bool> condition, int timeoutMs = 3000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition() && DateTime.UtcNow < until)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private (DotPadTransport Transport, FakeSdk Sdk, List<DeviceSession> Sessions, List<(long Generation, UiMessage Reason)> Lost) Create(TimeSpan? timeout = null)
    {
        var sdk = new FakeSdk();
        var transport = new DotPadTransport(_fixture.Worker, sdk, SystemMonotonicClock.Instance, NullLog.Instance)
        {
            BleConnectTimeout = timeout ?? TimeSpan.FromSeconds(30),
            UsbConnectTimeout = timeout ?? TimeSpan.FromSeconds(15),
        };
        var sessions = new List<DeviceSession>();
        var lost = new List<(long Generation, UiMessage Reason)>();
        transport.Connected += s => { lock (sessions) { sessions.Add(s); } };
        transport.Lost += (g, r) => { lock (lost) { lost.Add((g, r)); } };
        return (transport, sdk, sessions, lost);
    }

    [Fact]
    public async Task Connects_only_to_the_selected_device_and_takes_the_handle_from_the_connected_callback()
    {
        var (t, sdk, sessions, _) = Create();
        t.Connect(ConnectionKind.Bluetooth, "DotPad320-ABCD");
        Assert.Contains("connect-ble:DotPad320-ABCD", sdk.Calls);
        Assert.Equal(TransportPhase.Connecting, t.Status.Phase);
        t.OnMessage(0x1234, DotDataCode.Connected, null);
        await Until(() => sessions.Count == 1);
        Assert.Equal(TransportPhase.Connected, t.Status.Phase);
        Assert.Contains("info:4660", sdk.Calls);
        Assert.True(t.WriteGraphic(sessions[0].Generation, new byte[300]));
        Assert.True(t.Vibrate(sessions[0].Generation, VibrationPattern.NoNotes));
        Assert.Contains("display:4660", sdk.Calls);
        Assert.Contains("vibrate(70,50,2):4660", sdk.Calls);
    }

    [Fact]
    public async Task Writes_for_an_old_generation_are_refused_after_a_reconnect()
    {
        var (t, sdk, sessions, lost) = Create();
        t.Connect(ConnectionKind.Usb, "COM7");
        t.OnMessage(0x10, DotDataCode.Connected, null);
        await Until(() => sessions.Count == 1);
        long first = sessions[0].Generation;
        t.OnMessage(0x10, DotDataCode.Disconnected, null);
        await Until(() => lost.Count == 1);
        Assert.False(t.WriteGraphic(first, new byte[300]));
        t.Connect(ConnectionKind.Usb, "COM7");
        t.OnMessage(0x20, DotDataCode.Connected, null);
        await Until(() => sessions.Count == 2);
        Assert.NotEqual(first, sessions[1].Generation);
        Assert.False(t.WriteStatus(first, new byte[20]));
        Assert.True(t.WriteStatus(sessions[1].Generation, new byte[20]));
        Assert.DoesNotContain("braille:16", sdk.Calls); // nothing reached the old handle 0x10
    }

    [Fact]
    public async Task A_late_connection_after_timeout_is_disconnected_not_adopted()
    {
        var (t, sdk, sessions, _) = Create(TimeSpan.FromMilliseconds(100));
        t.Connect(ConnectionKind.Bluetooth, "DotPad320-LATE");
        await Until(() => t.Status.Phase == TransportPhase.Idle);
        Assert.Equal(TextId.TransportConnectTimeout, t.Status.Error?.Id);
        t.OnMessage(0x99, DotDataCode.Connected, null);
        await Until(() => sdk.Calls.Contains("disconnect:153"));
        Assert.Empty(sessions);
    }

    [Fact]
    public async Task Keys_from_other_handles_are_ignored_and_chords_come_from_individual_events()
    {
        var (t, _, sessions, _) = Create();
        var chords = new List<DotPadKeys>();
        t.ChordCompleted += (c, _) => { lock (chords) { chords.Add(c); } };
        t.Connect(ConnectionKind.Bluetooth, "DotPad320-KEYS");
        t.OnMessage(0x42, DotDataCode.Connected, null);
        await Until(() => sessions.Count == 1);
        t.OnKeyDown(0x77, DotPadSdkKey.Function3, "0010"); // another device
        t.OnKeyUp(0x77, DotPadSdkKey.Function3, "0000");
        t.OnKeyDown(0x42, DotPadSdkKey.PanningLeft, null);
        t.OnKeyDown(0x42, DotPadSdkKey.Function1, null);
        t.OnKeyDown(0x42, DotPadSdkKey.Function3, null);
        t.OnKeyDown(0x42, DotPadSdkKey.Function4, null);
        t.OnLegacyKey(0x42, DotKeyCode.Else, null); // legacy enum cannot express it
        foreach (var k in new[] { DotPadSdkKey.Function3, DotPadSdkKey.PanningLeft, DotPadSdkKey.Function4, DotPadSdkKey.Function1 })
        {
            t.OnKeyUp(0x42, k, null);
        }

        Assert.Equal([KeyActionMapper.TimerChord], chords);
        chords.Clear();
        t.OnKeyDown(0x42, DotPadSdkKey.Function3, null);
        t.OnKeyDown(0x42, DotPadSdkKey.Function2, null);
        t.OnLegacyKey(0x42, DotKeyCode.Function23, null);
        t.OnKeyUp(0x42, DotPadSdkKey.Function2, null);
        Assert.Empty(chords);
        t.OnKeyUp(0x42, DotPadSdkKey.Function3, null);
        Assert.Equal([KeyActionMapper.PreviewLayoutChord], chords);
    }

    [Fact]
    public async Task Devices_with_other_geometry_are_rejected_and_disconnected()
    {
        var (t, sdk, sessions, _) = Create();
        sdk.DisplayInfo = (20, 15, 0);
        t.Connect(ConnectionKind.Usb, "COM3");
        t.OnMessage(0x55, DotDataCode.Connected, null);
        await Until(() => sdk.Calls.Contains("disconnect:85"));
        Assert.Empty(sessions);
        // The window shows this in its own language, so the transport reports a key, not a sentence.
        Assert.Equal(TextId.TransportUnsupportedDevice, t.Status.Error?.Id);
        Assert.Equal(new UiMessage(TextId.TransportDisplayInfo, 20, 15, 0), t.Status.Error?.Args[0]);
        Assert.Contains("DotPad X", t.Status.Error!.Render(UiLanguage.English), StringComparison.Ordinal);
        Assert.Contains("지원하지 않습니다", t.Status.Error.Render(UiLanguage.Korean), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dropped_connection_reports_its_reason_and_the_display_size_as_messages()
    {
        var (t, _, sessions, lost) = Create();
        t.Connect(ConnectionKind.Bluetooth, "DotPad320-DROP");
        t.OnMessage(0x31, DotDataCode.Connected, null);
        await Until(() => sessions.Count == 1);
        Assert.Equal(new UiMessage(TextId.TransportDisplayInfo, 30, 10, 20), t.Status.DisplayInfo);
        Assert.Null(t.Status.Error);

        t.OnMessage(0x31, DotDataCode.Disconnected, null);
        await Until(() => lost.Count == 1);
        Assert.Equal(new UiMessage(TextId.LostDevice), lost[0].Reason);
        Assert.Equal(TextId.TransportLost, t.Status.Error?.Id);

        t.Connect(ConnectionKind.Bluetooth, "DotPad320-DROP");
        t.OnMessage(0x32, DotDataCode.Connected, null);
        await Until(() => sessions.Count == 2);
        t.Disconnect();
        await Until(() => lost.Count == 2);
        Assert.Equal(new UiMessage(TextId.LostByUser), lost[1].Reason);
    }

    [Fact]
    public void A_second_connection_attempt_is_refused_with_a_translatable_error()
    {
        var (t, _, _, _) = Create();
        t.Connect(ConnectionKind.Usb, "COM9");
        var connect = Assert.ThrowsAny<Exception>(() => t.Connect(ConnectionKind.Usb, "COM9"));
        Assert.Equal(TextId.TransportBusy, Assert.IsAssignableFrom<ILocalizedError>(connect).UiMessage.Id);
        var scan = Assert.ThrowsAny<Exception>(() => t.StartScan(ConnectionKind.Usb));
        Assert.Equal(TextId.TransportBusyDisconnectFirst, Assert.IsAssignableFrom<ILocalizedError>(scan).UiMessage.Id);
    }

    [Fact]
    public void Without_the_sdk_the_load_error_is_the_status_and_the_reason_a_call_fails()
    {
        var load = new UiMessage(TextId.NativeCompanionMissing, "MeCab.dll");
        var t = new DotPadTransport(_fixture.Worker, null, SystemMonotonicClock.Instance, NullLog.Instance, load);
        Assert.Equal(TransportPhase.SdkUnavailable, t.Status.Phase);
        Assert.Equal(load, t.Status.Error);
        var ex = Assert.ThrowsAny<Exception>(() => t.StartScan(ConnectionKind.Bluetooth));
        Assert.Equal(load, Assert.IsAssignableFrom<ILocalizedError>(ex).UiMessage);
    }

    [Fact]
    public void A_worker_call_that_takes_too_long_reports_a_translatable_timeout()
    {
        using var worker = new StaWorker("slow-worker");
        var ex = Assert.Throws<WorkerTimeoutException>(() => worker.Invoke(() => Thread.Sleep(400), TimeSpan.FromMilliseconds(50)));
        Assert.IsAssignableFrom<TimeoutException>(ex);
        Assert.Equal(TextId.WorkerTimeout, ex.UiMessage.Id);
        Assert.Equal("slow-worker", ex.UiMessage.Args[0]);
        Assert.Contains("slow-worker", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(DotKeyCode.Function12, DotPadKeys.F1 | DotPadKeys.F2)]
    [InlineData(DotKeyCode.Function23, DotPadKeys.F2 | DotPadKeys.F3)]
    [InlineData(DotKeyCode.Function34, DotPadKeys.F3 | DotPadKeys.F4)]
    [InlineData(DotKeyCode.PanningLeft, DotPadKeys.PanLeft)]
    [InlineData(DotKeyCode.LeftPanningFunction1, DotPadKeys.PanLeft | DotPadKeys.F1)]
    public void Legacy_codes_map_to_key_sets(DotKeyCode code, DotPadKeys keys)
    {
        Assert.Equal(keys, DotPadTransport.MapLegacy(code));
    }

    [Fact]
    public void Legacy_else_has_no_mapping()
    {
        Assert.Null(DotPadTransport.MapLegacy(DotKeyCode.Else));
    }
}

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DotPadBridge.Core.Localization;

namespace DotPadBridge.Windows.Sdk;

/// <summary>
/// Exact binding of DotPadSDK-3.0.2.dll (x64), loaded at run time like the
/// vendor sample (LoadLibrary + GetProcAddress, every export checked).
/// <para>
/// FFI decisions (see docs/조사-및-설계.md):
/// <list type="bullet">
/// <item>Functions have no explicit calling convention in DotSDKAPI.h (cdecl on x86;
/// x64 has one convention). Callbacks are declared CALLBACK = __stdcall.</item>
/// <item>C++ <c>bool</c> is one byte: read as <see cref="byte"/>, never as 4-byte BOOL.</item>
/// <item><c>size_t</c> is <see cref="nuint"/>; <c>wchar_t*</c> is UTF-16; enums are int.</item>
/// <item>DOT_PAD_CONNECT_BLE/SERIAL are declared <c>void</c> in the 3.0.2 header even though
/// older prose says they return a handle; the handle is taken from the CONNECTED callback.</item>
/// <item>Callbacks are static <see cref="UnmanagedCallersOnlyAttribute"/> functions: there
/// is no delegate for the GC to collect, and every callback catches all exceptions so
/// nothing crosses the native boundary.</item>
/// <item>A null device handle means "all devices" to the SDK. This wrapper rejects null
/// handles for output and vibration so nothing is broadcast by accident.</item>
/// </list>
/// The SDK keeps process-wide state, so this type is a process singleton. Call it from
/// one thread only (the bridge's native worker); callbacks may arrive on any thread.
/// </para>
/// </summary>
public sealed unsafe class DotPadSdkLibrary : IDotPadSdk
{
    public const string SdkVersion = "3.0.2";
    public const string DllFileName = "DotPadSDK-" + SdkVersion + ".dll";

    /// <summary>Exports that must exist (all 28 declared in DotSDKAPI.h 3.0.2).</summary>
    public static readonly IReadOnlyList<string> RequiredExports =
    [
        "DOT_PAD_CONNECT_BLE", "DOT_PAD_CONNECT_SERIAL", "DOT_PAD_DISCONNECT",
        "DOT_PAD_GET_CONNECTED_DEVICE_COUNT", "DOT_PAD_GET_CONNECTED_DEVICE_HANDLE",
        "DOT_PAD_GET_DEVICE_NAME", "DOT_PAD_GET_FW_VERSION", "DOT_PAD_GET_HW_VERSION",
        "DOT_PAD_BLE_SCAN", "DOT_PAD_BLE_SCAN_STOP", "DOT_PAD_USB_SCAN",
        "DOT_PAD_DISPLAY_FILE", "DOT_PAD_DISPLAY_DATA", "DOT_PAD_RESET_DISPLAY",
        "DOT_PAD_BRAILLE_DISPLAY", "DOT_PAD_BRAILLE_DISPLAY_DATA", "DOT_PAD_BRAILLE_ASCII_DISPLAY",
        "DOT_PAD_RESET_BRAILLE_DISPLAY", "DOT_PAD_TRANSLATE_TEXT", "DOT_PAD_SET_LANGUAGE",
        "DOT_PAD_SET_ENGLISH_GRADE_IF_KOREAN", "DOT_PAD_GET_DISPLAY_INFO",
        "DOT_PAD_REGISTER_KEY_CALLBACK", "DOT_PAD_REGISTER_MESSAGE_CALLBACK",
        "DOT_PAD_REGISTER_DISPLAY_CALLBACK", "DOT_PAD_REGISTER_KEY_DOWN_CALLBACK",
        "DOT_PAD_REGISTER_KEY_UP_CALLBACK", "DOT_PAD_REQUEST_VIBRATOR",
    ];

    private static readonly object s_loadLock = new();
    private static DotPadSdkLibrary? s_instance;
    private static volatile IDotPadSdkEvents? s_sink;
    private static volatile bool s_callbacksEnabled;
    private static Action<string, Exception>? s_faultReporter;

    // DOT_PAD_TRANSLATE_TEXT result slot (calls are serialized by s_translateGate).
    private static readonly object s_translateGate = new();
    private static readonly object s_translateLock = new();
    private static long s_translateRequest;
    private static long s_translateResultRequest;
    private static byte[]? s_translateData;
    private static int s_translateCallbackThread;
    private static bool s_translateTimedOut;

    private nint _module;

    private delegate* unmanaged[Cdecl]<char*, void> _connectBle;
    private delegate* unmanaged[Cdecl]<char*, void> _connectSerial;
    private delegate* unmanaged[Cdecl]<void*, byte> _disconnect;
    private delegate* unmanaged[Cdecl]<int> _getConnectedDeviceCount;
    private delegate* unmanaged[Cdecl]<int, void**, byte> _getConnectedDeviceHandle;
    private delegate* unmanaged[Cdecl]<void*, byte> _getDeviceName;
    private delegate* unmanaged[Cdecl]<void*, byte> _getFwVersion;
    private delegate* unmanaged[Cdecl]<void*, byte> _getHwVersion;
    private delegate* unmanaged[Cdecl]<delegate* unmanaged[Stdcall]<char*, void>, void> _bleScan;
    private delegate* unmanaged[Cdecl]<void> _bleScanStop;
    private delegate* unmanaged[Cdecl]<delegate* unmanaged[Stdcall]<char*, void>, void> _usbScan;
    private delegate* unmanaged[Cdecl]<byte*, int, void*, byte> _displayData;
    private delegate* unmanaged[Cdecl]<void*, byte> _resetDisplay;
    private delegate* unmanaged[Cdecl]<byte*, nuint, void*, byte> _brailleDisplayData;
    private delegate* unmanaged[Cdecl]<void*, byte> _resetBrailleDisplay;
    private delegate* unmanaged[Cdecl]<char*, int, delegate* unmanaged[Stdcall]<byte*, nuint, void>, byte> _translateText;
    private delegate* unmanaged[Cdecl]<int, int, void> _setLanguage;
    private delegate* unmanaged[Cdecl]<int, void> _setEnglishGradeIfKorean;
    private delegate* unmanaged[Cdecl]<void*, int*, int*, int*, byte> _getDisplayInfo;
    private delegate* unmanaged[Cdecl]<delegate* unmanaged[Stdcall]<void*, int, byte*, void>, void> _registerKeyCallback;
    private delegate* unmanaged[Cdecl]<delegate* unmanaged[Stdcall]<void*, int, byte*, void>, void> _registerMessageCallback;
    private delegate* unmanaged[Cdecl]<delegate* unmanaged[Stdcall]<void*, void>, void> _registerDisplayCallback;
    private delegate* unmanaged[Cdecl]<delegate* unmanaged[Stdcall]<void*, int, byte*, void>, void> _registerKeyDownCallback;
    private delegate* unmanaged[Cdecl]<delegate* unmanaged[Stdcall]<void*, int, byte*, void>, void> _registerKeyUpCallback;
    private delegate* unmanaged[Cdecl]<void*, int, int, int, byte> _requestVibrator;

    private DotPadSdkLibrary(nint module, string path)
    {
        _module = module;
        LoadedPath = path;
    }

    public string LoadedPath { get; }

    public bool IsLoaded => _module != 0;

    /// <summary>The currently loaded instance, if any.</summary>
    public static DotPadSdkLibrary? Current => s_instance;

    /// <summary>Receiver for SDK callbacks. Set before connecting.</summary>
    public static IDotPadSdkEvents? EventSink
    {
        get => s_sink;
        set => s_sink = value;
    }

    /// <summary>Optional reporter for exceptions caught inside callbacks.</summary>
    public static Action<string, Exception>? FaultReporter
    {
        get => s_faultReporter;
        set => s_faultReporter = value;
    }

    /// <summary>
    /// Loads the SDK from <paramref name="directory"/> (normally the application folder,
    /// where TTBEngine.dll, MeCab.dll, liblouis.dll, mecabrc and tables/ must also be),
    /// resolves all exports and registers the callbacks once.
    /// </summary>
    public static DotPadSdkLibrary Load(string directory)
    {
        lock (s_loadLock)
        {
            if (s_instance is { IsLoaded: true } existing)
            {
                return existing;
            }

            string path = Path.GetFullPath(Path.Combine(directory, DllFileName));
            if (!File.Exists(path))
            {
                throw new DotPadSdkLoadException(new UiMessage(TextId.NativeFileMissing, DllFileName, path));
            }

            foreach (string companion in new[] { "TTBEngine.dll", "MeCab.dll", "liblouis.dll" })
            {
                if (!File.Exists(Path.Combine(directory, companion)))
                {
                    throw new DotPadSdkLoadException(new UiMessage(TextId.NativeCompanionMissing, companion));
                }
            }

            nint module;
            try
            {
                module = NativeLibrary.Load(path);
            }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException)
            {
                throw new DotPadSdkLoadException(NativeRuntimeCheck.DescribeLoadFailure(DllFileName, ex), ex);
            }

            var library = new DotPadSdkLibrary(module, path);
            try
            {
                library.ResolveExports();
                library.RegisterCallbacks();
            }
            catch
            {
                NativeLibrary.Free(module);
                throw;
            }

            s_instance = library;
            s_callbacksEnabled = true;
            return library;
        }
    }

    private nint Export(string name)
    {
        if (!NativeLibrary.TryGetExport(_module, name, out nint address) || address == 0)
        {
            throw new DotPadSdkLoadException(new UiMessage(TextId.NativeExportMissingSdk, DllFileName, name, SdkVersion));
        }

        return address;
    }

    private void ResolveExports()
    {
        _connectBle = (delegate* unmanaged[Cdecl]<char*, void>)Export("DOT_PAD_CONNECT_BLE");
        _connectSerial = (delegate* unmanaged[Cdecl]<char*, void>)Export("DOT_PAD_CONNECT_SERIAL");
        _disconnect = (delegate* unmanaged[Cdecl]<void*, byte>)Export("DOT_PAD_DISCONNECT");
        _getConnectedDeviceCount = (delegate* unmanaged[Cdecl]<int>)Export("DOT_PAD_GET_CONNECTED_DEVICE_COUNT");
        _getConnectedDeviceHandle = (delegate* unmanaged[Cdecl]<int, void**, byte>)Export("DOT_PAD_GET_CONNECTED_DEVICE_HANDLE");
        _getDeviceName = (delegate* unmanaged[Cdecl]<void*, byte>)Export("DOT_PAD_GET_DEVICE_NAME");
        _getFwVersion = (delegate* unmanaged[Cdecl]<void*, byte>)Export("DOT_PAD_GET_FW_VERSION");
        _getHwVersion = (delegate* unmanaged[Cdecl]<void*, byte>)Export("DOT_PAD_GET_HW_VERSION");
        _bleScan = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Stdcall]<char*, void>, void>)Export("DOT_PAD_BLE_SCAN");
        _bleScanStop = (delegate* unmanaged[Cdecl]<void>)Export("DOT_PAD_BLE_SCAN_STOP");
        _usbScan = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Stdcall]<char*, void>, void>)Export("DOT_PAD_USB_SCAN");
        _ = Export("DOT_PAD_DISPLAY_FILE");
        _displayData = (delegate* unmanaged[Cdecl]<byte*, int, void*, byte>)Export("DOT_PAD_DISPLAY_DATA");
        _resetDisplay = (delegate* unmanaged[Cdecl]<void*, byte>)Export("DOT_PAD_RESET_DISPLAY");
        _ = Export("DOT_PAD_BRAILLE_DISPLAY");
        _brailleDisplayData = (delegate* unmanaged[Cdecl]<byte*, nuint, void*, byte>)Export("DOT_PAD_BRAILLE_DISPLAY_DATA");
        _ = Export("DOT_PAD_BRAILLE_ASCII_DISPLAY");
        _resetBrailleDisplay = (delegate* unmanaged[Cdecl]<void*, byte>)Export("DOT_PAD_RESET_BRAILLE_DISPLAY");
        _translateText = (delegate* unmanaged[Cdecl]<char*, int, delegate* unmanaged[Stdcall]<byte*, nuint, void>, byte>)Export("DOT_PAD_TRANSLATE_TEXT");
        _setLanguage = (delegate* unmanaged[Cdecl]<int, int, void>)Export("DOT_PAD_SET_LANGUAGE");
        _setEnglishGradeIfKorean = (delegate* unmanaged[Cdecl]<int, void>)Export("DOT_PAD_SET_ENGLISH_GRADE_IF_KOREAN");
        _getDisplayInfo = (delegate* unmanaged[Cdecl]<void*, int*, int*, int*, byte>)Export("DOT_PAD_GET_DISPLAY_INFO");
        _registerKeyCallback = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Stdcall]<void*, int, byte*, void>, void>)Export("DOT_PAD_REGISTER_KEY_CALLBACK");
        _registerMessageCallback = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Stdcall]<void*, int, byte*, void>, void>)Export("DOT_PAD_REGISTER_MESSAGE_CALLBACK");
        _registerDisplayCallback = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Stdcall]<void*, void>, void>)Export("DOT_PAD_REGISTER_DISPLAY_CALLBACK");
        _registerKeyDownCallback = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Stdcall]<void*, int, byte*, void>, void>)Export("DOT_PAD_REGISTER_KEY_DOWN_CALLBACK");
        _registerKeyUpCallback = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Stdcall]<void*, int, byte*, void>, void>)Export("DOT_PAD_REGISTER_KEY_UP_CALLBACK");
        _requestVibrator = (delegate* unmanaged[Cdecl]<void*, int, int, int, byte>)Export("DOT_PAD_REQUEST_VIBRATOR");
    }

    private void RegisterCallbacks()
    {
        _registerMessageCallback(&OnMessageCallback);
        _registerKeyCallback(&OnLegacyKeyCallback);
        _registerKeyDownCallback(&OnKeyDownCallback);
        _registerKeyUpCallback(&OnKeyUpCallback);
        _registerDisplayCallback(&OnDisplayCallback);
    }

    private void EnsureLoaded()
    {
        if (_module == 0)
        {
            throw new ObjectDisposedException(nameof(DotPadSdkLibrary), "The DotPad SDK has been unloaded.");
        }
    }

    private static void RequireHandle(nint deviceHandle)
    {
        if (deviceHandle == 0)
        {
            // A null handle would address every connected device.
            throw new ArgumentException("A device handle is required. The null handle (all devices) is never used.", nameof(deviceHandle));
        }
    }

    // ---------------------------------------------------------------- connection

    public void ConnectBle(string deviceName)
    {
        EnsureLoaded();
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceName);
        fixed (char* p = deviceName)
        {
            _connectBle(p);
        }
    }

    public void ConnectSerial(string portName)
    {
        EnsureLoaded();
        ArgumentException.ThrowIfNullOrWhiteSpace(portName);
        fixed (char* p = portName)
        {
            _connectSerial(p);
        }
    }

    /// <summary>Disconnects one device. Use <see cref="DisconnectAllOwnedByThisProcess"/> only at shutdown.</summary>
    public bool Disconnect(nint deviceHandle)
    {
        EnsureLoaded();
        RequireHandle(deviceHandle);
        return _disconnect((void*)deviceHandle) != 0;
    }

    /// <summary>DOT_PAD_DISCONNECT(nullptr): disconnects every device this process's SDK instance holds.</summary>
    public bool DisconnectAllOwnedByThisProcess()
    {
        EnsureLoaded();
        return _disconnect(null) != 0;
    }

    public int GetConnectedDeviceCount()
    {
        EnsureLoaded();
        return _getConnectedDeviceCount();
    }

    public bool TryGetConnectedDeviceHandle(int index, out nint deviceHandle)
    {
        EnsureLoaded();
        void* handle = null;
        bool ok = _getConnectedDeviceHandle(index, &handle) != 0;
        deviceHandle = (nint)handle;
        return ok && handle != null;
    }

    public bool RequestDeviceName(nint deviceHandle)
    {
        EnsureLoaded();
        RequireHandle(deviceHandle);
        return _getDeviceName((void*)deviceHandle) != 0;
    }

    public bool RequestFirmwareVersion(nint deviceHandle)
    {
        EnsureLoaded();
        RequireHandle(deviceHandle);
        return _getFwVersion((void*)deviceHandle) != 0;
    }

    public bool RequestHardwareVersion(nint deviceHandle)
    {
        EnsureLoaded();
        RequireHandle(deviceHandle);
        return _getHwVersion((void*)deviceHandle) != 0;
    }

    public bool TryGetDisplayInfo(nint deviceHandle, out int width, out int height, out int braille)
    {
        EnsureLoaded();
        RequireHandle(deviceHandle);
        int w = 0, h = 0, b = 0;
        bool ok = _getDisplayInfo((void*)deviceHandle, &w, &h, &b) != 0;
        width = w;
        height = h;
        braille = b;
        return ok;
    }

    // ---------------------------------------------------------------- scanning

    public void StartBleScan()
    {
        EnsureLoaded();
        _bleScan(&OnBleScanCallback);
    }

    public void StopBleScan()
    {
        EnsureLoaded();
        _bleScanStop();
    }

    public void StartUsbScan()
    {
        EnsureLoaded();
        _usbScan(&OnUsbScanCallback);
    }

    // ---------------------------------------------------------------- output

    /// <summary>DOT_PAD_DISPLAY_DATA: graphic area bytes (300 for a 30×10-cell DotPad X).</summary>
    public bool DisplayData(nint deviceHandle, ReadOnlySpan<byte> graphicCells)
    {
        EnsureLoaded();
        RequireHandle(deviceHandle);
        // The header takes a non-const pointer; give the SDK its own copy.
        byte[] copy = graphicCells.ToArray();
        fixed (byte* p = copy)
        {
            return _displayData(p, copy.Length, (void*)deviceHandle) != 0;
        }
    }

    public bool ResetDisplay(nint deviceHandle)
    {
        EnsureLoaded();
        RequireHandle(deviceHandle);
        return _resetDisplay((void*)deviceHandle) != 0;
    }

    /// <summary>
    /// DOT_PAD_BRAILLE_DISPLAY_DATA: raw cells for the separate braille (status) line, in
    /// STANDARD braille order (dot 1 = bit 0 … dot 8 = bit 7), not the graphic-area order.
    /// </summary>
    public bool BrailleDisplayData(nint deviceHandle, ReadOnlySpan<byte> brailleCells)
    {
        EnsureLoaded();
        RequireHandle(deviceHandle);
        fixed (byte* p = brailleCells)
        {
            return _brailleDisplayData(p, (nuint)brailleCells.Length, (void*)deviceHandle) != 0;
        }
    }

    public bool ResetBrailleDisplay(nint deviceHandle)
    {
        EnsureLoaded();
        RequireHandle(deviceHandle);
        return _resetBrailleDisplay((void*)deviceHandle) != 0;
    }

    /// <summary>DOT_PAD_REQUEST_VIBRATOR for one device. repeatCount must be 1–5 (SDK contract).</summary>
    public bool RequestVibrator(nint deviceHandle, int onMs, int offMs, int repeatCount)
    {
        EnsureLoaded();
        RequireHandle(deviceHandle);
        ArgumentOutOfRangeException.ThrowIfLessThan(repeatCount, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(repeatCount, 5);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(onMs);
        ArgumentOutOfRangeException.ThrowIfNegative(offMs);
        return _requestVibrator((void*)deviceHandle, onMs, offMs, repeatCount) != 0;
    }

    // ---------------------------------------------------------------- translation

    public void SetLanguage(DotPadLanguage language, int grade)
    {
        EnsureLoaded();
        _setLanguage((int)language, grade);
    }

    public void SetEnglishGradeIfKorean(int grade)
    {
        EnsureLoaded();
        _setEnglishGradeIfKorean(grade);
    }

    /// <summary>
    /// DOT_PAD_TRANSLATE_TEXT with the language/grade last set by <see cref="SetLanguage"/>.
    /// The callback carries no request id, so calls are serialized and each result is
    /// matched to its request; a late callback from an earlier, timed-out call is ignored.
    /// </summary>
    public SdkTranslationResult TranslateText(string text, int cellCount, TimeSpan timeout)
    {
        EnsureLoaded();
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cellCount);
        lock (s_translateGate)
        {
            if (s_translateTimedOut)
            {
                // A callback that never arrived could still arrive later and would be
                // indistinguishable from the next request's result. Refuse until reload.
                throw new LocalizedException(new UiMessage(TextId.SdkTranslateStuck));
            }

            long request;
            lock (s_translateLock)
            {
                request = ++s_translateRequest;
                s_translateData = null;
                s_translateResultRequest = 0;
            }

            int callerThread = Environment.CurrentManagedThreadId;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            bool returned;
            fixed (char* p = text)
            {
                returned = _translateText(p, cellCount, &OnTranslateCallback) != 0;
            }

            byte[]? data;
            bool synchronous;
            lock (s_translateLock)
            {
                synchronous = s_translateResultRequest == request;
                if (!synchronous && returned)
                {
                    long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
                    while (s_translateResultRequest != request)
                    {
                        long remaining = deadline - Environment.TickCount64;
                        if (remaining <= 0 || !Monitor.Wait(s_translateLock, TimeSpan.FromMilliseconds(remaining)))
                        {
                            break;
                        }
                    }
                }

                data = s_translateResultRequest == request ? s_translateData : null;
                if (returned && data is null)
                {
                    s_translateTimedOut = true;
                }

                // Any later callback belongs to no request.
                s_translateRequest++;
            }

            int callbackThread = Volatile.Read(ref s_translateCallbackThread);
            return new SdkTranslationResult(
                returned,
                data,
                synchronous,
                callbackThread == callerThread,
                System.Diagnostics.Stopwatch.GetElapsedTime(started));
        }
    }

    // ---------------------------------------------------------------- unload

    /// <summary>
    /// Disables callbacks and frees the DLL. Call only after disconnecting and stopping
    /// scans and waiting for the DISCONNECTED callbacks (vendor order: disconnect, then FreeLibrary).
    /// </summary>
    public void Unload()
    {
        lock (s_loadLock)
        {
            if (_module == 0)
            {
                return;
            }

            s_callbacksEnabled = false;
            nint module = _module;
            _module = 0;
            if (ReferenceEquals(s_instance, this))
            {
                s_instance = null;
            }

            NativeLibrary.Free(module);
        }
    }

    // ---------------------------------------------------------------- callbacks

    private static void Fault(string where, Exception ex)
    {
        try
        {
            s_faultReporter?.Invoke(where, ex);
        }
        catch
        {
            // Never let anything escape into native code.
        }
    }

    private static string? Utf8(byte* text) => text == null ? null : Marshal.PtrToStringUTF8((nint)text);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnBleScanCallback(char* deviceName)
    {
        try
        {
            if (s_callbacksEnabled && deviceName != null)
            {
                s_sink?.OnBleDeviceFound(new string(deviceName));
            }
        }
        catch (Exception ex)
        {
            Fault(nameof(OnBleScanCallback), ex);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnUsbScanCallback(char* portName)
    {
        try
        {
            if (s_callbacksEnabled && portName != null)
            {
                s_sink?.OnUsbPortFound(new string(portName));
            }
        }
        catch (Exception ex)
        {
            Fault(nameof(OnUsbScanCallback), ex);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnMessageCallback(void* deviceHandle, int code, byte* message)
    {
        try
        {
            if (s_callbacksEnabled)
            {
                s_sink?.OnMessage((nint)deviceHandle, (DotDataCode)code, Utf8(message));
            }
        }
        catch (Exception ex)
        {
            Fault(nameof(OnMessageCallback), ex);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnLegacyKeyCallback(void* deviceHandle, int code, byte* message)
    {
        try
        {
            if (s_callbacksEnabled)
            {
                s_sink?.OnLegacyKey((nint)deviceHandle, (DotKeyCode)code, Utf8(message));
            }
        }
        catch (Exception ex)
        {
            Fault(nameof(OnLegacyKeyCallback), ex);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnKeyDownCallback(void* deviceHandle, int key, byte* keyBinary)
    {
        try
        {
            if (s_callbacksEnabled)
            {
                s_sink?.OnKeyDown((nint)deviceHandle, (DotPadSdkKey)key, Utf8(keyBinary));
            }
        }
        catch (Exception ex)
        {
            Fault(nameof(OnKeyDownCallback), ex);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnKeyUpCallback(void* deviceHandle, int key, byte* keyBinary)
    {
        try
        {
            if (s_callbacksEnabled)
            {
                s_sink?.OnKeyUp((nint)deviceHandle, (DotPadSdkKey)key, Utf8(keyBinary));
            }
        }
        catch (Exception ex)
        {
            Fault(nameof(OnKeyUpCallback), ex);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnDisplayCallback(void* deviceHandle)
    {
        try
        {
            if (s_callbacksEnabled)
            {
                s_sink?.OnDisplayComplete((nint)deviceHandle);
            }
        }
        catch (Exception ex)
        {
            Fault(nameof(OnDisplayCallback), ex);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnTranslateCallback(byte* data, nuint size)
    {
        try
        {
            const int MaxCells = 1 << 20;
            int length = size > MaxCells ? MaxCells : (int)size;
            byte[] copy = data == null || length == 0 ? [] : new ReadOnlySpan<byte>(data, length).ToArray();
            lock (s_translateLock)
            {
                s_translateData = copy;
                s_translateResultRequest = s_translateRequest;
                Volatile.Write(ref s_translateCallbackThread, Environment.CurrentManagedThreadId);
                Monitor.PulseAll(s_translateLock);
            }
        }
        catch (Exception ex)
        {
            Fault(nameof(OnTranslateCallback), ex);
        }
    }
}

/// <summary>Outcome of DOT_PAD_TRANSLATE_TEXT.</summary>
/// <param name="Returned">The function's own bool return value.</param>
/// <param name="Cells">Cells delivered by the callback for this request, or null if none arrived.</param>
/// <param name="CallbackBeforeReturn">The callback ran before the function returned.</param>
/// <param name="CallbackOnCallerThread">The (last) callback ran on the calling thread.</param>
/// <param name="Elapsed">Wall time of the call including any wait.</param>
public sealed record SdkTranslationResult(bool Returned, byte[]? Cells, bool CallbackBeforeReturn, bool CallbackOnCallerThread, TimeSpan Elapsed);

/// <summary>The SDK or liblouis could not be loaded. Shown to the user at start-up, in their language.</summary>
public sealed class DotPadSdkLoadException : LocalizedException
{
    public DotPadSdkLoadException(UiMessage message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

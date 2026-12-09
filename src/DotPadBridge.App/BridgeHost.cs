using System.Globalization;
using DotPadBridge.Core.Braille;
using DotPadBridge.Core.Diagnostics;
using DotPadBridge.Core.Engine;
using DotPadBridge.Core.Localization;
using DotPadBridge.Core.Output;
using DotPadBridge.Core.Settings;
using DotPadBridge.Core.Timing;
using DotPadBridge.Windows.Audio;
using DotPadBridge.Windows.Device;
using DotPadBridge.Windows.Louis;
using DotPadBridge.Windows.PowerPoint;
using DotPadBridge.Windows.Sdk;
using DotPadBridge.Windows.Threading;

namespace DotPadBridge.App;

/// <summary>
/// Composition root. Creates and wires: native worker (SDK + liblouis), translator,
/// transport, output scheduler, engine, PowerPoint adapter. No device is connected and no
/// presentation is selected here; the user does both in the settings window.
/// </summary>
public sealed class BridgeHost : IDisposable
{
    public BridgeHost()
    {
        BaseDirectory = AppContext.BaseDirectory;
        // The SDK resolves tables/ and mecabrc relative to the current directory.
        Environment.CurrentDirectory = BaseDirectory;
        DataDirectory = SettingsStore.DefaultDirectory;
        Log = new FileLog(Path.Combine(DataDirectory, "logs"));
        Settings = new SettingsStore(DataDirectory, Log);
        Current = Settings.Load();
        Language = ResolveLanguage(Current);
        Log.ContentLoggingEnabled = Current.ContentLogging;
        Log.Info("app", $"start {typeof(BridgeHost).Assembly.GetName().Version} x64={Environment.Is64BitProcess} os={Environment.OSVersion.Version} language={Language} (setting {Current.Language}, Windows display language {CultureInfo.CurrentUICulture.Name})");

        NativeWorker = new StaWorker("dotpad-native");
        try
        {
            Louis = NativeWorker.Invoke(() => LiblouisLibrary.Load(BaseDirectory), TimeSpan.FromSeconds(20));
        }
        catch (Exception ex)
        {
            StartupProblems.Add(new UiMessage(TextId.StartupLiblouisFailed, UiMessage.FromException(ex)));
            Log.Error("app", "liblouis load failed", ex);
        }

        try
        {
            Sdk = NativeWorker.Invoke(() => DotPadSdkLibrary.Load(BaseDirectory), TimeSpan.FromSeconds(20));
        }
        catch (Exception ex)
        {
            SdkError = UiMessage.FromException(ex);
            StartupProblems.Add(new UiMessage(TextId.StartupSdkFailed, SdkError));
            Log.Error("app", "DotPad SDK load failed", ex);
        }

        IBrailleTranslator translator;
        if (Louis is not null)
        {
            var native = new NativeBrailleTranslator(NativeWorker, Louis, Sdk, Path.Combine(BaseDirectory, "tables"));
            foreach (UiMessage problem in native.Validate())
            {
                StartupProblems.Add(problem);
            }

            NativeTranslator = native;
            translator = new CachingTranslator(native);
        }
        else
        {
            translator = new UnavailableTranslator();
        }

        Transport = new DotPadTransport(NativeWorker, Sdk, SystemMonotonicClock.Instance, Log, SdkError);
        if (Sdk is not null)
        {
            DotPadSdkLibrary.EventSink = Transport;
            DotPadSdkLibrary.FaultReporter = (where, ex) => Log.Error("sdk-callback", where, ex);
        }

        Output = new OutputScheduler(Transport, SystemMonotonicClock.Instance, Log);
        Audio = new AudioCuePlayer();
        PowerPoint = new PowerPointAdapter(SystemMonotonicClock.Instance, Log);
        Engine = new BridgeEngine(translator, Output, PowerPoint, Audio, Current, log: Log);

        PowerPoint.SnapshotProduced += Engine.PostSnapshot;
        Transport.ChordCompleted += Engine.PostChord;
        Transport.Connected += Engine.PostDeviceConnected;
        Transport.Lost += Engine.PostDeviceLost;
    }

    public string BaseDirectory { get; }

    public string DataDirectory { get; }

    public FileLog Log { get; }

    public SettingsStore Settings { get; }

    public BridgeSettings Current { get; private set; }

    /// <summary>
    /// The interface language in effect: the user's choice, or the Windows display language
    /// when the choice is "follow Windows". Changes when settings are applied.
    /// </summary>
    public UiLanguage Language { get; private set; }

    /// <summary>Problems found while starting, as messages the window renders in its language.</summary>
    public List<UiMessage> StartupProblems { get; } = [];

    public UiMessage? SdkError { get; }

    public StaWorker NativeWorker { get; }

    public LiblouisLibrary? Louis { get; }

    public DotPadSdkLibrary? Sdk { get; }

    public NativeBrailleTranslator? NativeTranslator { get; }

    public DotPadTransport Transport { get; }

    public OutputScheduler Output { get; }

    public AudioCuePlayer Audio { get; }

    public PowerPointAdapter PowerPoint { get; }

    public BridgeEngine Engine { get; }

    public void Start() => PowerPoint.Start();

    private static UiLanguage ResolveLanguage(BridgeSettings settings) =>
        UiLanguageResolver.Resolve(settings.Language, CultureInfo.CurrentUICulture);

    /// <summary>
    /// Applies and saves settings (called by Save in the settings window). The settings take
    /// effect first and the file is written last: if writing fails (the exception reaches the
    /// caller), they still hold for this session, language included.
    /// </summary>
    public void Apply(BridgeSettings settings)
    {
        settings = settings.Normalized();
        Current = settings;
        Language = ResolveLanguage(settings);
        Log.ContentLoggingEnabled = settings.ContentLogging;
        Engine.PostSettings(settings);
        Log.Info("settings", $"applied table={settings.BrailleTable} korean={settings.KoreanEngine} duration={settings.TimerDuration} order={settings.ReadingOrder} columns={settings.ColumnsSideBySide} hotkey={settings.HotkeyEnabled} language={settings.Language} ({Language})");
        Settings.Save(settings);
    }

    public void RememberDevice(ConnectionKind kind, string name)
    {
        // Only preselects next time; never connects automatically.
        Current = Current with { LastConnectionKind = kind.ToString(), LastDeviceName = name };
        try
        {
            Settings.Save(Current);
        }
        catch (Exception ex)
        {
            Log.Warn("settings", $"could not remember device: {ex.Message}");
        }
    }

    public void Dispose()
    {
        Log.Info("app", "shutdown");
        Engine.Dispose();
        Output.Dispose();
        Transport.Dispose();   // disconnect (and free the SDK if no device was ever connected)
        PowerPoint.Dispose();  // release COM references; PowerPoint keeps running
        Audio.Dispose();
        NativeWorker.Dispose();
        Log.Dispose();
    }

    private sealed class UnavailableTranslator : IBrailleTranslator
    {
        public string ConfigurationKey(BrailleTableId table, KoreanEngine koreanEngine) => "unavailable";

        public byte[] Translate(BrailleTableId table, KoreanEngine koreanEngine, string normalizedText) =>
            throw new BrailleTranslationException(new UiMessage(TextId.TranslatorUnavailable));
    }
}

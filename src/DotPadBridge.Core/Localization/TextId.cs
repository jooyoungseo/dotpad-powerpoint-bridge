namespace DotPadBridge.Core.Localization;

public enum AccessKeyScope
{
    /// <summary>The settings window (Alt+letter; marker <c>_</c>).</summary>
    Window,

    /// <summary>The notification-area menu (letter while the menu is open; marker <c>&amp;</c>).</summary>
    Tray,
}

/// <summary>
/// Marks a label that has an access key. The letter is the same in every language, so the
/// manual and muscle memory keep working after a language switch; a unit test checks that
/// each language's text carries the letter and that no letter is used twice in a scope.
/// </summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class AccessKeyAttribute(char key) : Attribute
{
    public char Key { get; } = key;

    public AccessKeyScope Scope { get; init; } = AccessKeyScope.Window;

    public char Marker => Scope == AccessKeyScope.Tray ? '&' : '_';
}

/// <summary>
/// Every text the interface shows. The English and Korean wording is in UiText.English.cs and
/// UiText.Korean.cs; a unit test fails when a member is missing in either table or when the
/// placeholders differ. The short braille messages written on the DotPad are not here: they
/// follow the braille table (BridgeMessages).
/// </summary>
public enum TextId
{
    /// <summary>Text that cannot be translated (an operating-system error message): <c>{0}</c>.</summary>
    RawText,

    // ---- counted units (English needs a singular and a plural form)
    UnitHourOne,
    UnitHourMany,
    UnitMinuteOne,
    UnitMinuteMany,
    UnitSecondOne,
    UnitSecondMany,
    ShortVibrationOne,
    ShortVibrationMany,
    SlideCountOne,
    SlideCountMany,

    // ---- settings window: frame
    WindowTitle,
    GroupTarget,
    GroupConnection,
    GroupBraille,
    GroupTimer,
    GroupOutput,
    GroupAdvanced,
    GroupKeys,

    // ---- 1. presentation
    [AccessKey('P')]
    TargetListLabel,
    TargetListHelp,
    [AccessKey('F')]
    FollowButton,
    FollowHelp,
    [AccessKey('R')]
    RefreshButton,
    PresentationStatusName,

    // ---- 2. DotPad connection
    ConnectionHelp,
    [AccessKey('B')]
    BluetoothRadio,
    [AccessKey('U')]
    UsbRadio,
    [AccessKey('E')]
    ScanButton,
    [AccessKey('O')]
    StopScanButton,
    [AccessKey('D')]
    DeviceListLabel,
    [AccessKey('C')]
    ConnectButton,
    [AccessKey('X')]
    DisconnectButton,
    ConnectionStatusName,

    // ---- 3. braille translation
    [AccessKey('T')]
    TableLabel,
    [AccessKey('K')]
    KoreanEngineLabel,
    TableEnglishG2,
    TableEnglishG1,
    TableKoreanG2,
    EngineLiblouis,
    EngineSdk,
    TableHelp,

    // ---- 4. presentation timer
    [AccessKey('M')]
    DurationLabel,
    DurationInvalidStatus,
    ScheduleValid,
    ScheduleMilestone,
    ScheduleInvalid,
    TimerStatusName,
    [AccessKey('G')]
    TimerToggleButton,
    TimerToggleHelp,
    [AccessKey('Z')]
    TimerResetButton,

    // ---- 5. current output
    OutputStatusName,
    [AccessKey('N')]
    NotesButtonToNotes,
    [AccessKey('N')]
    NotesButtonToPreviews,
    NotesHelp,
    NotesStatusNotes,
    NotesStatusPreviews,
    NotesStatusCurrentOnly,

    // ---- 6. reading order and advanced settings
    [AccessKey('I')]
    ReadingOrderLabel,
    ReadingOrderAuto,
    ReadingOrderShape,
    [AccessKey('Y')]
    LanguageLabel,
    LanguageSystem,
    LanguageKorean,
    LanguageEnglish,
    LanguageHelp,
    [AccessKey('L')]
    ColumnsCheck,
    ColumnsHelp,
    [AccessKey('H')]
    HotkeyCheck,
    HotkeyRegistered,
    HotkeyWaiting,
    HotkeyConflict,
    HotkeyOff,
    [AccessKey('A')]
    AudioCheck,
    [AccessKey('W')]
    ContentLogCheck,
    ContentLogHelp,
    [AccessKey('J')]
    LogFolderButton,

    // ---- 7. DotPad keys
    KeyHelpName,
    KeyHelp,

    // ---- buttons at the bottom
    [AccessKey('V')]
    SaveButton,
    SaveHelp,
    CancelButton,
    CancelHelp,
    [AccessKey('Q')]
    ExitButton,
    ExitHelp,

    // ---- notification-area menu
    [AccessKey('O', Scope = AccessKeyScope.Tray)]
    TrayOpen,
    [AccessKey('D', Scope = AccessKeyScope.Tray)]
    TrayDisconnect,
    [AccessKey('X', Scope = AccessKeyScope.Tray)]
    TrayExit,

    // ---- notices raised by the settings window
    NoticeInvalidDuration,
    NoticeSettingsFileFailed,
    NoticeFollowing,
    NoticeChoosePresentation,
    NoticeScanningBluetooth,
    NoticeScanningUsb,
    NoticeScanFailed,
    NoticeStopScanFailed,
    NoticeChooseDevice,
    NoticeConnecting,
    NoticeConnectFailed,
    NoticeDisconnectFailed,
    NoticeLogFolderFailed,

    // ---- list of open presentations
    TargetFollowing,
    TargetShowFullscreen,
    TargetShowWindowed,
    TargetEditing,
    TargetPresenterView,
    PresentationNone,

    // ---- presentation status box
    PresNoTarget,
    PresTarget,
    PresNoPowerPoint,
    PresChoose,
    PresTargetClosed,
    PresEditing,
    PresShowEnded,
    PresShow,
    PresFullscreen,
    PresWindowed,
    PresBlanked,
    PresPresenterView,
    PresNextKnown,
    PresNextEnd,
    PresNextUnknown,
    StatusProblem,

    // ---- connection status box
    ConnSdkUnavailable,
    ConnIdle,
    ConnScanning,
    ConnConnecting,
    ConnConnected,
    ConnFirmware,
    ConnHardware,
    ConnKeysIndividual,
    ConnKeysLegacy,
    ConnNonAcks,

    // ---- current output status box
    OutNoDevice,
    OutModeNotes,
    OutModePreviews,
    OutModeCurrentOnly,
    OutPagesNotes,
    OutPagesPreviews,
    OutPagesCurrentOnly,
    OutStatusLine,
    OutUnsupported,
    AnimTriggers,
    AnimUnknownTrigger,
    AnimRewind,
    AnimSubElement,
    AnimIncomplete,
    OutHangulWarning,
    OutLatency,
    LatencyNone,
    LatencySummary,
    OutCompletionFallback,

    // ---- timer status box
    TimerRunning,
    TimerPaused,
    TimerCompleted,
    TimerNotStarted,
    TimerSummary,
    TimerNextMilestone,
    TimerStartHint,
    TimerNoDevice,

    // ---- notices raised by the engine
    NoticeDeviceConnected,
    NoticeDeviceLost,
    LostByUser,
    LostDevice,
    NoticeTimerReset,
    NoticeTimerStarted,
    NoticeTimerPaused,
    NoticeTimerResumed,
    NoticeDurationSaved,
    NoticeAudioFailed,
    NoticeMilestoneVibrated,
    NoticeMilestoneNoDevice,
    NoticeMilestoneBusy,
    NoticeNoNotesStay,
    NoticeNoNotesBack,
    NoticeRenderFailed,
    NoticeStatusLineFailed,
    NoticeEngineError,

    // ---- start-up
    StartupFailed,
    StartupLiblouisFailed,
    StartupSdkFailed,
    TranslatorUnavailable,

    // ---- DotPad connection errors
    TransportBusy,
    TransportBusyDisconnectFirst,
    TransportScanFailed,
    TransportConnectTimeout,
    TransportConnectRequestFailed,
    TransportRefused,
    TransportLost,
    TransportDisconnectError,
    TransportUnsupportedDevice,
    TransportDisplayInfo,
    TransportDisplayInfoAssumed,
    TransportDisplayInfoUnread,

    // ---- PowerPoint
    PptBusy,
    PptReadFailed,
    PptNoWindow,
    PptOffCustomShow,

    // ---- native libraries and braille tables
    NativeFileMissing,
    NativeCompanionMissing,
    NativeExportMissing,
    NativeExportMissingSdk,
    NativeWidechar,
    NativeWrongArchitecture,
    NativeVcRuntimeMissing,
    NativeLoadFailed,
    TableFileMissing,
    TablePathCodePage,
    TablePathComma,
    TableCompileFailed,
    LouisTranslateFailed,
    LouisOutputTooLong,
    LouisNotBraille,
    SdkEngineUnavailable,
    SdkTranslateFailed,
    SdkTranslateStuck,
    WorkerTimeout,
}

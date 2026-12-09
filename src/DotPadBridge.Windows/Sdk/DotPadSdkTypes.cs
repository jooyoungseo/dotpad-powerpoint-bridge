namespace DotPadBridge.Windows.Sdk;

// Enumerations copied from DotSDKAPI.h of DotPad Windows SDK 3.0.2
// (SHA-256 A06B3ECC...BAB11). C/C++ enums without explicit values are
// sequential from the first value; MSVC stores them as 32-bit int.

/// <summary>DOT_DATA_CODE: message callback codes.</summary>
public enum DotDataCode
{
    Connected = 0,
    Disconnected = 1,
    BoardInfo = 2,
    BleMacAddress = 3,
    DeviceName = 4,
    DeviceFwVersion = 5,
    DeviceHwVersion = 6,
    ResponseDisplayLineAck = 7,
    ResponseDisplayLineNonAck = 8,
    ResponseDisplayLineComplete = 9,
    CommandError = 10,
    CommandNone = 11,
}

/// <summary>DOT_KEY_CODE: legacy combined key callback (reported on release).</summary>
public enum DotKeyCode
{
    Function1 = 0,
    Function2 = 1,
    Function3 = 2,
    Function4 = 3,
    Function12 = 4,
    Function13 = 5,
    Function14 = 6,
    Function23 = 7,
    Function24 = 8,
    Function34 = 9,
    Else = 10,
    PanningAll = 11,
    PanningLeft = 12,
    PanningRight = 13,
    LeftPanningFunction1 = 14,   // DOT_KEY_CODE_LPF1
    RightPanningFunction4 = 15,  // DOT_KEY_CODE_RPF4
}

/// <summary>DOT_PAD_KEY: individual key-down/key-up callbacks (SDK 3.0.1+).</summary>
public enum DotPadSdkKey
{
    Function1 = 0,
    Function2 = 1,
    Function3 = 2,
    Function4 = 3,
    PanningLeft = 4,
    PanningRight = 5,
}

/// <summary>DOT_PAD_LANGUAGE (SDK 3.0.1+).</summary>
public enum DotPadLanguage
{
    None = 0,
    Arabic = 1,
    ChineseTraditional = 2,
    ChineseSimplified = 3,
    Dutch = 4,
    English = 5,
    French = 6,
    German = 7,
    Italian = 8,
    Japanese = 9,
    Korean = 10,
    Russian = 11,
    Spanish = 12,
    Vietnamese = 13,
    Bulgarian = 14,
    Portuguese = 15,
    Czech = 16,
    Polish = 17,
    Norwegian = 18,
    Kazakh = 19,
    Danish = 20,
    Greek = 21,
    Swedish = 22,
    Finnish = 23,
    Thai = 24,
    Uzbek = 25,
}

/// <summary>Receives SDK callbacks. Implementations must not block or throw.</summary>
public interface IDotPadSdkEvents
{
    void OnBleDeviceFound(string deviceName);
    void OnUsbPortFound(string portName);
    void OnMessage(nint deviceHandle, DotDataCode code, string? message);
    void OnLegacyKey(nint deviceHandle, DotKeyCode code, string? message);
    void OnKeyDown(nint deviceHandle, DotPadSdkKey key, string? keyBinary);
    void OnKeyUp(nint deviceHandle, DotPadSdkKey key, string? keyBinary);
    void OnDisplayComplete(nint deviceHandle);
}

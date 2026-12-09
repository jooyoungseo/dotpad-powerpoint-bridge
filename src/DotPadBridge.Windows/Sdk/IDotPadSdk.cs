namespace DotPadBridge.Windows.Sdk;

/// <summary>
/// The SDK operations the transport uses. Implemented by <see cref="DotPadSdkLibrary"/>;
/// tests substitute a fake so connection, generation and key logic run without a device.
/// </summary>
public interface IDotPadSdk
{
    void StartBleScan();

    void StopBleScan();

    void StartUsbScan();

    void ConnectBle(string deviceName);

    void ConnectSerial(string portName);

    bool Disconnect(nint deviceHandle);

    bool DisconnectAllOwnedByThisProcess();

    bool TryGetDisplayInfo(nint deviceHandle, out int width, out int height, out int braille);

    bool RequestFirmwareVersion(nint deviceHandle);

    bool RequestHardwareVersion(nint deviceHandle);

    bool DisplayData(nint deviceHandle, ReadOnlySpan<byte> graphicCells);

    bool BrailleDisplayData(nint deviceHandle, ReadOnlySpan<byte> brailleCells);

    bool ResetDisplay(nint deviceHandle);

    bool ResetBrailleDisplay(nint deviceHandle);

    bool RequestVibrator(nint deviceHandle, int onMs, int offMs, int repeatCount);

    void Unload();
}

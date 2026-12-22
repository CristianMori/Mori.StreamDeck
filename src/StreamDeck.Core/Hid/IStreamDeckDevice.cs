using StreamDeck.Core.Protocol;

namespace StreamDeck.Core.Hid;

public sealed record StreamDeckDeviceInfo(
    string DevicePath,
    string ModelName,
    ushort VendorId,
    ushort ProductId,
    string FirmwareVersion,
    string SerialNumber,
    int KeyCount = StreamDeckV2Protocol.KeyCount,
    int Columns = StreamDeckV2Protocol.Columns,
    int Rows = StreamDeckV2Protocol.Rows,
    int KeyImageWidth = StreamDeckV2Protocol.KeyImageWidth,
    int KeyImageHeight = StreamDeckV2Protocol.KeyImageHeight);

public sealed class KeyStatesChangedEventArgs : EventArgs
{
    public KeyStatesChangedEventArgs(bool[] keyStates)
    {
        KeyStates = keyStates;
    }

    /// <summary>
    /// Snapshot of all 15 hardware key states (left-to-right, top-to-bottom).
    /// </summary>
    public bool[] KeyStates { get; }
}

public interface IStreamDeckDevice : IDisposable
{
    bool IsConnected { get; }
    StreamDeckDeviceInfo Info { get; }

    event EventHandler<KeyStatesChangedEventArgs>? KeyStatesChanged;
    event EventHandler? Disconnected;

    void SetBrightness(int percent);
    void SetKeyImage(int keyIndex, ReadOnlySpan<byte> jpegBytes);
    void Reset();
}

public interface IStreamDeckDeviceDiscovery
{
    IReadOnlyList<string> EnumerateDevicePaths();
    IStreamDeckDevice Open(string devicePath);
}

using System.ComponentModel;
using System.Runtime.InteropServices;
using Mori.StreamDeck.Protocol;

namespace Mori.StreamDeck.Hid;

/// <summary>
/// Direct Win32 HID connection to an Elgato Stream Deck Original V2.
/// Uses separate shared read (FILE_FLAG_OVERLAPPED) and write handles plus a write lock
/// so blocking input reads never deadlock outgoing image packets or feature reports.
/// </summary>
public sealed class HidStreamDeckDevice : IStreamDeckDevice
{
    private readonly object _writeLock = new();
    private readonly nint _readHandle;
    private readonly nint _writeHandle;
    private readonly nint _stopEvent;
    private readonly Thread _readThread;

    private int _disconnectedRaised;
    private int _disposed;

    public HidStreamDeckDevice(string devicePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);

        // Dedicated write/control handle (shared access so read handle opens cleanly alongside it).
        _writeHandle = NativeHid.CreateFile(
            devicePath,
            NativeHid.GenericRead | NativeHid.GenericWrite,
            NativeHid.FileShareRead | NativeHid.FileShareWrite,
            nint.Zero,
            NativeHid.OpenExisting,
            0,
            nint.Zero);

        if (_writeHandle == NativeHid.InvalidHandleValue || _writeHandle == nint.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            throw new IOException($"Failed to open Stream Deck write handle (Win32 error {err}).", new Win32Exception(err));
        }

        // Dedicated overlapped read handle so input reads can be cancelled immediately on shutdown.
        _readHandle = NativeHid.CreateFile(
            devicePath,
            NativeHid.GenericRead,
            NativeHid.FileShareRead | NativeHid.FileShareWrite,
            nint.Zero,
            NativeHid.OpenExisting,
            NativeHid.FileFlagOverlapped,
            nint.Zero);

        if (_readHandle == NativeHid.InvalidHandleValue || _readHandle == nint.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            NativeHid.CloseHandle(_writeHandle);
            throw new IOException($"Failed to open Stream Deck overlapped read handle (Win32 error {err}).", new Win32Exception(err));
        }

        _stopEvent = NativeHid.CreateEvent(nint.Zero, bManualReset: true, bInitialState: false, lpName: null);
        if (_stopEvent == nint.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            NativeHid.CloseHandle(_readHandle);
            NativeHid.CloseHandle(_writeHandle);
            throw new IOException($"Failed to create HID reader stop event (Win32 error {err}).", new Win32Exception(err));
        }

        try
        {
            string firmware = ReadFirmwareVersion();
            string serial = ReadSerialNumber();

            Info = new StreamDeckDeviceInfo(
                DevicePath: devicePath,
                ModelName: StreamDeckV2Protocol.ModelName,
                VendorId: StreamDeckV2Protocol.VendorId,
                ProductId: StreamDeckV2Protocol.ProductId,
                FirmwareVersion: string.IsNullOrWhiteSpace(firmware) ? "Unknown" : firmware,
                SerialNumber: string.IsNullOrWhiteSpace(serial) ? "Unknown" : serial);
        }
        catch
        {
            NativeHid.CloseHandle(_stopEvent);
            NativeHid.CloseHandle(_readHandle);
            NativeHid.CloseHandle(_writeHandle);
            throw;
        }

        _readThread = new Thread(ReadLoop)
        {
            IsBackground = true,
            Name = "StreamDeck-HID-Reader"
        };
        _readThread.Start();
    }

    public bool IsConnected => Volatile.Read(ref _disposed) == 0 && Volatile.Read(ref _disconnectedRaised) == 0;

    public StreamDeckDeviceInfo Info { get; }

    public event EventHandler<KeyStatesChangedEventArgs>? KeyStatesChanged;
    public event EventHandler? Disconnected;

    public void SetBrightness(int percent)
    {
        byte[] report = StreamDeckV2Protocol.BuildSetBrightnessReport(percent);
        SendFeatureReport(report);
    }

    public void Reset()
    {
        byte[] report = StreamDeckV2Protocol.BuildResetReport();
        SendFeatureReport(report);
    }

    public void SetKeyImage(int keyIndex, ReadOnlySpan<byte> jpegBytes)
    {
        IReadOnlyList<byte[]> packets = StreamDeckV2Protocol.BuildKeyImagePackets(keyIndex, jpegBytes);

        lock (_writeLock)
        {
            if (!IsConnected)
            {
                return;
            }

            foreach (byte[] packet in packets)
            {
                if (!NativeHid.WriteFile(_writeHandle, packet, (uint)packet.Length, out uint written, nint.Zero) ||
                    written != packet.Length)
                {
                    int err = Marshal.GetLastWin32Error();
                    MarkDisconnected();
                    throw new IOException($"HID WriteFile failed for key {keyIndex} (Win32 error {err}).", new Win32Exception(err));
                }
            }
        }
    }

    private string ReadFirmwareVersion()
    {
        byte[] buffer = StreamDeckV2Protocol.BuildFirmwareFeatureRequest();
        lock (_writeLock)
        {
            if (!NativeHid.HidD_GetFeature(_writeHandle, buffer, buffer.Length))
            {
                return string.Empty;
            }
        }

        return StreamDeckV2Protocol.ParseFirmwareVersion(buffer);
    }

    private string ReadSerialNumber()
    {
        byte[] buffer = StreamDeckV2Protocol.BuildSerialFeatureRequest();
        lock (_writeLock)
        {
            if (!NativeHid.HidD_GetFeature(_writeHandle, buffer, buffer.Length))
            {
                return string.Empty;
            }
        }

        return StreamDeckV2Protocol.ParseSerialNumber(buffer);
    }

    private void SendFeatureReport(byte[] report)
    {
        lock (_writeLock)
        {
            if (!IsConnected)
            {
                return;
            }

            if (!NativeHid.HidD_SetFeature(_writeHandle, report, report.Length))
            {
                int err = Marshal.GetLastWin32Error();
                MarkDisconnected();
                throw new IOException($"HidD_SetFeature failed (Win32 error {err}).", new Win32Exception(err));
            }
        }
    }

    private void ReadLoop()
    {
        nint ioEvent = NativeHid.CreateEvent(nint.Zero, bManualReset: true, bInitialState: false, lpName: null);
        if (ioEvent == nint.Zero)
        {
            MarkDisconnected();
            return;
        }

        nint readBufferPtr = Marshal.AllocHGlobal(StreamDeckV2Protocol.InputReportLength);
        int overlappedSize = Marshal.SizeOf<NativeHid.OVERLAPPED>();
        nint overlappedPtr = Marshal.AllocHGlobal(overlappedSize);

        byte[] managedBuffer = new byte[StreamDeckV2Protocol.InputReportLength];
        nint[] waitHandles = [ioEvent, _stopEvent];

        try
        {
            while (Volatile.Read(ref _disposed) == 0)
            {
                NativeHid.ResetEvent(ioEvent);

                var overlapped = new NativeHid.OVERLAPPED
                {
                    EventHandle = ioEvent
                };
                Marshal.StructureToPtr(overlapped, overlappedPtr, fDeleteOld: false);

                bool immediate = NativeHid.ReadFile(
                    _readHandle,
                    readBufferPtr,
                    StreamDeckV2Protocol.InputReportLength,
                    out uint bytesRead,
                    overlappedPtr);

                if (!immediate)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != NativeHid.ErrorIoPending)
                    {
                        MarkDisconnected();
                        break;
                    }

                    uint waitResult = NativeHid.WaitForMultipleObjects(
                        (uint)waitHandles.Length,
                        waitHandles,
                        bWaitAll: false,
                        NativeHid.Infinite);

                    if (waitResult == NativeHid.WaitObject0 + 1)
                    {
                        // Stop signaled: cancel pending I/O and wait for driver to release buffers safely.
                        NativeHid.CancelIoEx(_readHandle, overlappedPtr);
                        NativeHid.GetOverlappedResult(_readHandle, overlappedPtr, out _, bWait: true);
                        break;
                    }

                    if (waitResult != NativeHid.WaitObject0)
                    {
                        NativeHid.CancelIoEx(_readHandle, overlappedPtr);
                        NativeHid.GetOverlappedResult(_readHandle, overlappedPtr, out _, bWait: true);
                        MarkDisconnected();
                        break;
                    }

                    if (!NativeHid.GetOverlappedResult(_readHandle, overlappedPtr, out bytesRead, bWait: false))
                    {
                        int ovErr = Marshal.GetLastWin32Error();
                        if (ovErr == NativeHid.ErrorOperationAborted && Volatile.Read(ref _disposed) != 0)
                        {
                            break;
                        }

                        MarkDisconnected();
                        break;
                    }
                }

                if (bytesRead == 0)
                {
                    continue;
                }

                int copyLen = (int)Math.Min(bytesRead, (uint)managedBuffer.Length);
                Marshal.Copy(readBufferPtr, managedBuffer, 0, copyLen);

                var parsedStates = new bool[StreamDeckV2Protocol.KeyCount];
                if (StreamDeckV2Protocol.TryParseKeyStates(managedBuffer.AsSpan(0, copyLen), parsedStates))
                {
                    KeyStatesChanged?.Invoke(this, new KeyStatesChangedEventArgs(parsedStates));
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(overlappedPtr);
            Marshal.FreeHGlobal(readBufferPtr);
            NativeHid.CloseHandle(ioEvent);
        }
    }

    private void MarkDisconnected()
    {
        if (Interlocked.Exchange(ref _disconnectedRaised, 1) == 0 && Volatile.Read(ref _disposed) == 0)
        {
            Disconnected?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        NativeHid.SetEvent(_stopEvent);
        NativeHid.CancelIoEx(_readHandle, nint.Zero);

        if (Thread.CurrentThread != _readThread && _readThread.IsAlive)
        {
            _readThread.Join(TimeSpan.FromSeconds(2));
        }

        lock (_writeLock)
        {
            NativeHid.CloseHandle(_writeHandle);
        }

        NativeHid.CloseHandle(_readHandle);
        NativeHid.CloseHandle(_stopEvent);
    }
}

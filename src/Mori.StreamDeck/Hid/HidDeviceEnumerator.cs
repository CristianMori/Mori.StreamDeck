using System.Runtime.InteropServices;
using Mori.StreamDeck.Protocol;

namespace Mori.StreamDeck.Hid;

/// <summary>
/// Discovers connected Elgato Stream Deck Original V2 HID interfaces via SetupAPI and hid.dll.
/// </summary>
public sealed class HidDeviceEnumerator : IStreamDeckDeviceDiscovery
{
    public IReadOnlyList<string> EnumerateDevicePaths()
    {
        var results = new List<string>();
        NativeHid.HidD_GetHidGuid(out Guid hidGuid);

        nint deviceInfoSet = NativeHid.SetupDiGetClassDevs(
            ref hidGuid,
            null,
            nint.Zero,
            NativeHid.DigcfPresent | NativeHid.DigcfDeviceInterface);

        if (deviceInfoSet == NativeHid.InvalidHandleValue || deviceInfoSet == nint.Zero)
        {
            return results;
        }

        try
        {
            uint index = 0;
            while (true)
            {
                var interfaceData = new NativeHid.SP_DEVICE_INTERFACE_DATA
                {
                    cbSize = Marshal.SizeOf<NativeHid.SP_DEVICE_INTERFACE_DATA>()
                };

                if (!NativeHid.SetupDiEnumDeviceInterfaces(
                        deviceInfoSet,
                        nint.Zero,
                        ref hidGuid,
                        index,
                        ref interfaceData))
                {
                    break;
                }

                index++;

                string? devicePath = GetDeviceInterfacePath(deviceInfoSet, ref interfaceData);
                if (string.IsNullOrWhiteSpace(devicePath))
                {
                    continue;
                }

                if (MatchesStreamDeckV2(devicePath))
                {
                    results.Add(devicePath);
                }
            }
        }
        finally
        {
            NativeHid.SetupDiDestroyDeviceInfoList(deviceInfoSet);
        }

        return results;
    }

    public IStreamDeckDevice Open(string devicePath) => new HidStreamDeckDevice(devicePath);

    private static string? GetDeviceInterfacePath(nint deviceInfoSet, ref NativeHid.SP_DEVICE_INTERFACE_DATA interfaceData)
    {
        NativeHid.SetupDiGetDeviceInterfaceDetail(
            deviceInfoSet,
            ref interfaceData,
            nint.Zero,
            0,
            out int requiredSize,
            nint.Zero);

        if (requiredSize <= 4)
        {
            return null;
        }

        nint detailBuffer = Marshal.AllocHGlobal(requiredSize);
        try
        {
            // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize is 8 on 64-bit Windows and 6 on 32-bit Windows.
            int cbSize = nint.Size == 8 ? 8 : 6;
            Marshal.WriteInt32(detailBuffer, 0, cbSize);

            if (!NativeHid.SetupDiGetDeviceInterfaceDetail(
                    deviceInfoSet,
                    ref interfaceData,
                    detailBuffer,
                    requiredSize,
                    out _,
                    nint.Zero))
            {
                return null;
            }

            return Marshal.PtrToStringUni(detailBuffer + 4);
        }
        finally
        {
            Marshal.FreeHGlobal(detailBuffer);
        }
    }

    private static bool MatchesStreamDeckV2(string devicePath)
    {
        // Opening with desiredAccess = 0 queries attributes/capabilities without requiring exclusive I/O.
        nint handle = NativeHid.CreateFile(
            devicePath,
            0,
            NativeHid.FileShareRead | NativeHid.FileShareWrite,
            nint.Zero,
            NativeHid.OpenExisting,
            0,
            nint.Zero);

        if (handle == NativeHid.InvalidHandleValue || handle == nint.Zero)
        {
            return false;
        }

        try
        {
            var attributes = new NativeHid.HIDD_ATTRIBUTES
            {
                Size = Marshal.SizeOf<NativeHid.HIDD_ATTRIBUTES>()
            };

            if (!NativeHid.HidD_GetAttributes(handle, ref attributes))
            {
                return false;
            }

            if (attributes.VendorID != StreamDeckV2Protocol.VendorId ||
                attributes.ProductID != StreamDeckV2Protocol.ProductId)
            {
                return false;
            }

            if (!NativeHid.HidD_GetPreparsedData(handle, out nint preparsedData) || preparsedData == nint.Zero)
            {
                return false;
            }

            try
            {
                int status = NativeHid.HidP_GetCaps(preparsedData, out NativeHid.HIDP_CAPS caps);
                if (status != NativeHid.HidpStatusSuccess)
                {
                    return false;
                }

                return caps.UsagePage == StreamDeckV2Protocol.UsagePage &&
                       caps.Usage == StreamDeckV2Protocol.Usage &&
                       caps.InputReportByteLength >= 4 + StreamDeckV2Protocol.KeyCount &&
                       caps.OutputReportByteLength == StreamDeckV2Protocol.OutputReportLength &&
                       caps.FeatureReportByteLength == StreamDeckV2Protocol.FeatureReportLength;
            }
            finally
            {
                NativeHid.HidD_FreePreparsedData(preparsedData);
            }
        }
        finally
        {
            NativeHid.CloseHandle(handle);
        }
    }
}

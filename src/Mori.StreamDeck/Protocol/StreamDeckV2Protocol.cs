using System.Text;

namespace Mori.StreamDeck.Protocol;

/// <summary>
/// Pure protocol framing and parsing for the Elgato Stream Deck Original V2
/// (VID 0x0FD9, PID 0x006D, 15 keys in a 5x3 grid, 72x72 JPEG LCD tiles).
/// </summary>
public static class StreamDeckV2Protocol
{
    public const ushort VendorId = 0x0FD9;
    public const ushort ProductId = 0x006D;
    public const ushort UsagePage = 0x000C;
    public const ushort Usage = 0x0001;

    public const string ModelName = "Stream Deck Original V2";

    public const int Columns = 5;
    public const int Rows = 3;
    public const int KeyCount = Columns * Rows; // 15

    public const int KeyImageWidth = 72;
    public const int KeyImageHeight = 72;

    public const int InputReportLength = 512;
    public const int OutputReportLength = 1024;
    public const int FeatureReportLength = 32;

    public const int ImageHeaderLength = 8;
    public const int MaxImagePayloadPerPacket = OutputReportLength - ImageHeaderLength; // 1016

    public const byte InputReportId = 0x01;
    public const byte OutputReportId = 0x02;
    public const byte OutputCommandSetImage = 0x07;

    public const byte FeatureReportIdCommand = 0x03;
    public const byte FeatureCommandReset = 0x02;
    public const byte FeatureCommandBrightness = 0x08;
    public const byte FeatureReportIdFirmware = 0x05;
    public const byte FeatureReportIdSerial = 0x06;

    /// <summary>
    /// Builds a 32-byte Feature Report to set display brightness (clamped to 0..100).
    /// </summary>
    public static byte[] BuildSetBrightnessReport(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        byte[] report = new byte[FeatureReportLength];
        report[0] = FeatureReportIdCommand;
        report[1] = FeatureCommandBrightness;
        report[2] = (byte)clamped;
        return report;
    }

    /// <summary>
    /// Builds a 32-byte Feature Report to reset the Stream Deck to its default state.
    /// </summary>
    public static byte[] BuildResetReport()
    {
        byte[] report = new byte[FeatureReportLength];
        report[0] = FeatureReportIdCommand;
        report[1] = FeatureCommandReset;
        return report;
    }

    /// <summary>
    /// Builds a 32-byte Feature Report buffer initialized for reading firmware version (Report ID 0x05).
    /// </summary>
    public static byte[] BuildFirmwareFeatureRequest()
    {
        byte[] report = new byte[FeatureReportLength];
        report[0] = FeatureReportIdFirmware;
        return report;
    }

    /// <summary>
    /// Builds a 32-byte Feature Report buffer initialized for reading serial number (Report ID 0x06).
    /// </summary>
    public static byte[] BuildSerialFeatureRequest()
    {
        byte[] report = new byte[FeatureReportLength];
        report[0] = FeatureReportIdSerial;
        return report;
    }

    /// <summary>
    /// Parses the ASCII firmware version string starting at byte offset 6 of Feature Report 0x05.
    /// </summary>
    public static string ParseFirmwareVersion(ReadOnlySpan<byte> report)
    {
        const int offset = 6;
        if (report.Length <= offset)
        {
            return string.Empty;
        }

        ReadOnlySpan<byte> slice = report[offset..];
        int nullIndex = slice.IndexOf((byte)0);
        if (nullIndex >= 0)
        {
            slice = slice[..nullIndex];
        }

        return Encoding.ASCII.GetString(slice).Trim();
    }

    /// <summary>
    /// Parses the ASCII serial number from Feature Report 0x06 (length at byte 1, data starting at byte 2).
    /// </summary>
    public static string ParseSerialNumber(ReadOnlySpan<byte> report)
    {
        const int offset = 2;
        if (report.Length <= offset)
        {
            return string.Empty;
        }

        int declaredLength = report[1];
        int maxAvailable = report.Length - offset;
        int length = declaredLength > 0 ? Math.Min(declaredLength, maxAvailable) : maxAvailable;

        ReadOnlySpan<byte> slice = report.Slice(offset, length);
        int nullIndex = slice.IndexOf((byte)0);
        if (nullIndex >= 0)
        {
            slice = slice[..nullIndex];
        }

        return Encoding.ASCII.GetString(slice).Trim();
    }

    /// <summary>
    /// Parses a 512-byte HID Input Report into 15 key pressed states (left-to-right, top-to-bottom).
    /// </summary>
    public static bool TryParseKeyStates(ReadOnlySpan<byte> inputReport, Span<bool> keyStates)
    {
        if (keyStates.Length < KeyCount)
        {
            throw new ArgumentException($"Destination span must hold at least {KeyCount} key states.", nameof(keyStates));
        }

        if (inputReport.Length < 4 + KeyCount)
        {
            return false;
        }

        if (inputReport[0] != InputReportId || inputReport[1] != 0x00)
        {
            return false;
        }

        int reportedKeyCount = inputReport[2] | (inputReport[3] << 8);
        if (reportedKeyCount != KeyCount)
        {
            return false;
        }

        for (int i = 0; i < KeyCount; i++)
        {
            keyStates[i] = inputReport[4 + i] != 0x00;
        }

        return true;
    }

    /// <summary>
    /// Splits a 72x72 180Â°-rotated JPEG payload into 1024-byte HID Output Report packets for the given key index (0..14).
    /// </summary>
    public static IReadOnlyList<byte[]> BuildKeyImagePackets(int keyIndex, ReadOnlySpan<byte> jpegBytes)
    {
        if (keyIndex < 0 || keyIndex >= KeyCount)
        {
            throw new ArgumentOutOfRangeException(nameof(keyIndex), keyIndex, $"Key index must be between 0 and {KeyCount - 1}.");
        }

        if (jpegBytes.IsEmpty)
        {
            throw new ArgumentException("JPEG image payload cannot be empty.", nameof(jpegBytes));
        }

        int totalPackets = (jpegBytes.Length + MaxImagePayloadPerPacket - 1) / MaxImagePayloadPerPacket;
        var packets = new List<byte[]>(totalPackets);

        int offset = 0;
        for (int pageNum = 0; pageNum < totalPackets; pageNum++)
        {
            int remaining = jpegBytes.Length - offset;
            int chunkLen = Math.Min(remaining, MaxImagePayloadPerPacket);
            bool isLast = pageNum == totalPackets - 1;

            byte[] packet = new byte[OutputReportLength];
            packet[0] = OutputReportId;
            packet[1] = OutputCommandSetImage;
            packet[2] = (byte)keyIndex;
            packet[3] = (byte)(isLast ? 1 : 0);
            packet[4] = (byte)(chunkLen & 0xFF);
            packet[5] = (byte)((chunkLen >> 8) & 0xFF);
            packet[6] = (byte)(pageNum & 0xFF);
            packet[7] = (byte)((pageNum >> 8) & 0xFF);

            jpegBytes.Slice(offset, chunkLen).CopyTo(packet.AsSpan(ImageHeaderLength, chunkLen));
            packets.Add(packet);
            offset += chunkLen;
        }

        return packets;
    }
}

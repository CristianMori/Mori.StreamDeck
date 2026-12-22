using System.Text;
using StreamDeck.Core.Protocol;
using Xunit;

namespace StreamDeck.Core.Tests;

public sealed class StreamDeckV2ProtocolTests
{
    [Theory]
    [InlineData(-10, 0)]
    [InlineData(0, 0)]
    [InlineData(55, 55)]
    [InlineData(100, 100)]
    [InlineData(150, 100)]
    public void BuildSetBrightnessReport_ClampsAndFormats32Bytes(int inputPercent, byte expectedByte)
    {
        byte[] report = StreamDeckV2Protocol.BuildSetBrightnessReport(inputPercent);

        Assert.Equal(StreamDeckV2Protocol.FeatureReportLength, report.Length);
        Assert.Equal(0x03, report[0]);
        Assert.Equal(0x08, report[1]);
        Assert.Equal(expectedByte, report[2]);
        Assert.All(report.Skip(3), b => Assert.Equal(0, b));
    }

    [Fact]
    public void BuildResetReport_Formats32ByteCommand()
    {
        byte[] report = StreamDeckV2Protocol.BuildResetReport();

        Assert.Equal(StreamDeckV2Protocol.FeatureReportLength, report.Length);
        Assert.Equal(0x03, report[0]);
        Assert.Equal(0x02, report[1]);
        Assert.All(report.Skip(2), b => Assert.Equal(0, b));
    }

    [Fact]
    public void ParseFirmwareVersion_ExtractsAsciiAtOffset6()
    {
        byte[] report = new byte[StreamDeckV2Protocol.FeatureReportLength];
        report[0] = 0x05;
        Encoding.ASCII.GetBytes("1.02.005").CopyTo(report, 6);

        string version = StreamDeckV2Protocol.ParseFirmwareVersion(report);

        Assert.Equal("1.02.005", version);
    }

    [Fact]
    public void ParseSerialNumber_UsesLengthByteAndStripsTrailingNulls()
    {
        byte[] report = new byte[StreamDeckV2Protocol.FeatureReportLength];
        report[0] = 0x06;
        report[1] = 12;
        Encoding.ASCII.GetBytes("DL12A3456789").CopyTo(report, 2);

        string serial = StreamDeckV2Protocol.ParseSerialNumber(report);

        Assert.Equal("DL12A3456789", serial);
    }

    [Fact]
    public void TryParseKeyStates_ParsesValid512ByteInputReport()
    {
        byte[] input = new byte[StreamDeckV2Protocol.InputReportLength];
        input[0] = 0x01;
        input[1] = 0x00;
        input[2] = 15; // LE key count = 15
        input[3] = 0;
        input[4 + 0] = 0x01;  // Key 0 pressed
        input[4 + 7] = 0x01;  // Key 7 pressed
        input[4 + 14] = 0x01; // Key 14 pressed

        bool[] states = new bool[StreamDeckV2Protocol.KeyCount];
        bool ok = StreamDeckV2Protocol.TryParseKeyStates(input, states);

        Assert.True(ok);
        for (int i = 0; i < StreamDeckV2Protocol.KeyCount; i++)
        {
            bool expected = i is 0 or 7 or 14;
            Assert.Equal(expected, states[i]);
        }
    }

    [Fact]
    public void TryParseKeyStates_RejectsInvalidHeaderOrKeyCount()
    {
        bool[] states = new bool[StreamDeckV2Protocol.KeyCount];

        byte[] badReportId = new byte[64];
        badReportId[0] = 0x02;
        badReportId[2] = 15;
        Assert.False(StreamDeckV2Protocol.TryParseKeyStates(badReportId, states));

        byte[] wrongCount = new byte[64];
        wrongCount[0] = 0x01;
        wrongCount[2] = 32;
        Assert.False(StreamDeckV2Protocol.TryParseKeyStates(wrongCount, states));

        byte[] tooShort = new byte[10];
        tooShort[0] = 0x01;
        tooShort[2] = 15;
        Assert.False(StreamDeckV2Protocol.TryParseKeyStates(tooShort, states));
    }

    [Theory]
    [InlineData(100, 1)]
    [InlineData(1016, 1)]
    [InlineData(1017, 2)]
    [InlineData(2032, 2)]
    [InlineData(2500, 3)]
    public void BuildKeyImagePackets_ChunksReassembleLosslesslyWithValidHeaders(int payloadSize, int expectedPackets)
    {
        byte[] payload = new byte[payloadSize];
        for (int i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)((i * 31 + 7) & 0xFF);
        }

        IReadOnlyList<byte[]> packets = StreamDeckV2Protocol.BuildKeyImagePackets(keyIndex: 9, payload);

        Assert.Equal(expectedPackets, packets.Count);

        using var reassembled = new MemoryStream();
        for (int page = 0; page < packets.Count; page++)
        {
            byte[] pkt = packets[page];
            Assert.Equal(StreamDeckV2Protocol.OutputReportLength, pkt.Length);
            Assert.Equal(0x02, pkt[0]);
            Assert.Equal(0x07, pkt[1]);
            Assert.Equal(9, pkt[2]);

            bool isLast = page == packets.Count - 1;
            Assert.Equal(isLast ? 1 : 0, pkt[3]);

            int chunkLen = pkt[4] | (pkt[5] << 8);
            int pageNum = pkt[6] | (pkt[7] << 8);
            Assert.Equal(page, pageNum);
            Assert.InRange(chunkLen, 1, StreamDeckV2Protocol.MaxImagePayloadPerPacket);

            reassembled.Write(pkt, StreamDeckV2Protocol.ImageHeaderLength, chunkLen);

            // Verify trailing bytes are zero-padded.
            for (int pad = StreamDeckV2Protocol.ImageHeaderLength + chunkLen; pad < pkt.Length; pad++)
            {
                Assert.Equal(0, pkt[pad]);
            }
        }

        Assert.Equal(payload, reassembled.ToArray());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(15)]
    public void BuildKeyImagePackets_ThrowsForOutOfRangeKeyIndex(int badIndex)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            StreamDeckV2Protocol.BuildKeyImagePackets(badIndex, [0xFF, 0xD8, 0xFF, 0xD9]));
    }

    [Fact]
    public void BuildKeyImagePackets_ThrowsForEmptyPayload()
    {
        Assert.Throws<ArgumentException>(() =>
            StreamDeckV2Protocol.BuildKeyImagePackets(0, ReadOnlySpan<byte>.Empty));
    }
}

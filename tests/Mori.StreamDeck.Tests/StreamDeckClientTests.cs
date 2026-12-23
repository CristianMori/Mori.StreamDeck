using SkiaSharp;
using Mori.StreamDeck.Controller;
using Mori.StreamDeck.Hid;
using Mori.StreamDeck.Models;
using Mori.StreamDeck.Protocol;
using Xunit;

namespace Mori.StreamDeck.Tests;

public sealed class StreamDeckClientTests
{
    [Fact]
    public void CreateController_WithDefaults_Initializes15Keys()
    {
        using DeckController controller = StreamDeckClient.CreateController();

        IReadOnlyList<KeyStateSnapshot> snapshot = controller.GetKeySnapshots();
        Assert.Equal(StreamDeckV2Protocol.KeyCount, snapshot.Count);
        Assert.False(controller.IsConnected);
    }

    [Fact]
    public void CreateController_WithCustomProfile_UsesCustomKeys()
    {
        List<KeyConfig> custom = Enumerable.Range(0, StreamDeckV2Protocol.KeyCount)
            .Select(i => new KeyConfig(i, $"Custom {i}", "Sub", "#10B981"))
            .ToList();

        using DeckController controller = StreamDeckClient.CreateController(custom, TimeSpan.FromSeconds(2));

        IReadOnlyList<KeyStateSnapshot> snapshot = controller.GetKeySnapshots();
        Assert.Equal("Custom 0", snapshot[0].Config.Label);
        Assert.Equal("Custom 14", snapshot[14].Config.Label);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Open_WithInvalidPath_ThrowsArgumentException(string path)
    {
        Assert.Throws<ArgumentException>(() => StreamDeckClient.Open(path));
    }

    [Fact]
    public void ListDevices_ReturnsEnumeratedDevicePaths()
    {
        var discovery = new StubDiscovery(["\\\\?\\hid#vid_0fd9&pid_006d#1", "\\\\?\\hid#vid_0fd9&pid_006d#2"]);

        IReadOnlyList<string> paths = StreamDeckClient.ListDevices(discovery);

        Assert.Equal(2, paths.Count);
        Assert.Equal("\\\\?\\hid#vid_0fd9&pid_006d#1", paths[0]);
    }

    [Fact]
    public void OpenFirst_WhenNoDevicesConnected_ThrowsInvalidOperationException()
    {
        var discovery = new StubDiscovery([]);

        Assert.Throws<InvalidOperationException>(() => StreamDeckClient.OpenFirst(discovery));
    }

    [Fact]
    public void OpenFirst_WhenDeviceConnected_OpensFirstDevice()
    {
        var discovery = new StubDiscovery(["path-a", "path-b"]);

        using IStreamDeckDevice device = StreamDeckClient.OpenFirst(discovery);

        Assert.Equal("path-a", device.Info.DevicePath);
        Assert.True(device.IsConnected);
    }

    [Fact]
    public void SetKeyImageFromBitmapBytes_EncodesAndSendsJpegToDevice()
    {
        var device = new StubDevice("path-a");
        using var bmp = new SKBitmap(32, 32, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.Green);
        }

        using SKImage img = SKImage.FromBitmap(bmp);
        using SKData png = img.Encode(SKEncodedImageFormat.Png, 100);

        device.SetKeyImageFromBitmapBytes(3, png.AsSpan());

        Assert.Equal(3, device.LastKeyIndex);
        Assert.NotNull(device.LastJpegBytes);
        Assert.Equal(0xFF, device.LastJpegBytes![0]);
        Assert.Equal(0xD8, device.LastJpegBytes[1]);
    }

    private sealed class StubDiscovery : IStreamDeckDeviceDiscovery
    {
        private readonly IReadOnlyList<string> _paths;

        public StubDiscovery(IReadOnlyList<string> paths) => _paths = paths;

        public IReadOnlyList<string> EnumerateDevicePaths() => _paths;

        public IStreamDeckDevice Open(string devicePath) => new StubDevice(devicePath);
    }

    private sealed class StubDevice : IStreamDeckDevice
    {
        public StubDevice(string devicePath)
        {
            Info = new StreamDeckDeviceInfo(
                DevicePath: devicePath,
                ModelName: StreamDeckV2Protocol.ModelName,
                VendorId: StreamDeckV2Protocol.VendorId,
                ProductId: StreamDeckV2Protocol.ProductId,
                FirmwareVersion: "1.02.005",
                SerialNumber: "TEST1234");
        }

        public bool IsConnected { get; private set; } = true;
        public StreamDeckDeviceInfo Info { get; }
        public int? LastKeyIndex { get; private set; }
        public byte[]? LastJpegBytes { get; private set; }

        public event EventHandler<KeyStatesChangedEventArgs>? KeyStatesChanged
        {
            add { }
            remove { }
        }

        public event EventHandler? Disconnected
        {
            add { }
            remove { }
        }

        public void SetBrightness(int percent) { }

        public void SetKeyImage(int keyIndex, ReadOnlySpan<byte> jpegBytes)
        {
            LastKeyIndex = keyIndex;
            LastJpegBytes = jpegBytes.ToArray();
        }

        public void Reset() { }

        public void Dispose() => IsConnected = false;
    }
}

using System.Collections.Concurrent;
using Mori.StreamDeck.Actions;
using Mori.StreamDeck.Controller;
using Mori.StreamDeck.Hid;
using Mori.StreamDeck.Models;
using Mori.StreamDeck.Protocol;
using Mori.StreamDeck.Rendering;
using Xunit;

namespace Mori.StreamDeck.Tests;

public sealed class DeckControllerTests
{
    private sealed class FakeStreamDeckDevice : IStreamDeckDevice
    {
        private bool _connected = true;

        public FakeStreamDeckDevice(string path = @"\\?\hid#vid_0fd9&pid_006d#fake")
        {
            Info = new StreamDeckDeviceInfo(
                DevicePath: path,
                ModelName: StreamDeckV2Protocol.ModelName,
                VendorId: StreamDeckV2Protocol.VendorId,
                ProductId: StreamDeckV2Protocol.ProductId,
                FirmwareVersion: "1.02.005",
                SerialNumber: "TEST12345678");
        }

        public bool IsConnected => _connected;
        public StreamDeckDeviceInfo Info { get; }

        public ConcurrentQueue<int> BrightnessWrites { get; } = new();
        public ConcurrentQueue<(int KeyIndex, byte[] Jpeg)> ImageWrites { get; } = new();
        public int ResetCount { get; private set; }
        public bool Disposed { get; private set; }

        public event EventHandler<KeyStatesChangedEventArgs>? KeyStatesChanged;
        public event EventHandler? Disconnected;

        public void SetBrightness(int percent) => BrightnessWrites.Enqueue(percent);

        public void SetKeyImage(int keyIndex, ReadOnlySpan<byte> jpegBytes)
            => ImageWrites.Enqueue((keyIndex, jpegBytes.ToArray()));

        public void Reset() => ResetCount++;

        public void RaiseHardwareKeys(params int[] pressedIndices)
        {
            bool[] states = new bool[StreamDeckV2Protocol.KeyCount];
            foreach (int idx in pressedIndices)
            {
                states[idx] = true;
            }

            KeyStatesChanged?.Invoke(this, new KeyStatesChangedEventArgs(states));
        }

        public void SimulateUnplug()
        {
            _connected = false;
            Disconnected?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            _connected = false;
            Disposed = true;
        }
    }

    private sealed class FakeDiscovery : IStreamDeckDeviceDiscovery
    {
        public bool DevicePresent { get; set; }
        public List<FakeStreamDeckDevice> OpenedDevices { get; } = [];

        public IReadOnlyList<string> EnumerateDevicePaths()
            => DevicePresent ? [@"\\?\hid#vid_0fd9&pid_006d#fake"] : [];

        public IStreamDeckDevice Open(string devicePath)
        {
            var device = new FakeStreamDeckDevice(devicePath);
            OpenedDevices.Add(device);
            return device;
        }
    }

    private sealed class FastStubRenderer : IKeyTileRenderer
    {
        public RenderedKeyTile Render(KeyConfig config, bool isPressed, bool isToggled, int pressCount)
        {
            byte[] marker = [(byte)config.Index, (byte)(isPressed ? 1 : 0), (byte)(isToggled ? 1 : 0), (byte)config.Label.Length];
            return new RenderedKeyTile(marker, marker);
        }

        public RenderedKeyTile RenderBlank() => new([0x00], [0x00]);
    }

    [Fact]
    public async Task ConnectDisconnectReconnect_SyncsBrightnessAndAll15Keys()
    {
        var discovery = new FakeDiscovery { DevicePresent = true };
        using var controller = new DeckController(
            discovery,
            new FastStubRenderer(),
            hotPlugPollInterval: TimeSpan.FromMilliseconds(50));

        var connectionStates = new List<bool>();
        controller.ConnectionChanged += (_, e) => connectionStates.Add(e.IsConnected);

        controller.Start();
        await controller.FlushPendingHardwareWritesAsync();

        Assert.True(controller.IsConnected);
        Assert.Single(discovery.OpenedDevices);
        FakeStreamDeckDevice first = discovery.OpenedDevices[0];
        Assert.Contains(80, first.BrightnessWrites);
        Assert.Equal(15, first.ImageWrites.Select(w => w.KeyIndex).Distinct().Count());

        // Simulate hot-unplug while a key is physically pressed -> should disconnect & release key cleanly.
        first.RaiseHardwareKeys(4);
        Assert.True(controller.GetKeySnapshot(4).IsPressed);

        discovery.DevicePresent = false;
        first.SimulateUnplug();
        Assert.False(controller.IsConnected);
        Assert.False(controller.GetKeySnapshot(4).IsPressed);

        // Simulate replug -> controller reconnects and restores brightness + all 15 keys.
        controller.SetBrightness(65);
        discovery.DevicePresent = true;
        Assert.True(controller.TryConnectOnce());
        await controller.FlushPendingHardwareWritesAsync();

        Assert.True(controller.IsConnected);
        Assert.Equal(2, discovery.OpenedDevices.Count);
        FakeStreamDeckDevice second = discovery.OpenedDevices[1];
        Assert.Contains(65, second.BrightnessWrites);
        Assert.Equal(15, second.ImageWrites.Select(w => w.KeyIndex).Distinct().Count());
        Assert.Equal([true, false, true], connectionStates);
    }

    [Fact]
    public async Task HardwareAndGuiPressRelease_TrackHoldDurationToggleAndPushLcdUpdates()
    {
        DateTimeOffset now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var discovery = new FakeDiscovery { DevicePresent = true };
        using var controller = new DeckController(
            discovery,
            new FastStubRenderer(),
            hotPlugPollInterval: TimeSpan.FromSeconds(10),
            clock: () => now);

        var events = new List<KeyEventRecord>();
        controller.KeyEventRecorded += (_, rec) => events.Add(rec);

        controller.Start();
        await controller.FlushPendingHardwareWritesAsync();

        FakeStreamDeckDevice device = discovery.OpenedDevices[0];
        device.ImageWrites.Clear();

        // Key 2 is pre-configured with IsToggleMode = true in DefaultDeckProfile.
        device.RaiseHardwareKeys(2);
        Assert.True(controller.GetKeySnapshot(2).IsPressed);
        Assert.True(controller.GetKeySnapshot(2).IsToggled);
        Assert.Equal(1, controller.GetKeySnapshot(2).PressCount);

        now = now.AddMilliseconds(245);
        device.RaiseHardwareKeys(); // release all

        KeyStateSnapshot afterHwRelease = controller.GetKeySnapshot(2);
        Assert.False(afterHwRelease.IsPressed);
        Assert.True(afterHwRelease.IsToggled);
        Assert.Equal(TimeSpan.FromMilliseconds(245), afterHwRelease.LastHoldDuration);

        // Second press via GUI toggles it back OFF through the exact same pipeline.
        now = now.AddMilliseconds(500);
        controller.SimulateKeyPress(2);
        Assert.True(controller.GetKeySnapshot(2).IsPressed);
        Assert.False(controller.GetKeySnapshot(2).IsToggled);
        Assert.Equal(2, controller.GetKeySnapshot(2).PressCount);

        now = now.AddMilliseconds(110);
        controller.SimulateKeyRelease(2);
        await controller.FlushPendingHardwareWritesAsync();

        Assert.False(controller.GetKeySnapshot(2).IsPressed);
        Assert.Equal(TimeSpan.FromMilliseconds(110), controller.GetKeySnapshot(2).LastHoldDuration);

        Assert.Equal(4, events.Count);
        Assert.Equal(KeyInputSource.Hardware, events[0].Source);
        Assert.True(events[0].IsPressed);
        Assert.Equal(KeyInputSource.Hardware, events[1].Source);
        Assert.False(events[1].IsPressed);
        Assert.Equal(TimeSpan.FromMilliseconds(245), events[1].HoldDuration);

        Assert.Equal(KeyInputSource.Gui, events[2].Source);
        Assert.True(events[2].IsPressed);
        Assert.Equal(KeyInputSource.Gui, events[3].Source);
        Assert.False(events[3].IsPressed);
        Assert.Equal(TimeSpan.FromMilliseconds(110), events[3].HoldDuration);

        // Hardware received updated tile pushes for key 2.
        Assert.Contains(device.ImageWrites, w => w.KeyIndex == 2);
    }

    [Fact]
    public async Task UpdateKeyConfig_RerendersAndPushesUpdatedImageToHardware()
    {
        var discovery = new FakeDiscovery { DevicePresent = true };
        using var controller = new DeckController(discovery, new FastStubRenderer(), hotPlugPollInterval: TimeSpan.FromSeconds(10));
        controller.Start();
        await controller.FlushPendingHardwareWritesAsync();

        FakeStreamDeckDevice device = discovery.OpenedDevices[0];
        device.ImageWrites.Clear();

        KeyConfig updated = new(5, "Build", "Release", "#22C55E", IsToggleMode: true);
        controller.UpdateKeyConfig(5, updated);
        await controller.FlushPendingHardwareWritesAsync();

        KeyStateSnapshot snapshot = controller.GetKeySnapshot(5);
        Assert.Equal("Build", snapshot.Config.Label);
        Assert.Equal("Release", snapshot.Config.Subtitle);
        Assert.True(snapshot.Config.IsToggleMode);
        Assert.Contains(device.ImageWrites, w => w.KeyIndex == 5 && w.Jpeg[3] == "Build".Length);
    }

    [Fact]
    public async Task KeyActionHook_IsInvokedAndErrorsAreIsolated()
    {
        var discovery = new FakeDiscovery { DevicePresent = false };
        var invokedTcs = new TaskCompletionSource<KeyActionContext>();
        var errorTcs = new TaskCompletionSource<Exception>();

        var keys = DefaultDeckProfile.CreateDefaultKeys().ToList();
        keys[0] = keys[0] with
        {
            Action = new DelegateKeyAction("GoodAction", ctx => invokedTcs.TrySetResult(ctx))
        };
        keys[1] = keys[1] with
        {
            Action = new DelegateKeyAction("FaultyAction", _ => throw new InvalidOperationException("Boom"))
        };

        using var controller = new DeckController(discovery, new FastStubRenderer(), keys, TimeSpan.FromSeconds(10));
        controller.ActionError += (_, ex) => errorTcs.TrySetResult(ex);
        controller.Start();

        controller.SimulateKeyPress(0);
        KeyActionContext ctx = await invokedTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(0, ctx.KeyIndex);
        Assert.True(ctx.IsPressed);
        Assert.Equal(KeyInputSource.Gui, ctx.Source);

        controller.SimulateKeyPress(1);
        Exception err = await errorTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.IsType<InvalidOperationException>(err);
        Assert.Equal(1, controller.GetKeySnapshot(1).PressCount);
    }

    [Fact]
    public async Task ResetDeck_ClearsRuntimeStatsAndResetsHardware()
    {
        var discovery = new FakeDiscovery { DevicePresent = true };
        using var controller = new DeckController(discovery, new FastStubRenderer(), hotPlugPollInterval: TimeSpan.FromSeconds(10));
        controller.Start();
        await controller.FlushPendingHardwareWritesAsync();

        controller.SimulateKeyPress(2);
        controller.SimulateKeyRelease(2);
        await controller.FlushPendingHardwareWritesAsync();
        Assert.Equal(1, controller.GetKeySnapshot(2).PressCount);
        Assert.True(controller.GetKeySnapshot(2).IsToggled);

        FakeStreamDeckDevice device = discovery.OpenedDevices[0];
        device.ImageWrites.Clear();

        controller.ResetDeck();
        await controller.FlushPendingHardwareWritesAsync();

        Assert.Equal(0, controller.GetKeySnapshot(2).PressCount);
        Assert.False(controller.GetKeySnapshot(2).IsToggled);
        Assert.Equal(1, device.ResetCount);
        Assert.Equal(15, device.ImageWrites.Count);
    }
}

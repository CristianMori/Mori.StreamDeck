using Mori.StreamDeck.Controller;
using Mori.StreamDeck.Hid;
using Mori.StreamDeck.Models;
using Mori.StreamDeck.Rendering;

namespace Mori.StreamDeck;

/// <summary>
/// High-level entry point for discovering, opening, and controlling Elgato Stream Deck Original V2 devices.
/// </summary>
public static class StreamDeckClient
{
    /// <summary>
    /// Enumerates the HID device paths of all connected Elgato Stream Deck Original V2 devices.
    /// </summary>
    public static IReadOnlyList<string> ListDevices()
        => ListDevices(new HidDeviceEnumerator());

    /// <summary>
    /// Opens the first connected Elgato Stream Deck Original V2 device.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when no Stream Deck Original V2 device is connected.</exception>
    public static IStreamDeckDevice OpenFirst()
        => OpenFirst(new HidDeviceEnumerator());

    /// <summary>
    /// Opens an Elgato Stream Deck Original V2 device by its HID device path.
    /// </summary>
    public static IStreamDeckDevice Open(string devicePath)
        => Open(new HidDeviceEnumerator(), devicePath);

    /// <summary>
    /// Creates a managed <see cref="DeckController"/> wired with <see cref="HidDeviceEnumerator"/>
    /// and <see cref="KeyTileRenderer"/> for hot-plug recovery, key rendering, and action dispatch.
    /// </summary>
    public static DeckController CreateController(
        IReadOnlyList<KeyConfig>? initialProfile = null,
        TimeSpan? hotPlugPollInterval = null)
    {
        return new DeckController(
            new HidDeviceEnumerator(),
            new KeyTileRenderer(),
            initialProfile,
            hotPlugPollInterval);
    }

    /// <summary>
    /// Decodes an arbitrary image (PNG, JPEG, BMP, WebP, etc.), center-crops/resizes it to 72×72,
    /// rotates it 180° for the Stream Deck Original V2 LCD, and sends it to the specified key.
    /// </summary>
    public static void SetKeyImageFromBitmapBytes(
        this IStreamDeckDevice device,
        int keyIndex,
        ReadOnlySpan<byte> imageBytes,
        int quality = 90)
    {
        ArgumentNullException.ThrowIfNull(device);
        byte[] jpeg = KeyTileRenderer.EncodeImageToHardwareJpeg(imageBytes, quality);
        device.SetKeyImage(keyIndex, jpeg);
    }

    internal static IReadOnlyList<string> ListDevices(IStreamDeckDeviceDiscovery discovery)
    {
        ArgumentNullException.ThrowIfNull(discovery);
        return discovery.EnumerateDevicePaths();
    }

    internal static IStreamDeckDevice OpenFirst(IStreamDeckDeviceDiscovery discovery)
    {
        ArgumentNullException.ThrowIfNull(discovery);
        IReadOnlyList<string> paths = discovery.EnumerateDevicePaths();
        if (paths.Count == 0)
        {
            throw new InvalidOperationException("No Elgato Stream Deck Original V2 device found.");
        }

        return discovery.Open(paths[0]);
    }

    internal static IStreamDeckDevice Open(IStreamDeckDeviceDiscovery discovery, string devicePath)
    {
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        return discovery.Open(devicePath);
    }
}

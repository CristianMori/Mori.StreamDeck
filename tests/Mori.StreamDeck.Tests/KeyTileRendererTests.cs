using SkiaSharp;
using Mori.StreamDeck.Models;
using Mori.StreamDeck.Protocol;
using Mori.StreamDeck.Rendering;
using Xunit;

namespace Mori.StreamDeck.Tests;

public sealed class KeyTileRendererTests
{
    private readonly KeyTileRenderer _renderer = new();

    [Fact]
    public void Render_ProducesValid72x72PngAndRotated180Jpeg()
    {
        var config = new KeyConfig(0, "Test", "Sub", "#FF0000", IsToggleMode: false);

        RenderedKeyTile tile = _renderer.Render(config, isPressed: false, isToggled: false, pressCount: 0);

        Assert.NotEmpty(tile.PreviewPngBytes);
        Assert.NotEmpty(tile.HardwareJpegBytes);

        // PNG magic header & JPEG SOI/EOI markers
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, tile.PreviewPngBytes[..4]);
        Assert.Equal(0xFF, tile.HardwareJpegBytes[0]);
        Assert.Equal(0xD8, tile.HardwareJpegBytes[1]);

        using SKBitmap pngBitmap = SKBitmap.Decode(tile.PreviewPngBytes);
        using SKBitmap jpgBitmap = SKBitmap.Decode(tile.HardwareJpegBytes);

        Assert.Equal(StreamDeckV2Protocol.KeyImageWidth, pngBitmap.Width);
        Assert.Equal(StreamDeckV2Protocol.KeyImageHeight, pngBitmap.Height);
        Assert.Equal(StreamDeckV2Protocol.KeyImageWidth, jpgBitmap.Width);
        Assert.Equal(StreamDeckV2Protocol.KeyImageHeight, jpgBitmap.Height);

        // The idle tile draws a bright red accent bar near the TOP (y = 4) and dark background near the BOTTOM (y = 67).
        // After 180-degree rotation for the physical Stream Deck LCD, the red accent bar must appear near the BOTTOM (y = 67)
        // and the TOP (y = 4) must be dark!
        SKColor pngTop = pngBitmap.GetPixel(36, 4);
        SKColor pngBottom = pngBitmap.GetPixel(36, 67);
        SKColor jpgTop = jpgBitmap.GetPixel(36, 4);
        SKColor jpgBottom = jpgBitmap.GetPixel(36, 67);

        Assert.True(pngTop.Red > 180 && pngTop.Red > pngTop.Blue + 100, $"Expected red top accent bar in upright PNG, got {pngTop}");
        Assert.True(pngBottom.Red < 80, $"Expected dark bottom in upright PNG, got {pngBottom}");

        Assert.True(jpgBottom.Red > 160 && jpgBottom.Red > jpgBottom.Blue + 80, $"Expected red accent bar rotated to bottom in hardware JPEG, got {jpgBottom}");
        Assert.True(jpgTop.Red < 80, $"Expected dark top in rotated hardware JPEG, got {jpgTop}");
    }

    [Fact]
    public void Render_VisuallyDifferentiatesIdleToggledAndPressedStates()
    {
        var config = new KeyConfig(2, "Mic", "Toggle", "#10B981", IsToggleMode: true);

        RenderedKeyTile idle = _renderer.Render(config, isPressed: false, isToggled: false, pressCount: 0);
        RenderedKeyTile toggled = _renderer.Render(config, isPressed: false, isToggled: true, pressCount: 1);
        RenderedKeyTile pressed = _renderer.Render(config, isPressed: true, isToggled: true, pressCount: 2);

        Assert.NotEqual(idle.PreviewPngBytes, toggled.PreviewPngBytes);
        Assert.NotEqual(idle.PreviewPngBytes, pressed.PreviewPngBytes);
        Assert.NotEqual(toggled.PreviewPngBytes, pressed.PreviewPngBytes);

        // Pressed tile should be noticeably brighter than Idle tile.
        double idleLum = ComputeMeanLuminance(idle.PreviewPngBytes);
        double toggledLum = ComputeMeanLuminance(toggled.PreviewPngBytes);
        double pressedLum = ComputeMeanLuminance(pressed.PreviewPngBytes);

        Assert.True(toggledLum > idleLum + 5, $"Expected toggled ({toggledLum:F1}) brighter than idle ({idleLum:F1})");
        Assert.True(pressedLum > toggledLum + 20, $"Expected pressed ({pressedLum:F1}) noticeably brighter than toggled ({toggledLum:F1})");
    }

    [Fact]
    public void RenderBlank_ProducesValid72x72Images()
    {
        RenderedKeyTile blank = _renderer.RenderBlank();

        using SKBitmap png = SKBitmap.Decode(blank.PreviewPngBytes);
        using SKBitmap jpg = SKBitmap.Decode(blank.HardwareJpegBytes);

        Assert.Equal(72, png.Width);
        Assert.Equal(72, png.Height);
        Assert.Equal(72, jpg.Width);
        Assert.Equal(72, jpg.Height);
        Assert.Equal(0, png.GetPixel(36, 36).Red);
        Assert.Equal(0, png.GetPixel(36, 36).Green);
        Assert.Equal(0, png.GetPixel(36, 36).Blue);
    }

    [Fact]
    public void Render_IsThreadSafeAcrossConcurrentCalls()
    {
        IReadOnlyList<KeyConfig> keys = DefaultDeckProfile.CreateDefaultKeys();
        var tiles = new RenderedKeyTile[keys.Count];

        Parallel.For(0, keys.Count, i =>
        {
            tiles[i] = _renderer.Render(keys[i], isPressed: i % 3 == 0, isToggled: i % 2 == 0, pressCount: i);
        });

        Assert.All(tiles, tile =>
        {
            Assert.NotNull(tile);
            Assert.NotEmpty(tile.PreviewPngBytes);
            Assert.NotEmpty(tile.HardwareJpegBytes);
        });
    }

    [Fact]
    public void EncodeImageToHardwareJpeg_CenterCropsResizesAndRotates180()
    {
        // Create a 160x80 PNG where top half is bright red and bottom half is bright blue.
        using var src = new SKBitmap(160, 80, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(src))
        {
            canvas.Clear(SKColors.Blue);
            using var redPaint = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(new SKRect(0, 0, 160, 40), redPaint);
        }

        using SKImage img = SKImage.FromBitmap(src);
        using SKData pngData = img.Encode(SKEncodedImageFormat.Png, 100);

        byte[] hardwareJpeg = KeyTileRenderer.EncodeImageToHardwareJpeg(pngData.AsSpan());

        Assert.NotEmpty(hardwareJpeg);
        Assert.Equal(0xFF, hardwareJpeg[0]);
        Assert.Equal(0xD8, hardwareJpeg[1]);

        using SKBitmap decoded = SKBitmap.Decode(hardwareJpeg);
        Assert.Equal(StreamDeckV2Protocol.KeyImageWidth, decoded.Width);
        Assert.Equal(StreamDeckV2Protocol.KeyImageHeight, decoded.Height);

        // Upright top was red, bottom was blue. After 180-degree rotation, top must be blue and bottom must be red.
        SKColor top = decoded.GetPixel(36, 10);
        SKColor bottom = decoded.GetPixel(36, 61);

        Assert.True(top.Blue > 180 && top.Red < 60, $"Expected blue at top after 180° rotation, got {top}");
        Assert.True(bottom.Red > 180 && bottom.Blue < 60, $"Expected red at bottom after 180° rotation, got {bottom}");
    }

    [Fact]
    public void EncodeImageToHardwareJpeg_ThrowsOnEmptyOrInvalidBytes()
    {
        Assert.Throws<ArgumentException>(() => KeyTileRenderer.EncodeImageToHardwareJpeg(ReadOnlySpan<byte>.Empty));
        Assert.Throws<ArgumentException>(() => KeyTileRenderer.EncodeImageToHardwareJpeg(new byte[] { 1, 2, 3, 4 }));
    }

    private static double ComputeMeanLuminance(byte[] pngBytes)
    {
        using SKBitmap bmp = SKBitmap.Decode(pngBytes);
        double sum = 0;
        int count = bmp.Width * bmp.Height;
        for (int y = 0; y < bmp.Height; y++)
        {
            for (int x = 0; x < bmp.Width; x++)
            {
                SKColor c = bmp.GetPixel(x, y);
                sum += 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;
            }
        }

        return sum / count;
    }
}

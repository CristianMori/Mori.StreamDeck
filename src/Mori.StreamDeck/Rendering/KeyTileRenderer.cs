using SkiaSharp;
using Mori.StreamDeck.Models;
using Mori.StreamDeck.Protocol;

namespace Mori.StreamDeck.Rendering;

public interface IKeyTileRenderer
{
    RenderedKeyTile Render(KeyConfig config, bool isPressed, bool isToggled, int pressCount);
    RenderedKeyTile RenderBlank();
}

/// <summary>
/// Thread-safe SkiaSharp renderer producing both an upright 72x72 PNG (for the WPF GUI)
/// and a 180-degree rotated 72x72 JPEG (for the physical Stream Deck Original V2 LCD).
/// </summary>
public sealed class KeyTileRenderer : IKeyTileRenderer
{
    private const int Size = StreamDeckV2Protocol.KeyImageWidth; // 72x72

    public RenderedKeyTile Render(KeyConfig config, bool isPressed, bool isToggled, int pressCount)
    {
        ArgumentNullException.ThrowIfNull(config);

        SKColor accent = ParseAccentColor(config.AccentColor);

        using var bitmap = new SKBitmap(Size, Size, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);

        DrawTile(canvas, config, accent, isPressed, isToggled);

        byte[] previewPng = EncodePng(bitmap);
        byte[] hardwareJpeg = EncodeRotated180Jpeg(bitmap, quality: 90);

        return new RenderedKeyTile(previewPng, hardwareJpeg);
    }

    public RenderedKeyTile RenderBlank()
    {
        using var bitmap = new SKBitmap(Size, Size, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);

        byte[] previewPng = EncodePng(bitmap);
        byte[] hardwareJpeg = EncodeRotated180Jpeg(bitmap, quality: 85);

        return new RenderedKeyTile(previewPng, hardwareJpeg);
    }

    /// <summary>
    /// Decodes an arbitrary image (PNG, JPEG, BMP, WebP, etc.), center-crops/resizes it to 72×72,
    /// and encodes it as a 180°-rotated JPEG ready for <see cref="Hid.IStreamDeckDevice.SetKeyImage"/>.
    /// </summary>
    public static byte[] EncodeImageToHardwareJpeg(ReadOnlySpan<byte> imageBytes, int quality = 90)
    {
        if (imageBytes.IsEmpty)
        {
            throw new ArgumentException("Image bytes cannot be empty.", nameof(imageBytes));
        }

        SKBitmap? decoded;
        try
        {
            decoded = SKBitmap.Decode(imageBytes);
        }
        catch (ArgumentNullException)
        {
            decoded = null;
        }

        using (decoded)
        {
            if (decoded is null || decoded.Width <= 0 || decoded.Height <= 0)
            {
                throw new ArgumentException("Failed to decode image bytes.", nameof(imageBytes));
            }

            // Center-crop square from source so aspect ratio is preserved without distortion.
            int cropSize = Math.Min(decoded.Width, decoded.Height);
            int cropX = (decoded.Width - cropSize) / 2;
            int cropY = (decoded.Height - cropSize) / 2;
            var srcRect = new SKRect(cropX, cropY, cropX + cropSize, cropY + cropSize);
            var dstRect = new SKRect(0, 0, Size, Size);

            using var upright = new SKBitmap(Size, Size, SKColorType.Rgba8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(upright))
            {
                canvas.Clear(SKColors.Black);
                using var image = SKImage.FromBitmap(decoded);
                using var paint = new SKPaint { IsAntialias = true };
                canvas.DrawImage(image, srcRect, dstRect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
            }

            return EncodeRotated180Jpeg(upright, Math.Clamp(quality, 1, 100));
        }
    }

    private static void DrawTile(SKCanvas canvas, KeyConfig config, SKColor accent, bool isPressed, bool isToggled)
    {
        canvas.Clear(new SKColor(10, 13, 18));

        var tileRect = new SKRoundRect(new SKRect(2, 2, Size - 2, Size - 2), 9, 9);

        // Background gradient depending on Idle / Toggled-ON / Pressed state.
        SKColor topColor;
        SKColor bottomColor;
        if (isPressed)
        {
            topColor = Blend(accent, SKColors.White, 0.35f);
            bottomColor = Blend(accent, new SKColor(15, 20, 30), 0.25f);
        }
        else if (isToggled)
        {
            topColor = Blend(accent, new SKColor(18, 24, 34), 0.58f);
            bottomColor = Blend(accent, new SKColor(11, 15, 22), 0.78f);
        }
        else
        {
            topColor = new SKColor(28, 34, 46);
            bottomColor = new SKColor(16, 20, 28);
        }

        using (var bgPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 2),
                new SKPoint(0, Size - 2),
                [topColor, bottomColor],
                null,
                SKShaderTileMode.Clamp)
        })
        {
            canvas.DrawRoundRect(tileRect, bgPaint);
        }

        // Top accent bar (asymmetric visual landmark; also clearly distinguishes orientation).
        if (!isPressed)
        {
            using var barPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = isToggled ? Blend(accent, SKColors.White, 0.2f) : accent
            };
            canvas.Save();
            canvas.ClipRoundRect(tileRect, antialias: true);
            canvas.DrawRect(new SKRect(2, 2, Size - 2, isToggled ? 7.5f : 6f), barPaint);
            canvas.Restore();
        }

        // Outer border & pressed highlight ring.
        using (var borderPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = isPressed ? 3.2f : (isToggled ? 2.4f : 1.3f),
            Color = isPressed
                ? SKColors.White
                : (isToggled ? Blend(accent, SKColors.White, 0.25f) : new SKColor(54, 64, 82))
        })
        {
            canvas.DrawRoundRect(tileRect, borderPaint);
        }

        if (isPressed)
        {
            var innerRect = new SKRoundRect(new SKRect(5.5f, 5.5f, Size - 5.5f, Size - 5.5f), 6.5f, 6.5f);
            using var innerGlowPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.2f,
                Color = new SKColor(255, 255, 255, 160)
            };
            canvas.DrawRoundRect(innerRect, innerGlowPaint);
        }

        // Top-left key number badge (1-based: 01..15)
        using var indexFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 9.5f);
        using var indexPaint = new SKPaint
        {
            IsAntialias = true,
            Color = isPressed
                ? new SKColor(12, 16, 22, 215)
                : (isToggled ? new SKColor(235, 245, 255, 220) : new SKColor(145, 158, 178))
        };
        canvas.DrawText($"{config.Index + 1:D2}", 7.5f, 17.5f, SKTextAlign.Left, indexFont, indexPaint);

        // Top-right toggle indicator dot or ON pill when Toggle Mode is active
        if (config.IsToggleMode)
        {
            if (isToggled)
            {
                using var pillBg = new SKPaint
                {
                    IsAntialias = true,
                    Color = isPressed ? new SKColor(15, 20, 28, 220) : accent
                };
                canvas.DrawRoundRect(new SKRoundRect(new SKRect(44, 9.5f, 65, 19.5f), 4, 4), pillBg);

                using var onFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 7.5f);
                using var onPaint = new SKPaint
                {
                    IsAntialias = true,
                    Color = SKColors.White
                };
                canvas.DrawText("ON", 54.5f, 17.2f, SKTextAlign.Center, onFont, onPaint);
            }
            else
            {
                using var dotStroke = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 1.4f,
                    Color = isPressed ? new SKColor(15, 20, 28, 200) : new SKColor(135, 148, 168)
                };
                canvas.DrawCircle(59.5f, 14.5f, 3.5f, dotStroke);
            }
        }

        // Primary centered label (auto-sized to stay crisp inside 72x72)
        string label = string.IsNullOrWhiteSpace(config.Label) ? $"Key {config.Index + 1}" : config.Label.Trim();
        bool hasSubtitle = !string.IsNullOrWhiteSpace(config.Subtitle);

        using var labelTypeface = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold);
        using var labelPaint = new SKPaint
        {
            IsAntialias = true,
            Color = isPressed ? new SKColor(10, 14, 20) : new SKColor(242, 246, 252)
        };

        float labelY = hasSubtitle ? 42f : 46f;
        DrawFittedText(canvas, label, labelTypeface, maxFontSize: 15f, minFontSize: 9.5f, maxWidth: 60f, centerX: Size / 2f, baselineY: labelY, labelPaint);

        // Optional subtitle below label
        if (hasSubtitle)
        {
            string subtitle = config.Subtitle.Trim();
            using var subTypeface = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Normal);
            using var subPaint = new SKPaint
            {
                IsAntialias = true,
                Color = isPressed
                    ? new SKColor(20, 26, 36, 230)
                    : (isToggled ? Blend(accent, SKColors.White, 0.55f) : new SKColor(150, 164, 184))
            };
            DrawFittedText(canvas, subtitle, subTypeface, maxFontSize: 10f, minFontSize: 7.5f, maxWidth: 60f, centerX: Size / 2f, baselineY: 57.5f, subPaint);
        }

        // Subtle pressed bottom pill indicator
        if (isPressed)
        {
            using var pressedBar = new SKPaint
            {
                IsAntialias = true,
                Color = new SKColor(12, 16, 24, 190)
            };
            canvas.DrawRoundRect(new SKRoundRect(new SKRect(16, 62.5f, Size - 16, 66.5f), 2, 2), pressedBar);
        }
    }

    private static void DrawFittedText(
        SKCanvas canvas,
        string text,
        SKTypeface typeface,
        float maxFontSize,
        float minFontSize,
        float maxWidth,
        float centerX,
        float baselineY,
        SKPaint paint)
    {
        float size = maxFontSize;
        using var font = new SKFont(typeface, size);

        while (size > minFontSize && font.MeasureText(text) > maxWidth)
        {
            size -= 0.75f;
            font.Size = size;
        }

        string display = text;
        if (font.MeasureText(display) > maxWidth && display.Length > 2)
        {
            while (display.Length > 2 && font.MeasureText(display + "â€¦") > maxWidth)
            {
                display = display[..^1];
            }

            display += "â€¦";
        }

        canvas.DrawText(display, centerX, baselineY, SKTextAlign.Center, font, paint);
    }

    private static byte[] EncodePng(SKBitmap bitmap)
    {
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static byte[] EncodeRotated180Jpeg(SKBitmap uprightBitmap, int quality)
    {
        using var rotated = new SKBitmap(Size, Size, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(rotated))
        {
            canvas.Clear(SKColors.Black);
            // Physical Stream Deck Original V2 LCD requires 180Â° rotation (flipped horizontally & vertically).
            canvas.Translate(Size, Size);
            canvas.RotateDegrees(180);
            canvas.DrawBitmap(uprightBitmap, 0, 0);
        }

        using SKImage image = SKImage.FromBitmap(rotated);
        using SKData data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        return data.ToArray();
    }

    public static SKColor ParseAccentColor(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex) && SKColor.TryParse(hex.Trim(), out SKColor parsed))
        {
            return parsed;
        }

        return new SKColor(0x3B, 0x82, 0xF6); // Default blue
    }

    private static SKColor Blend(SKColor a, SKColor b, float amountOfB)
    {
        float t = Math.Clamp(amountOfB, 0f, 1f);
        byte r = (byte)Math.Round(a.Red + (b.Red - a.Red) * t);
        byte g = (byte)Math.Round(a.Green + (b.Green - a.Green) * t);
        byte bl = (byte)Math.Round(a.Blue + (b.Blue - a.Blue) * t);
        return new SKColor(r, g, bl, 255);
    }
}

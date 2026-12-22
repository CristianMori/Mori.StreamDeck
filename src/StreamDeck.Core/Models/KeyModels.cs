using StreamDeck.Core.Actions;

namespace StreamDeck.Core.Models;

public enum KeyInputSource
{
    Hardware,
    Gui
}

public sealed record RenderedKeyTile(byte[] PreviewPngBytes, byte[] HardwareJpegBytes);

public sealed record KeyConfig(
    int Index,
    string Label,
    string Subtitle = "",
    string AccentColor = "#3B82F6",
    bool IsToggleMode = false,
    IKeyAction? Action = null);

public sealed record KeyStateSnapshot(
    int Index,
    KeyConfig Config,
    bool IsPressed,
    bool IsToggled,
    int PressCount,
    TimeSpan? LastHoldDuration,
    DateTimeOffset? LastEventTimestamp,
    RenderedKeyTile Tile);

public sealed record KeyEventRecord(
    DateTimeOffset Timestamp,
    int KeyIndex,
    string KeyLabel,
    bool IsPressed,
    bool IsToggled,
    bool IsToggleMode,
    KeyInputSource Source,
    TimeSpan? HoldDuration,
    int PressCount);

using StreamDeck.Core.Models;

namespace StreamDeck.App.ViewModels;

public sealed class EventLogEntryViewModel
{
    public EventLogEntryViewModel(KeyEventRecord record)
    {
        TimestampText = record.Timestamp.ToLocalTime().ToString("HH:mm:ss.fff");
        SourceTag = record.Source == KeyInputSource.Hardware ? "HW" : "GUI";
        IsHardware = record.Source == KeyInputSource.Hardware;
        IsPressed = record.IsPressed;
        KeyDisplay = $"Key {record.KeyIndex + 1:D2} ({record.KeyLabel})";

        string action = record.IsPressed ? "PRESSED" : "RELEASED";
        string toggleSuffix = record.IsToggleMode && record.IsPressed
            ? $"  [Toggle {(record.IsToggled ? "ON" : "OFF")}]"
            : string.Empty;
        string holdSuffix = !record.IsPressed && record.HoldDuration.HasValue
            ? $"  ({Math.Round(record.HoldDuration.Value.TotalMilliseconds):0} ms)"
            : string.Empty;

        DetailText = $"{action}{toggleSuffix}{holdSuffix}";
    }

    public string TimestampText { get; }
    public string SourceTag { get; }
    public bool IsHardware { get; }
    public bool IsPressed { get; }
    public string KeyDisplay { get; }
    public string DetailText { get; }
}

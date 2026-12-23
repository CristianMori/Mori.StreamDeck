using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Mori.StreamDeck.Models;

namespace StreamDeck.App.ViewModels;

public sealed class KeyTileViewModel : ObservableObject
{
    private string _label = string.Empty;
    private string _subtitle = string.Empty;
    private string _accentColor = "#3B82F6";
    private Brush _accentBrush = CreateFrozenBrush("#3B82F6");
    private bool _isToggleMode;
    private bool _isPressed;
    private bool _isToggled;
    private bool _isSelected;
    private int _pressCount;
    private TimeSpan? _lastHoldDuration;
    private ImageSource? _tileImage;

    public KeyTileViewModel(KeyStateSnapshot initialSnapshot)
    {
        Index = initialSnapshot.Index;
        ApplySnapshot(initialSnapshot);
    }

    public int Index { get; }
    public int DisplayNumber => Index + 1;

    public string Label
    {
        get => _label;
        private set => SetProperty(ref _label, value);
    }

    public string Subtitle
    {
        get => _subtitle;
        private set => SetProperty(ref _subtitle, value);
    }

    public string AccentColor
    {
        get => _accentColor;
        private set
        {
            if (SetProperty(ref _accentColor, value))
            {
                AccentBrush = CreateFrozenBrush(value);
            }
        }
    }

    public Brush AccentBrush
    {
        get => _accentBrush;
        private set => SetProperty(ref _accentBrush, value);
    }

    public bool IsToggleMode
    {
        get => _isToggleMode;
        private set
        {
            if (SetProperty(ref _isToggleMode, value))
            {
                OnPropertyChanged(nameof(ToggleStateText));
            }
        }
    }

    public bool IsPressed
    {
        get => _isPressed;
        private set
        {
            if (SetProperty(ref _isPressed, value))
            {
                OnPropertyChanged(nameof(StateText));
            }
        }
    }

    public bool IsToggled
    {
        get => _isToggled;
        private set
        {
            if (SetProperty(ref _isToggled, value))
            {
                OnPropertyChanged(nameof(ToggleStateText));
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public int PressCount
    {
        get => _pressCount;
        private set
        {
            if (SetProperty(ref _pressCount, value))
            {
                OnPropertyChanged(nameof(PressCountBadge));
            }
        }
    }

    public string PressCountBadge => $"x{PressCount}";

    public string StateText => IsPressed ? "PRESSED" : "IDLE";

    public string ToggleStateText => !IsToggleMode ? "Momentary" : (IsToggled ? "ON" : "OFF");

    public TimeSpan? LastHoldDuration
    {
        get => _lastHoldDuration;
        private set
        {
            if (SetProperty(ref _lastHoldDuration, value))
            {
                OnPropertyChanged(nameof(LastHoldDurationText));
            }
        }
    }

    public string LastHoldDurationText => LastHoldDuration.HasValue
        ? $"{Math.Round(LastHoldDuration.Value.TotalMilliseconds):0} ms"
        : "â€”";

    public ImageSource? TileImage
    {
        get => _tileImage;
        private set => SetProperty(ref _tileImage, value);
    }

    public KeyConfig CurrentConfig { get; private set; } = default!;

    public void ApplySnapshot(KeyStateSnapshot snapshot)
    {
        CurrentConfig = snapshot.Config;
        Label = snapshot.Config.Label;
        Subtitle = snapshot.Config.Subtitle;
        AccentColor = snapshot.Config.AccentColor;
        IsToggleMode = snapshot.Config.IsToggleMode;
        IsPressed = snapshot.IsPressed;
        IsToggled = snapshot.IsToggled;
        PressCount = snapshot.PressCount;
        LastHoldDuration = snapshot.LastHoldDuration;
        TileImage = LoadImage(snapshot.Tile.PreviewPngBytes);
    }

    private static BitmapImage LoadImage(byte[] pngBytes)
    {
        using var stream = new MemoryStream(pngBytes, writable: false);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        Color color;
        try
        {
            object? converted = ColorConverter.ConvertFromString(hex);
            color = converted is Color c ? c : Color.FromRgb(0x3B, 0x82, 0xF6);
        }
        catch
        {
            color = Color.FromRgb(0x3B, 0x82, 0xF6);
        }

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using Mori.StreamDeck.Controller;
using Mori.StreamDeck.Hid;
using Mori.StreamDeck.Models;
using Mori.StreamDeck.Protocol;

namespace StreamDeck.App.ViewModels;

public sealed record ColorSwatch(string Name, string Hex);

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private const int MaxLogEntries = 500;

    private readonly DeckController _controller;
    private readonly Dispatcher _dispatcher;

    private bool _isConnected;
    private string _modelName = StreamDeckV2Protocol.ModelName;
    private string _firmwareVersion = "â€”";
    private string _serialNumber = "â€”";
    private int _brightness;
    private bool _suppressEditorPush;
    private bool _suppressBrightnessPush;

    private KeyTileViewModel _selectedKey;
    private string _editorLabel = string.Empty;
    private string _editorSubtitle = string.Empty;
    private string _editorAccentColor = "#3B82F6";
    private bool _editorIsToggleMode;

    public MainViewModel(DeckController controller, Dispatcher dispatcher)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        Keys = new ObservableCollection<KeyTileViewModel>(
            _controller.GetKeySnapshots().Select(s => new KeyTileViewModel(s)));

        EventLog = new ObservableCollection<EventLogEntryViewModel>();

        AccentSwatches =
        [
            new ColorSwatch("Blue",    "#3B82F6"),
            new ColorSwatch("Cyan",    "#06B6D4"),
            new ColorSwatch("Emerald", "#10B981"),
            new ColorSwatch("Violet",  "#8B5CF6"),
            new ColorSwatch("Rose",    "#EC4899"),
            new ColorSwatch("Amber",   "#F59E0B"),
            new ColorSwatch("Orange",  "#F97316"),
            new ColorSwatch("Red",     "#EF4444"),
            new ColorSwatch("Indigo",  "#6366F1"),
            new ColorSwatch("Slate",   "#64748B")
        ];

        _brightness = _controller.Brightness;
        _selectedKey = Keys[0];
        _selectedKey.IsSelected = true;
        LoadEditorFromSelectedKey();

        RefreshKeysCommand = new RelayCommand(() => _controller.RefreshAllKeys());
        ResetDeckCommand = new RelayCommand(() => _controller.ResetDeck());
        ClearLogCommand = new RelayCommand(() => EventLog.Clear());
        SelectAccentColorCommand = new RelayCommand(param =>
        {
            if (param is string hex && !string.IsNullOrWhiteSpace(hex))
            {
                EditorAccentColor = hex;
            }
        });

        _controller.ConnectionChanged += OnConnectionChanged;
        _controller.KeyStateChanged += OnKeyStateChanged;
        _controller.KeyEventRecorded += OnKeyEventRecorded;
        _controller.BrightnessChanged += OnBrightnessChanged;

        ApplyConnectionState(_controller.IsConnected, _controller.DeviceInfo);
    }

    public ObservableCollection<KeyTileViewModel> Keys { get; }
    public ObservableCollection<EventLogEntryViewModel> EventLog { get; }
    public IReadOnlyList<ColorSwatch> AccentSwatches { get; }

    public ICommand RefreshKeysCommand { get; }
    public ICommand ResetDeckCommand { get; }
    public ICommand ClearLogCommand { get; }
    public ICommand SelectAccentColorCommand { get; }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (SetProperty(ref _isConnected, value))
            {
                OnPropertyChanged(nameof(ConnectionStatusText));
            }
        }
    }

    public string ConnectionStatusText => IsConnected ? "CONNECTED" : "DISCONNECTED";

    public string ModelName
    {
        get => _modelName;
        private set => SetProperty(ref _modelName, value);
    }

    public string FirmwareVersion
    {
        get => _firmwareVersion;
        private set => SetProperty(ref _firmwareVersion, value);
    }

    public string SerialNumber
    {
        get => _serialNumber;
        private set => SetProperty(ref _serialNumber, value);
    }

    public int Brightness
    {
        get => _brightness;
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (SetProperty(ref _brightness, clamped) && !_suppressBrightnessPush)
            {
                _controller.SetBrightness(clamped);
            }
        }
    }

    public KeyTileViewModel SelectedKey
    {
        get => _selectedKey;
        set
        {
            if (value is null || ReferenceEquals(_selectedKey, value))
            {
                return;
            }

            _selectedKey.IsSelected = false;
            _selectedKey = value;
            _selectedKey.IsSelected = true;
            OnPropertyChanged();
            LoadEditorFromSelectedKey();
        }
    }

    public string EditorLabel
    {
        get => _editorLabel;
        set
        {
            if (SetProperty(ref _editorLabel, value) && !_suppressEditorPush)
            {
                PushSelectedKeyEdits();
            }
        }
    }

    public string EditorSubtitle
    {
        get => _editorSubtitle;
        set
        {
            if (SetProperty(ref _editorSubtitle, value) && !_suppressEditorPush)
            {
                PushSelectedKeyEdits();
            }
        }
    }

    public string EditorAccentColor
    {
        get => _editorAccentColor;
        set
        {
            if (SetProperty(ref _editorAccentColor, value) && !_suppressEditorPush)
            {
                PushSelectedKeyEdits();
            }
        }
    }

    public bool EditorIsToggleMode
    {
        get => _editorIsToggleMode;
        set
        {
            if (SetProperty(ref _editorIsToggleMode, value) && !_suppressEditorPush)
            {
                PushSelectedKeyEdits();
            }
        }
    }

    public void SelectKey(KeyTileViewModel key)
    {
        SelectedKey = key;
    }

    public void HandleGuiKeyDown(KeyTileViewModel key)
    {
        SelectedKey = key;
        _controller.SimulateKeyPress(key.Index);
    }

    public void HandleGuiKeyUp(KeyTileViewModel key)
    {
        _controller.SimulateKeyRelease(key.Index);
    }

    private void LoadEditorFromSelectedKey()
    {
        _suppressEditorPush = true;
        try
        {
            EditorLabel = SelectedKey.Label;
            EditorSubtitle = SelectedKey.Subtitle;
            EditorAccentColor = SelectedKey.AccentColor;
            EditorIsToggleMode = SelectedKey.IsToggleMode;
        }
        finally
        {
            _suppressEditorPush = false;
        }
    }

    private void PushSelectedKeyEdits()
    {
        KeyConfig current = SelectedKey.CurrentConfig;
        KeyConfig updated = current with
        {
            Label = EditorLabel,
            Subtitle = EditorSubtitle,
            AccentColor = EditorAccentColor,
            IsToggleMode = EditorIsToggleMode
        };
        _controller.UpdateKeyConfig(SelectedKey.Index, updated);
    }

    private void OnConnectionChanged(object? sender, ConnectionChangedEventArgs e)
    {
        RunOnUiThread(() => ApplyConnectionState(e.IsConnected, e.DeviceInfo));
    }

    private void ApplyConnectionState(bool connected, StreamDeckDeviceInfo? info)
    {
        IsConnected = connected;
        if (connected && info is not null)
        {
            ModelName = info.ModelName;
            FirmwareVersion = info.FirmwareVersion;
            SerialNumber = info.SerialNumber;
        }
        else
        {
            ModelName = StreamDeckV2Protocol.ModelName;
            FirmwareVersion = "â€”";
            SerialNumber = "â€”";
        }
    }

    private void OnKeyStateChanged(object? sender, KeyStateSnapshot snapshot)
    {
        RunOnUiThread(() =>
        {
            if (snapshot.Index >= 0 && snapshot.Index < Keys.Count)
            {
                Keys[snapshot.Index].ApplySnapshot(snapshot);
            }
        });
    }

    private void OnKeyEventRecorded(object? sender, KeyEventRecord record)
    {
        RunOnUiThread(() =>
        {
            EventLog.Insert(0, new EventLogEntryViewModel(record));
            while (EventLog.Count > MaxLogEntries)
            {
                EventLog.RemoveAt(EventLog.Count - 1);
            }
        });
    }

    private void OnBrightnessChanged(object? sender, int value)
    {
        RunOnUiThread(() =>
        {
            _suppressBrightnessPush = true;
            try
            {
                Brightness = value;
            }
            finally
            {
                _suppressBrightnessPush = false;
            }
        });
    }

    private void RunOnUiThread(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else if (!_dispatcher.HasShutdownStarted)
        {
            _dispatcher.BeginInvoke(action, DispatcherPriority.Normal);
        }
    }

    public void Dispose()
    {
        _controller.ConnectionChanged -= OnConnectionChanged;
        _controller.KeyStateChanged -= OnKeyStateChanged;
        _controller.KeyEventRecorded -= OnKeyEventRecorded;
        _controller.BrightnessChanged -= OnBrightnessChanged;
    }
}

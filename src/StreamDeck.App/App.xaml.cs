using System.Windows;
using StreamDeck.App.ViewModels;
using StreamDeck.Core.Controller;
using StreamDeck.Core.Hid;
using StreamDeck.Core.Models;
using StreamDeck.Core.Rendering;

namespace StreamDeck.App;

public partial class App : Application
{
    private DeckController? _controller;
    private MainViewModel? _viewModel;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var discovery = new HidDeviceEnumerator();
        var renderer = new KeyTileRenderer();
        _controller = new DeckController(discovery, renderer, DefaultDeckProfile.CreateDefaultKeys());
        _viewModel = new MainViewModel(_controller, Dispatcher);

        var window = new MainWindow(_viewModel);
        MainWindow = window;
        window.Show();

        // Start HID hot-plug watcher & initial sync so the Stream Deck lights up immediately.
        _controller.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _viewModel?.Dispose();
        _controller?.Dispose();
        base.OnExit(e);
    }
}

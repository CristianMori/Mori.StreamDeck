using System.Windows;
using Mori.StreamDeck;
using Mori.StreamDeck.Controller;
using Mori.StreamDeck.Models;
using StreamDeck.App.ViewModels;

namespace StreamDeck.App;

public partial class App : Application
{
    private DeckController? _controller;
    private MainViewModel? _viewModel;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _controller = StreamDeckClient.CreateController(DefaultDeckProfile.CreateDefaultKeys());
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

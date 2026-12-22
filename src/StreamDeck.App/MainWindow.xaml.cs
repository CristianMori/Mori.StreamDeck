using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using StreamDeck.App.ViewModels;

namespace StreamDeck.App;

public partial class MainWindow : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;

    private readonly MainViewModel _viewModel;
    private KeyTileViewModel? _capturedKey;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        TryEnableDarkTitleBar();
    }

    private void KeyTile_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is KeyTileViewModel keyVm)
        {
            _capturedKey = keyVm;
            element.CaptureMouse();
            _viewModel.HandleGuiKeyDown(keyVm);
            e.Handled = true;
        }
    }

    private void KeyTile_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is KeyTileViewModel keyVm)
        {
            if (element.IsMouseCaptured)
            {
                element.ReleaseMouseCapture();
            }

            if (ReferenceEquals(_capturedKey, keyVm))
            {
                _capturedKey = null;
                _viewModel.HandleGuiKeyUp(keyVm);
            }

            e.Handled = true;
        }
    }

    private void KeyTile_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement element &&
            element.DataContext is KeyTileViewModel keyVm &&
            ReferenceEquals(_capturedKey, keyVm))
        {
            _capturedKey = null;
            _viewModel.HandleGuiKeyUp(keyVm);
        }
    }

    private void TryEnableDarkTitleBar()
    {
        try
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != nint.Zero)
            {
                int useDark = 1;
                DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));
            }
        }
        catch
        {
            // Optional visual polish only; ignore on older Windows builds.
        }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);
}

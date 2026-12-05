using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Seal.Services;
using Seal.ViewModels;

namespace Seal;

public partial class MainWindow : Window
{
    readonly MainViewModel _model = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _model;
        Loaded += OnLoaded;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        var enabled = 1;
        DwmSetWindowAttribute(handle, 20, ref enabled, 4);
        DwmSetWindowAttribute(handle, 19, ref enabled, 4);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _model.CancelAll();
        base.OnClosing(e);
    }

    async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        var shots = App.ScreenshotDirectory;
        try
        {
            await _model.RefreshAsync();
            if (shots == null)
                return;

            Directory.CreateDirectory(shots);
            if (_model.Snapshot != null)
                await _model.RunSpeedAsync(SpeedOptions.Quick);

            foreach (var page in _model.Pages)
            {
                _model.SelectedPage = page;
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ContextIdle);
                Capture(Path.Combine(shots, page.ToLowerInvariant() + ".png"));
            }
        }
        catch (Exception ex)
        {
            try
            {
                var folder = shots ?? Path.GetTempPath();
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "seal-shot-error.txt"), ex.ToString());
            }
            catch
            {
                // The window is closing either way.
            }
        }
        finally
        {
            if (shots != null)
                Application.Current.Shutdown(0);
        }
    }

    void Capture(string path)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var width = Math.Max(1, (int)Math.Round(ActualWidth * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Round(ActualHeight * dpi.DpiScaleY));
        var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(this);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}

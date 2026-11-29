using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace VoiceLedger;

internal static class WorkspaceSmoke
{
    internal static void Run(string output)
    {
        ExceptionDispatchInfo? failure = null;
        var ui = new Thread(() =>
        {
            try
            {
                var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                app.Startup += async (_, _) =>
                {
                    try
                    {
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        var main = (MainWindow)app.MainWindow;
                        await CaptureAsync(main, "Start recording", Path.Combine(output, "windows-ui-recording.png"));
                        var settings = new SettingsWindow((RecordingViewModel)main.DataContext) { Owner = main };
                        settings.Show();
                        await CaptureAsync(settings, "Save settings", Path.Combine(output, "windows-ui-settings.png"), enabled: true);
                    }
                    catch (Exception error)
                    {
                        failure = ExceptionDispatchInfo.Capture(error);
                    }
                    finally
                    {
                        app.Shutdown();
                    }
                };
                app.Run();
            }
            catch (Exception error)
            {
                failure = ExceptionDispatchInfo.Capture(error);
            }
        });
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        ui.Join();
        failure?.Throw();
        Console.WriteLine("Recording and settings rendered through WPF.");
    }

    private static async Task CaptureAsync(Window window, string action, string path, bool enabled = false)
    {
        var content = (FrameworkElement)window.Content;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!MatchButton(content, action, enabled))
            await Task.Delay(50, timeout.Token);

        var bounds = new Rect(content.RenderSize);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(window.Background, null, bounds);
            drawing.DrawRectangle(new VisualBrush(content)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = bounds,
            }, null, bounds);
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }

    private static bool MatchButton(DependencyObject root, string action, bool enabled)
    {
        if (root is Button { IsVisible: true, Content: string text } button && text == action)
            return !enabled || button.IsEnabled;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            if (MatchButton(VisualTreeHelper.GetChild(root, index), action, enabled)) return true;
        return false;
    }
}

using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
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
                        var content = (FrameworkElement)main.Content;
                        var recorder = (RecordingViewModel)main.DataContext;
                        await WaitForAsync(() => recorder.History.Count > 0 && recorder.CanSelect, "recording library");
                        await FindButtonAsync(content, "Start recording", enabled: false);
                        Capture(main, Path.Combine(output, "windows-ui-recording.png"));

                        await ClickAsync(content, "Sessions");
                        Button note = await FindButtonAsync(content, "Studio review");
                        Capture(main, Path.Combine(output, "windows-ui-sessions.png"));
                        note.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await WaitForAsync(() => VisibleText(content, "Review the recorded sample"), "saved summary");
                        var noteBody = VoiceLedger.Core.NativeCore.SpeechRequest(SpeechWorker.Request(new { op = "history", query = "Studio review" }));
                        using var rows = System.Text.Json.JsonDocument.Parse(noteBody);
                        string session = rows.RootElement[0].GetProperty("id").GetString()!;
                        using var page = System.Text.Json.JsonDocument.Parse(VoiceLedger.Core.NativeCore.SpeechRequest(
                            SpeechWorker.Request(new { op = "transcript_page", session_id = session })));
                        string line = page.RootElement.GetProperty("lines")[0].GetProperty("text").GetString()!;
                        await WaitForAsync(() => VisibleText(content, line), "saved transcript");
                        Capture(main, Path.Combine(output, "windows-ui-note.png"));

                        await ClickAsync(content, "Settings");
                        await FindButtonAsync(content, "Save settings");
                        Capture(main, Path.Combine(output, "windows-ui-settings.png"));
                        await ClickAsync(content, "Recording");
                        await FindButtonAsync(content, "Start recording", enabled: false);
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
        Console.WriteLine("WPF navigation opened recording, sessions, a saved note and settings in one window.");
    }

    private static void Capture(Window window, string path)
    {
        var content = (FrameworkElement)window.Content;
        content.UpdateLayout();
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

    private static async Task ClickAsync(DependencyObject root, string action)
    {
        var button = await FindButtonAsync(root, action);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static async Task<Button> FindButtonAsync(DependencyObject root, string action, bool enabled = true)
    {
        Button? result = null;
        await WaitForAsync(() =>
        {
            result = Descendants(root).OfType<Button>().FirstOrDefault(button => button.IsVisible
                && (!enabled || button.IsEnabled)
                && (Equals(button.Content, action) || AutomationProperties.GetName(button) == action));
            return result is not null;
        }, action);
        return result!;
    }

    private static bool VisibleText(DependencyObject root, string text) => Descendants(root).OfType<TextBlock>()
        .Any(block => block.IsVisible && block.Text.Contains(text, StringComparison.Ordinal));

    private static async Task WaitForAsync(Func<bool> ready, string context)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!ready())
        {
            try { await Task.Delay(50, timeout.Token); }
            catch (OperationCanceledException) { throw new TimeoutException($"WPF did not show {context}."); }
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var child in Descendants(VisualTreeHelper.GetChild(root, index))) yield return child;
    }
}

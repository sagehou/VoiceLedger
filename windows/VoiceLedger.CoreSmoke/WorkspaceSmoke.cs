using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VoiceLedger.Core;

namespace VoiceLedger;

internal static class WorkspaceSmoke
{
    internal static void Run(string output, AppLanguage expected, AppLanguage next)
    {
        ExceptionDispatchInfo? failure = null;
        var ui = new Thread(() =>
        {
            try
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
                AppPreferences previous = PreferencesStore.Read().Preferences;
                if (expected == AppLanguage.System && previous.Revision == 0)
                {
                    // Seed the saved defaults from the previous version.
                    PreferencesStore.Save(previous with
                    {
                        Recording = previous.Recording with
                        {
                            LiveTranscription = true,
                            LiveModelId = "whisper-tiny-multilingual-q5-1",
                        },
                    });
                }
                var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                app.Startup += async (_, _) =>
                {
                    try
                    {
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        if (UiText.StartupLanguage != expected)
                            throw new InvalidOperationException($"Expected saved interface language {expected}.");
                        string suffix = expected switch
                        {
                            AppLanguage.SimplifiedChinese => "-zh-Hans",
                            AppLanguage.Japanese => "-ja",
                            AppLanguage.English => "-en",
                            _ => "",
                        };
                        string record = expected switch
                        {
                            AppLanguage.SimplifiedChinese => "开始录音",
                            AppLanguage.Japanese => "録音を開始",
                            _ => "Start recording",
                        };
                        string settings = expected switch
                        {
                            AppLanguage.SimplifiedChinese => "界面语言",
                            AppLanguage.Japanese => "表示言語",
                            _ => "Interface language",
                        };
                        string liveModelLabel = expected switch
                        {
                            AppLanguage.SimplifiedChinese => "实时转写模型",
                            AppLanguage.Japanese => "リアルタイム文字起こしモデル",
                            _ => "Live transcription model",
                        };
                        var main = (MainWindow)app.MainWindow;
                        var content = (FrameworkElement)main.Content;
                        var recorder = (RecordingViewModel)main.DataContext;
                        await WaitForAsync(() => recorder.History.Count > 0 && recorder.CanSelect, "recording library");
                        await WaitForAsync(() => recorder.LiveEnabled &&
                            recorder.LiveSetupStatus == UiText.Format("InstallLiveModel", LiveTranscript.SenseVoiceModelName),
                            "SenseVoice setup from saved recording defaults");
                        await FindButtonAsync(content, record, enabled: false);
                        Capture(main, Path.Combine(output, $"windows-ui-recording{suffix}.png"));

                        await ClickAsync(content, UiText.Get("Sessions"));
                        Button note = await FindButtonAsync(content, "Studio review");
                        Capture(main, Path.Combine(output, $"windows-ui-sessions{suffix}.png"));
                        note.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await WaitForAsync(() => VisibleText(content, "Review the recorded sample"), "saved summary");
                        var noteBody = VoiceLedger.Core.NativeCore.SpeechRequest(SpeechWorker.Request(new { op = "history", query = "Studio review" }));
                        using var rows = System.Text.Json.JsonDocument.Parse(noteBody);
                        string session = rows.RootElement[0].GetProperty("id").GetString()!;
                        using var page = System.Text.Json.JsonDocument.Parse(VoiceLedger.Core.NativeCore.SpeechRequest(
                            SpeechWorker.Request(new { op = "transcript_page", session_id = session })));
                        string line = page.RootElement.GetProperty("lines")[0].GetProperty("text").GetString()!;
                        await WaitForAsync(() => VisibleText(content, line), "saved transcript");
                        Capture(main, Path.Combine(output, $"windows-ui-note{suffix}.png"));

                        await ClickAsync(content, UiText.Get("Settings"));
                        var save = await FindButtonAsync(content, UiText.Get("SaveSettings"));
                        await WaitForAsync(() => VisibleText(content, settings), settings);
                        await WaitForAsync(() => VisibleText(content, liveModelLabel) &&
                            VisibleText(content, LiveTranscript.SenseVoiceModelName), liveModelLabel);
                        var selector = Descendants(content).OfType<ComboBox>().Single(control =>
                            AutomationProperties.GetAutomationId(control) == "InterfaceLanguageSelector");
                        if (!Equals(selector.SelectedValue, expected))
                            throw new InvalidOperationException("The selected interface language did not survive relaunch.");
                        Capture(main, Path.Combine(output, $"windows-ui-settings{suffix}.png"));
                        var models = await FindButtonAsync(content, UiText.Get("LocalModels"));
                        Task verifyModels = VerifyLocalModelsAsync(app, main, Path.Combine(output, $"windows-ui-models{suffix}.png"));
                        models.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await verifyModels;
                        selector.SelectedValue = next;
                        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await WaitForAsync(() => VisibleText(content, UiText.Get("UiLanguageRestart")), "language saved");
                        if (UiText.ReadLanguage() != next)
                            throw new InvalidOperationException("Saving Settings did not persist the interface language.");
                        if (PreferencesStore.Read().Preferences.Recording.LiveModelId != LiveTranscript.SenseVoiceModelId)
                            throw new InvalidOperationException("Saving Settings did not persist the default live model.");
                        await ClickAsync(content, UiText.Get("Recording"));
                        await FindButtonAsync(content, record, enabled: false);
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
        Console.WriteLine($"WPF opened in {expected} and saved {next} for the next launch.");
    }

    private static async Task VerifyLocalModelsAsync(App app, Window owner, string output)
    {
        Window? dialog = null;
        try
        {
            await WaitForAsync(() => (dialog = app.Windows.OfType<Window>().FirstOrDefault(window =>
                window.Owner == owner && window.IsVisible && window.Content is ModelsView)) is not null, "local models window");
            Window models = dialog!;
            var view = (ModelsView)models.Content;
            const string firstModel = "SenseVoice Small";
            string unavailable = UiText.Get("ModelCatalogUnavailableRecordingOnly");
            await WaitForAsync(() => VisibleText(view, firstModel) || VisibleText(view, unavailable), "local models result");
            Capture(models, output);
            if (!VisibleText(view, firstModel))
                throw new InvalidOperationException("Local Models showed the catalog error for the bundled catalog.");
        }
        finally
        {
            dialog?.Close();
        }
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

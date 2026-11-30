using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using VoiceLedger.Core;

namespace VoiceLedger;

internal sealed class ModelsView : UserControl, IDisposable
{
    private readonly StackPanel content = new() { Margin = new Thickness(44, 34, 44, 32), MaxWidth = 920 };
    private readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock partial = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Window owner;
    private readonly Func<bool> canWork;
    private readonly Action goToRecording;
    private readonly ComboBox language = new()
    {
        ItemsSource = SpeechWorker.Languages, SelectedIndex = 0,
    };
    private readonly bool sessions;
    private readonly TextBox search = new() { MaxLength = 64 };
    private string? selectedSession;
    private SessionAudioPanel? sessionAudio;
    private string? transcriptTrack;
    private JsonElement? transcriptAfter;
    private readonly Stack<JsonElement?> priorPages = new();
    private int transcriptPageVersion;
    private int loadVersion;
    private bool showModels;
    private bool showAudio;
    private int searchVersion;
    private CancellationTokenSource? worker;
    private bool cancelled;
    private bool closed;
    private bool working;

    internal ModelsView(Window owner, Func<bool> canWork, Action goToRecording, bool sessions = false,
        string? initialSession = null)
    {
        this.owner = owner;
        this.canWork = canWork;
        this.goToRecording = goToRecording;
        this.sessions = sessions;
        selectedSession = initialSession;
        language.SelectedIndex = SpeechWorker.LanguageIndex(PreferencesStore.ReadOrDefault().Recording.Language);
        scroll.Content = content;
        Content = scroll;
        AddLine(sessions ? "Loading sessions…" : "Loading models…");
        Loaded += async (_, _) => await LoadAsync();
        search.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await BrowseSessionsAsync();
        };
    }

    public void Dispose()
    {
        closed = true;
        sessionAudio?.Dispose();
        Cancel();
    }

    private async Task BrowseSessionsAsync()
    {
        bool restoreFocus = search.IsKeyboardFocusWithin;
        if (search.Parent is Panel previousSearchBar) previousSearchBar.Children.Remove(search);
        content.Children.Clear();
        scroll.ScrollToTop();
        content.Children.Add(LedgerUi.Heading("Sessions", page: true));
        AutomationProperties.SetName(search, "Search saved sessions");
        var searchBar = new DockPanel { Margin = new Thickness(0, 0, 0, 18) };
        var searchLabel = new Label { Content = "_Search sessions", Target = search, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(searchLabel, Dock.Left);
        searchBar.Children.Add(searchLabel);
        var submit = new Button { Content = "Search", Margin = new Thickness(8, 0, 0, 0) };
        AutomationProperties.SetName(submit, "Search sessions");
        DockPanel.SetDock(submit, Dock.Right);
        submit.Click += async (_, _) => await BrowseSessionsAsync();
        searchBar.Children.Add(submit);
        searchBar.Children.Add(search);
        content.Children.Add(searchBar);
        if (restoreFocus) search.Focus();
        string query = search.Text;
        int version = ++searchVersion;
        try
        {
            byte[] data = await Task.Run(() => NativeCore.SpeechRequest(
                SpeechWorker.Request(new { op = "history", query })));
            if (closed || version != searchVersion || selectedSession is not null) return;
            using var history = JsonDocument.Parse(data);
            DateOnly? day = null;
            foreach (JsonElement session in history.RootElement.EnumerateArray())
            {
                string id = Read(session, "id");
                var date = DateTimeOffset.FromUnixTimeMilliseconds(session.GetProperty("created_at_ms").GetInt64());
                string title = Read(session, "title");
                var duration = TimeSpan.FromSeconds(session.GetProperty("elapsed_ns").GetInt64() / 1_000_000_000.0);
                bool interrupted = session.GetProperty("interrupted").GetBoolean();
                long missing = session.GetProperty("missing").GetInt64();
                string transcript = session.GetProperty("has_transcript").GetBoolean() ? "Transcript saved" : "No transcript";
                string availability = session.GetProperty("text_only").GetBoolean()
                    ? "Synced text · Audio unavailable on this device"
                    : missing > 0 ? $"{missing} missing segments · {transcript}" : transcript;
                DateOnly dateGroup = DateOnly.FromDateTime(date.LocalDateTime);
                if (dateGroup != day)
                {
                    day = dateGroup;
                    var heading = LedgerUi.Caption(date.LocalDateTime.ToString("dddd, MMM d"));
                    heading.Margin = new Thickness(0, 12, 0, 6);
                    heading.FontWeight = FontWeights.SemiBold;
                    content.Children.Add(heading);
                }
                var row = new DockPanel();
                var length = LedgerUi.Caption($"{(long)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}  ›");
                length.Margin = new Thickness(12, 0, 0, 0);
                length.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(length, Dock.Right);
                row.Children.Add(length);
                var labels = new StackPanel();
                string name = title.Length == 0 ? date.LocalDateTime.ToString("t") : title;
                labels.Children.Add(new TextBlock
                {
                    Text = name, TextWrapping = TextWrapping.Wrap, FontSize = 16, FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 0, 4),
                });
                string state = interrupted ? "Interrupted · " : "";
                string time = title.Length == 0 ? "" : $"{date.LocalDateTime:t} · ";
                labels.Children.Add(LedgerUi.Caption(time + state + availability));
                row.Children.Add(labels);
                var item = new Button { Content = row };
                item.SetResourceReference(FrameworkElement.StyleProperty, "SessionRow");
                AutomationProperties.SetName(item, name);
                item.Click += async (_, _) =>
                {
                    if (working || selectedSession is not null) return;
                    selectedSession = id;
                    ResetNote();
                    scroll.ScrollToTop();
                    await LoadAsync();
                };
                content.Children.Add(item);
            }
            if (history.RootElement.GetArrayLength() == 0)
            {
                var empty = new StackPanel();
                AddLine(query.Length == 0 ? "No saved sessions." : "No matching sessions.", panel: empty);
                var action = LedgerUi.Primary(new Button
                {
                    Content = query.Length == 0 ? "Return to recording" : "Clear search",
                    HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0),
                });
                action.Click += async (_, _) =>
                {
                    if (query.Length == 0) goToRecording();
                    else { search.Clear(); await BrowseSessionsAsync(); }
                };
                empty.Children.Add(action);
                content.Children.Add(LedgerUi.Panel(empty));
            }
        }
        catch (Exception failure) when (failure is InvalidOperationException or JsonException or TypeInitializationException)
        {
            if (!closed && version == searchVersion) AddLine("Saved sessions are unavailable.");
        }
    }

    private async Task LoadAsync(string? status = null)
    {
        sessionAudio?.Dispose();
        sessionAudio = null;
        ++transcriptPageVersion;
        int version = ++loadVersion;
        if (sessions && selectedSession is null)
        {
            await BrowseSessionsAsync();
            return;
        }
        try
        {
            string? requestedSession = selectedSession;
            var (catalog, inspection) = await Task.Run(() =>
            {
                string directory = SpeechWorker.ProfileDirectory;
                DeviceProfiler.Capture(directory);
                return (NativeCore.ModelPreview(directory), NativeCore.SpeechRequest(SpeechWorker.Request(new { op = "inspect", session_id = requestedSession })));
            });
            if (closed || version != loadVersion) return;
            using var report = JsonDocument.Parse(catalog);
            using var speech = JsonDocument.Parse(inspection);
            JsonElement session = speech.RootElement.GetProperty("session");
            string? sessionId = session.ValueKind == JsonValueKind.Null ? null : Read(session, "id");
            JsonElement lines = speech.RootElement.GetProperty("lines");
            bool hasEnglish = speech.RootElement.GetProperty("has_translation_source").GetBoolean();
            bool textOnly = speech.RootElement.GetProperty("text_only").GetBoolean();
            content.Children.Clear();
            if (sessions)
            {
                var navigation = new WrapPanel { Margin = new Thickness(0, 0, 0, 16) };
                var back = new Button { Content = "Back to sessions", Margin = new Thickness(0, 0, 8, 4) };
                back.Click += async (_, _) =>
                {
                    if (working) return;
                    selectedSession = null;
                    ResetNote();
                    await LoadAsync();
                };
                navigation.Children.Add(back);
                if (sessionId is not null)
                {
                    var refresh = new Button { Content = "Refresh note" };
                    refresh.Click += async (_, _) => { if (!working) await LoadAsync(); };
                    navigation.Children.Add(refresh);
                }
                content.Children.Add(navigation);
            }
            if (!sessions) content.Children.Add(LedgerUi.Heading("Local models", page: true));
            if (status is not null) AddLine(status);
            else if (speech.RootElement.GetProperty("job") is { ValueKind: JsonValueKind.Object } job
                && JobStatus(job) is { } text) AddLine(text);
            var modelControls = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            var transcript = new StackPanel();
            var document = new StackPanel();
            var noteControls = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            var tools = new Expander
            {
                Header = "Note actions", Content = noteControls, IsExpanded = showModels || showAudio,
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 16),
            };
            var models = new Expander
            {
                Header = "Transcription and translation models", Content = modelControls, IsExpanded = showModels,
                FontWeight = FontWeights.SemiBold,
            };
            models.Expanded += (_, _) => { showModels = true; tools.IsExpanded = true; };
            models.Collapsed += (_, _) => showModels = false;
            if (sessionId is not null)
            {
                string title = Read(speech.RootElement, "title");
                if (sessions)
                {
                    var created = DateTimeOffset.FromUnixTimeMilliseconds(session.GetProperty("created_at_ms").GetInt64());
                    content.Children.Add(LedgerUi.Caption($"{created.LocalDateTime:g}"));
                    content.Children.Add(LedgerUi.Heading(title.Length > 0 ? title : "Session note", page: true));
                    if (textOnly) content.Children.Add(LedgerUi.Caption("Synced text · Audio unavailable on this device"));
                }
                if (!textOnly)
                {
                    AddLine("Transcription language", panel: modelControls);
                    if (language.Parent is Panel previousPanel) previousPanel.Children.Remove(language);
                    modelControls.Children.Add(language);
                }
                if (sessions)
                {
                    bool hasText = lines.GetArrayLength() > 0;
                    AddSummary(document, sessionId, speech.RootElement.GetProperty("summary"),
                        speech.RootElement.GetProperty("summary_providers").Clone(), hasText);
                    var noteTools = new StackPanel();
                    ShowTextEditor("Rename session", title, "Title saved.", text => new
                    {
                        op = "rename_session", session_id = sessionId, text,
                    }, maxLength: 64, allowBlank: true, panel: noteTools);
                    if (hasText || speech.RootElement.GetProperty("summary").GetProperty("current").ValueKind == JsonValueKind.Object)
                        AddExport(sessionId, noteTools);
                    noteControls.Children.Add(noteTools);
                    if (!textOnly)
                    {
                        JsonElement tracks = speech.RootElement.GetProperty("tracks").Clone();
                        sessionAudio = new SessionAudioPanel(sessionId, tracks, canWork, transcriptTrack);
                        sessionAudio.TrackChanged += async track =>
                        {
                            transcriptTrack = track;
                            transcriptAfter = null;
                            priorPages.Clear();
                            await LoadTranscriptPageAsync(sessionId, transcript, models);
                        };
                        var audio = new Expander { Header = "Audio and playback", Content = sessionAudio, IsExpanded = showAudio };
                        audio.Expanded += (_, _) => showAudio = true;
                        audio.Collapsed += (_, _) => showAudio = false;
                        audio.Margin = new Thickness(0, 0, 0, 6);
                        audio.FontWeight = FontWeights.SemiBold;
                        noteControls.Children.Add(audio);
                        if (tracks.EnumerateArray().Any(track => track.GetProperty("committed_chunks").GetInt64() > 0))
                        {
                            JsonElement providers = speech.RootElement.GetProperty("external_transcription_providers").Clone();
                            var external = new Button
                            {
                                Content = "Transcribe with external service…", HorizontalAlignment = HorizontalAlignment.Left,
                                IsEnabled = canWork(),
                            };
                            external.Click += async (_, _) =>
                            {
                                if (closed || working || !canWork()) return;
                                var dialog = new ExternalModelWindow(owner, sessionId, providers, tracks, language.SelectedIndex);
                                if (dialog.ShowDialog() == true && dialog.Request is { } action)
                                    await RunAsync(action, "transcribe_external");
                            };
                            modelControls.Children.Add(external);
                        }
                    }
                }
            }
            else if (sessions)
            {
                AddLine("This saved note is unavailable.");
                return;
            }
            if (sessions && !textOnly) noteControls.Children.Add(models);
            if (sessions) content.Children.Add(tools);
            if (!sessions) content.Children.Add(modelControls);
            foreach (JsonElement candidate in report.RootElement.GetProperty("candidates").EnumerateArray())
            {
                JsonElement model = candidate.GetProperty("model");
                JsonElement runtime = model.GetProperty("runtime");
                string id = Read(model, "id");
                JsonElement choice = speech.RootElement.GetProperty("models").EnumerateArray()
                    .First(option => Read(option, "id") == id);
                bool installed = choice.GetProperty("installed").GetBoolean();
                bool translation = model.TryGetProperty("translation", out _);
                string? blockedBy = choice.GetProperty("blocked_by").GetString();
                var card = new StackPanel();
                AddLine($"{Read(model, "name")} · {Read(model, "quantization")}", bold: true, panel: card);
                AddLine($"{Read(runtime, "id")} {Read(runtime, "version")} · {Read(model.GetProperty("license"), "id")}", panel: card);
                string languages = string.Join(", ", model.GetProperty("languages").EnumerateArray().Select(language => language.GetString()));
                AddLine($"Languages {languages} · Download {Mib(candidate.GetProperty("download_bytes").GetInt64())}", panel: card);
                JsonElement ram = model.GetProperty("peak_ram_estimate");
                AddLine(ram.ValueKind == JsonValueKind.Null
                    ? "Peak RAM estimate unavailable"
                    : $"Estimated peak RAM {Mib(ram.GetProperty("bytes").GetInt64())}", panel: card);
                AddLine($"Benchmark pending · {Status(blockedBy)}", panel: card);
                var action = new Button
                {
                    Content = !installed ? "Download and verify"
                        : translation ? "Translate English transcript" : "Transcribe saved session",
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(10, 4, 10, 4),
                    IsEnabled = blockedBy is null && canWork()
                        && (!installed || (sessionId is not null && !textOnly && (!translation || hasEnglish))),
                };
                action.Click += async (_, _) =>
                {
                    var policy = SpeechWorker.LanguageCode(language.SelectedIndex);
                    string operation = !installed ? "install" : translation ? "translate" : "transcribe";
                    object request = operation switch
                    {
                        "install" => new { op = operation, model_id = id, approved = true },
                        "translate" => new { op = operation, model_id = id, session_id = sessionId, approved = true },
                        _ => new { op = operation, model_id = id, session_id = sessionId, language = policy, approved = true },
                    };
                    await RunAsync(request, operation);
                };
                action.Margin = new Thickness(0, 6, 0, 0);
                card.Children.Add(action);
                modelControls.Children.Add(LedgerUi.Panel(card));
                if (translation && installed && !hasEnglish)
                    action.ToolTip = "Transcribe an English recording first.";
            }
            if (sessions && sessionId is not null)
            {
                document.Children.Add(new Border
                {
                    Height = 1, Background = (System.Windows.Media.Brush)FindResource("LineBrush"),
                    Margin = new Thickness(0, 20, 0, 18),
                });
                document.Children.Add(LedgerUi.Heading("Transcript"));
                document.Children.Add(transcript);
                content.Children.Add(LedgerUi.Panel(document));
                await LoadTranscriptPageAsync(sessionId, transcript, textOnly ? null : models);
            }
            else if (sessionId is not null)
            {
                foreach (JsonElement line in lines.EnumerateArray()) AddTranscriptLine(content, sessionId, line);
            }
        }
        catch (Exception failure) when (failure is InvalidOperationException or JsonException
            or TypeInitializationException or EntryPointNotFoundException)
        {
            if (closed || version != loadVersion) return;
            if (sessions) AddLine("Could not refresh the saved note.");
            else
            {
                content.Children.Clear();
                AddLine("Model catalog unavailable. Recording only.");
            }
        }
    }

    private void ResetNote()
    {
        transcriptTrack = null;
        transcriptAfter = null;
        priorPages.Clear();
        showModels = false;
        showAudio = false;
    }

    private async Task LoadTranscriptPageAsync(string sessionId, StackPanel transcript, Expander? models)
    {
        int version = ++transcriptPageVersion;
        transcript.Children.Clear();
        AddLine("Loading saved transcript…", panel: transcript);
        try
        {
            string request = SpeechWorker.Request(new
            {
                op = "transcript_page", session_id = sessionId, after = transcriptAfter, track_id = transcriptTrack,
            });
            byte[] bytes = await Task.Run(() => NativeCore.SpeechRequest(request));
            if (closed || version != transcriptPageVersion) return;
            using var report = JsonDocument.Parse(bytes);
            transcript.Children.Clear();
            JsonElement lines = report.RootElement.GetProperty("lines");
            if (lines.GetArrayLength() == 0)
            {
                AddLine(transcriptTrack is null ? "No saved transcript is available." : "No saved transcript on this track.",
                    panel: transcript);
                if (models is not null)
                {
                    var transcribe = new Button { Content = "Choose transcription model", HorizontalAlignment = HorizontalAlignment.Left };
                    transcribe.Click += (_, _) => { models.IsExpanded = true; models.BringIntoView(); };
                    transcript.Children.Add(transcribe);
                }
            }
            foreach (JsonElement line in lines.EnumerateArray()) AddTranscriptLine(transcript, sessionId, line);
            JsonElement next = report.RootElement.GetProperty("next");
            var pages = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            if (priorPages.Count > 0)
            {
                var previous = new Button { Content = "Previous page", Margin = new Thickness(0, 0, 8, 0) };
                previous.Click += async (_, _) =>
                {
                    transcriptAfter = priorPages.Pop();
                    await LoadTranscriptPageAsync(sessionId, transcript, models);
                    transcript.BringIntoView();
                };
                pages.Children.Add(previous);
            }
            if (next.ValueKind != JsonValueKind.Null)
            {
                var cursor = next.Clone();
                var more = new Button { Content = "Next page" };
                more.Click += async (_, _) =>
                {
                    priorPages.Push(transcriptAfter);
                    transcriptAfter = cursor;
                    await LoadTranscriptPageAsync(sessionId, transcript, models);
                    transcript.BringIntoView();
                };
                pages.Children.Add(more);
            }
            if (pages.Children.Count > 0) transcript.Children.Add(pages);
        }
        catch (Exception failure) when (failure is InvalidOperationException or JsonException
            or TypeInitializationException or EntryPointNotFoundException)
        {
            if (closed || version != transcriptPageVersion) return;
            transcript.Children.Clear();
            AddLine("Could not load the saved transcript page.", panel: transcript);
            var retry = new Button { Content = "Reload transcript", HorizontalAlignment = HorizontalAlignment.Left };
            retry.Click += async (_, _) => await LoadTranscriptPageAsync(sessionId, transcript, models);
            transcript.Children.Add(retry);
        }
    }

    private void AddTranscriptLine(StackPanel panel, string sessionId, JsonElement line)
    {
        var row = new StackPanel();
        string source = Read(line, "source") == "mic" ? "Microphone" : "System loopback";
        string detected = SpeechWorker.LanguageName(Read(line, "language"));
        var time = TimeSpan.FromTicks(line.GetProperty("start_ns").GetInt64() / 100);
        JsonElement speaker = line.GetProperty("speaker");
        bool labeled = speaker.ValueKind == JsonValueKind.Object;
        string name = labeled ? Read(speaker, "name") : "";
        string metadata = name.Length > 0 ? $" · {name}" : "";
        var marker = LedgerUi.Caption($"{(long)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}");
        marker.FontFamily = new System.Windows.Media.FontFamily("Consolas");
        marker.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
        row.Children.Add(LedgerUi.Caption($"{source} · {detected}{metadata}"));
        AddLine(Read(line, "text"), panel: row, body: sessions);

        string utterance = Read(line, "utterance_id");
        string revision = Read(line, "revision_id");
        JsonElement conflicts = line.GetProperty("conflicts");
        bool needsReview = conflicts.GetArrayLength() > 1;
        var edits = new StackPanel();
        if (needsReview)
        {
            foreach (JsonElement item in conflicts.EnumerateArray())
            {
                string author = item.GetProperty("manual").GetBoolean() ? "Manual" : "Machine";
                AddLine($"{author} · {SpeechWorker.LanguageName(Read(item, "language"))}", bold: true, panel: edits);
                AddLine(Read(item, "text"), panel: edits);
            }
            string[] heads = conflicts.EnumerateArray().Select(item => Read(item, "revision_id")).ToArray();
            ShowTextEditor("Resolve conflict", Read(line, "text"), "Merged revision saved.", text => new
            {
                op = "resolve_conflict", session_id = sessionId, utterance_id = utterance, expected_heads = heads, text,
            }, panel: edits);
        }
        else
        {
            ShowTextEditor("Edit transcript", Read(line, "text"), "Transcript saved.", text => new
            {
                op = "save_utterance", session_id = sessionId, utterance_id = utterance, expected_revision_id = revision, text,
            }, panel: edits);
            if (sessions && line.TryGetProperty("external_draft", out JsonElement externalDraft)
                && externalDraft.GetString() is { } draft)
            {
                ShowTextEditor("Review external draft", draft, "Transcript saved.", text => new
                {
                    op = "save_utterance", session_id = sessionId, utterance_id = utterance, expected_revision_id = revision, text,
                }, panel: edits);
            }
        }
        ShowTranslation(sessionId, line, row, edits);
        if (sessions)
        {
            ShowTextEditor("Edit speaker name", name, "Speaker saved.", text => new
            {
                op = "save_speaker", session_id = sessionId, utterance_id = utterance,
                expected_revision_id = revision, expected_speaker_id = labeled ? Read(speaker, "revision_id") : null, text,
            }, maxLength: 64, allowBlank: true, panel: edits);
            row.Children.Add(new Expander
            {
                Header = needsReview ? "Review conflicting revisions" : "Edit and review",
                Content = edits,
            });
        }
        else row.Children.Add(edits);
        var passage = new DockPanel();
        marker.Width = 82;
        DockPanel.SetDock(marker, Dock.Left);
        passage.Children.Add(marker);
        passage.Children.Add(row);
        var paragraph = new Border { Child = passage, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 15, 0, 15) };
        paragraph.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        panel.Children.Add(paragraph);
    }

    private void AddSummary(StackPanel document, string sessionId, JsonElement summary, JsonElement providers, bool hasText)
    {
        var panel = new StackPanel();
        panel.Children.Add(LedgerUi.Heading("Summary"));
        JsonElement current = summary.GetProperty("current");
        JsonElement draft = summary.GetProperty("draft");
        bool exists = current.ValueKind == JsonValueKind.Object;
        string? expected = exists ? Read(current, "id") : null;

        var generate = new Button
        {
            Content = "Generate with external model…",
            HorizontalAlignment = HorizontalAlignment.Left,
            IsEnabled = hasText && canWork(),
        };
        generate.Click += async (_, _) =>
        {
            if (closed || working || !canWork()) return;
            var dialog = new ExternalModelWindow(owner, sessionId, providers);
            if (dialog.ShowDialog() == true && dialog.Request is { } request)
                await RunAsync(request, "summarize");
        };

        if (exists)
        {
            if (current.GetProperty("stale").GetBoolean()) panel.Children.Add(LedgerUi.Caption("Transcript changed since this summary."));
            AddLine(Read(current, "text"), panel: panel, body: true);
        }
        else panel.Children.Add(LedgerUi.Caption("No summary yet."));

        ShowTextEditor(exists ? "Edit summary" : "Create summary…", exists ? Read(current, "text") : "",
            "Summary saved.", text => new
            {
                op = "save_summary", session_id = sessionId, expected_revision_id = expected, text,
            }, panel: panel, alternate: !exists && hasText ? generate : null, saveOperation: "save_summary", primary: !exists);
        if (exists && hasText) panel.Children.Add(generate);
        if (draft.ValueKind == JsonValueKind.Object)
        {
            if (draft.GetProperty("stale").GetBoolean()) panel.Children.Add(LedgerUi.Caption("Generate a new draft from the updated transcript."));
            else
            {
                string draftId = Read(draft, "id");
                ShowTextEditor("Review generated draft", Read(draft, "text"), "Summary saved.", text => new
                {
                    op = "save_summary", session_id = sessionId, expected_revision_id = expected,
                    draft_id = draftId, text,
                }, panel: panel, saveOperation: "save_summary");
            }
        }
        var summaryBlock = new Border { Child = panel, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(16, 0, 0, 0) };
        summaryBlock.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        document.Children.Add(summaryBlock);
    }

    private void AddExport(string sessionId, StackPanel panel)
    {
        var button = new Button { Content = "Export note", HorizontalAlignment = HorizontalAlignment.Left };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        button.Click += async (_, _) =>
        {
            if (working || closed) return;
            if (MessageBox.Show(owner, "Export creates an unencrypted file.", "Export note",
                    MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
            var path = new SaveFileDialog
            {
                FileName = "VoiceLedger-note",
                DefaultExt = ".txt",
                Filter = "Text (*.txt)|*.txt|Markdown (*.md)|*.md|JSON (*.json)|*.json",
            };
            if (path.ShowDialog(owner) != true) return;
            string format = new[] { "text", "markdown", "json" }[path.FilterIndex - 1];
            button.IsEnabled = false;
            try
            {
                byte[] data = await Task.Run(() => NativeCore.SpeechRequest(
                    SpeechWorker.Request(new { op = "export", session_id = sessionId, format })));
                try { await File.WriteAllBytesAsync(path.FileName, data); }
                finally { Array.Clear(data); }
                status.Text = "Note exported.";
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
                or InvalidOperationException or TypeInitializationException)
            {
                status.Text = "Note export failed.";
            }
            finally { button.IsEnabled = true; }
        };
        button.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(button);
        panel.Children.Add(status);
    }

    private void ShowTranslation(string sessionId, JsonElement line, StackPanel row, StackPanel edits)
    {
        JsonElement revision = line.GetProperty("translation");
        bool exists = revision.ValueKind == JsonValueKind.Object;
        string initial = exists ? Read(revision, "text") : "";
        if (exists)
        {
            string author = Read(revision, "authorship") == "manual" ? "Manual" : "Machine";
            string stale = revision.GetProperty("stale").GetBoolean() ? " · Outdated source" : "";
            AddLine($"Simplified Chinese · {author}{stale}", bold: true, panel: row);
            AddLine(initial, panel: row);
        }
        if (Read(line, "language") != "en") return;
        string utteranceId = Read(line, "utterance_id");
        string sourceRevision = Read(line, "revision_id");
        string? expected = exists ? Read(revision, "revision_id") : null;
        ShowTextEditor(exists ? "Edit translation" : "Add Chinese translation", initial, "Translation saved.",
            text => new
            {
                op = "save_translation", session_id = sessionId, utterance_id = utteranceId,
                source_revision_id = sourceRevision, expected_translation_id = expected, text,
            }, panel: edits);
    }

    private void ShowTextEditor(string label, string initial, string success, Func<string, object> action,
        int maxLength = 8192, bool allowBlank = false, StackPanel? panel = null, Button? alternate = null,
        string saveOperation = "save_translation", bool primary = false)
    {
        panel ??= content;
        var edit = new Button
        {
            Content = label,
            HorizontalAlignment = HorizontalAlignment.Left,
            IsEnabled = canWork(), Margin = new Thickness(0, 6, 0, 0),
        };
        if (primary) LedgerUi.Primary(edit);
        var input = new TextBox
        {
            Text = initial, TextWrapping = TextWrapping.Wrap, AcceptsReturn = !allowBlank,
            MaxLength = maxLength, MinHeight = allowBlank ? 36 : 86, MaxHeight = 240,
            VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Visibility = Visibility.Collapsed, Margin = new Thickness(0, 5, 0, 0),
        };
        AutomationProperties.SetName(input, label);
        var save = LedgerUi.Primary(new Button
        {
            Content = "Save", IsEnabled = allowBlank || !string.IsNullOrWhiteSpace(initial),
        });
        var actions = new WrapPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
        var cancel = new Button { Content = "Cancel", Margin = new Thickness(6, 0, 8, 0) };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        edit.Click += (_, _) =>
        {
            if (working || !canWork()) return;
            input.Visibility = actions.Visibility = Visibility.Visible;
            edit.Visibility = Visibility.Collapsed;
            input.Focus();
        };
        cancel.Click += (_, _) =>
        {
            if (working) return;
            input.Text = initial;
            input.Visibility = actions.Visibility = error.Visibility = Visibility.Collapsed;
            edit.Visibility = Visibility.Visible;
            edit.Focus();
        };
        bool ValidText() => (allowBlank || !string.IsNullOrWhiteSpace(input.Text)) && Encoding.UTF8.GetByteCount(input.Text) <= 8192;
        input.TextChanged += (_, _) =>
        {
            save.IsEnabled = ValidText();
            if (alternate is not null) alternate.IsEnabled = canWork() && string.IsNullOrWhiteSpace(input.Text);
        };
        save.Click += async (_, _) =>
        {
            if (working || !canWork() || !ValidText()) return;
            working = true;
            save.IsEnabled = false;
            input.IsReadOnly = true;
            string request = SpeechWorker.Request(action(input.Text));
            int result = 0;
            try { await Task.Run(() => NativeCore.SpeechRequest(request)); }
            catch (CoreException failure) { result = failure.Code; }
            catch (Exception failure) when (failure is TypeInitializationException or EntryPointNotFoundException)
            {
                result = -31;
            }
            finally
            {
                working = false;
                save.IsEnabled = ValidText();
                input.IsReadOnly = false;
            }
            if (closed) return;
            if (result == 0) await LoadAsync(success);
            else
            {
                error.Text = ResultText(result, saveOperation);
                error.Visibility = Visibility.Visible;
            }
        };
        actions.Children.Add(save);
        actions.Children.Add(cancel);
        if (alternate is not null) actions.Children.Add(alternate);
        panel.Children.Add(edit);
        panel.Children.Add(input);
        panel.Children.Add(actions);
        panel.Children.Add(error);
    }

    private async Task RunAsync(object action, string operation)
    {
        if (working || !canWork() || closed) return;
        working = true;
        cancelled = false;
        if (!sessions)
        {
            sessionAudio?.Dispose();
            sessionAudio = null;
            content.Children.Clear();
        }
        var progress = new StackPanel();
        AddLine(operation switch
        {
            "install" => "Downloading and verifying model…",
            "translate" => "Translating saved text…",
            "summarize" => "Generating summary…",
            "transcribe_external" => "Transcribing with external service…",
            _ => "Transcribing saved audio…",
        }, panel: progress);
        partial.Text = "";
        progress.Children.Add(partial);
        var cancel = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Left };
        cancel.Click += (_, _) => Cancel();
        progress.Children.Add(cancel);
        content.Children.Insert(sessions && content.Children.Count > 0 ? 1 : 0, progress);
        progress.BringIntoView();
        int result = -31;
        try
        {
            bool refreshed = operation is "transcribe_external" or "summarize"
                || await Task.Run(() => DeviceProfiler.Capture(SpeechWorker.ProfileDirectory));
            if (closed || cancelled || !canWork()) return;
            if (!refreshed)
            {
                result = -34;
                return;
            }
            using var cancellation = new CancellationTokenSource();
            worker = cancellation;
            result = await SpeechWorker.RunAsync(SpeechWorker.Request(action), line =>
            {
                if (!closed && !cancelled)
                {
                    using var snapshot = line.Length == 0 ? null : JsonDocument.Parse(line);
                    partial.Text = snapshot is not null && snapshot.RootElement.TryGetProperty("text", out var text)
                        ? text.GetString() ?? ""
                        : "";
                }
                return Task.CompletedTask;
            }, cancellation.Token);
        }
        finally
        {
            worker = null;
            working = false;
            progress.Children.Remove(partial);
            content.Children.Remove(progress);
            partial.Text = "";
            if (!closed)
            {
                await LoadAsync(cancelled ? "Speech task cancelled." : ResultText(result, operation));
            }
        }
    }

    private void Cancel()
    {
        cancelled = true;
        worker?.Cancel();
    }

    private static string ResultText(int result, string operation) => result switch
    {
        0 when operation == "install" => "Model verified.",
        0 when operation == "translate" => "Translation complete.",
        0 when operation == "summarize" => "Summary generated.",
        0 when operation == "transcribe_external" => "External transcription complete.",
        0 => "Saved audio processed.",
        -32 => "No committed audio is available in this session.",
        -33 => "Download the model first.",
        -34 => "Speech task paused by recording or device limits.",
        -35 => "Download interrupted. Retry to resume.",
        -36 => "Model checksum failed.",
        -37 => "Another speech task is running.",
        -38 when operation == "transcribe_external" => "External transcription paused. Send again to resume from saved progress.",
        -38 when operation == "summarize" => "Summary generation paused. Generate again when ready.",
        -38 => "Local task paused. Resume from saved progress.",
        -39 when operation is "summarize" or "save_summary" => "The summary or transcript changed. Refresh the note and try again.",
        -39 => "The source or translation changed. Reopen the editor with the current revision.",
        -40 => "Some lines exceeded the translation length limit. Completed translations were saved.",
        -41 => "Check the external service address, model and API key.",
        -42 => "The external service rejected the API key or permissions.",
        -43 => "The external service reached its rate limit. Try again later.",
        -44 => "Could not connect to the external service.",
        -45 when operation == "summarize" => "The external service did not return a complete summary.",
        -45 => "The external service could not transcribe the audio.",
        -46 => "No saved transcript is available.",
        -47 => "This transcript exceeds the summary generation limit.",
        _ when operation == "summarize" => "Summary generation stopped.",
        _ when operation == "save_summary" => "Could not save the summary.",
        _ when operation == "transcribe_external" => "External transcription stopped.",
        _ => "Local speech task stopped.",
    };

    private static string? JobStatus(JsonElement job) => Read(job, "state") switch
    {
        "running" => "Finishing transcription. Refresh the note to see new text.",
        "deferred" when Read(job, "reason") == "worker_interrupted" => "Transcription was interrupted. Resume from saved progress.",
        "deferred" => "Transcription paused. Resume from saved progress.",
        "failed" => "The speech worker failed. Saved progress can be retried.",
        _ => null,
    };

    private void AddLine(string text, bool bold = false, StackPanel? panel = null, bool body = false)
    {
        (panel ?? content).Children.Add(new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            FontSize = body ? 17 : 14,
            LineHeight = body ? 27 : double.NaN,
            Margin = new Thickness(0, bold ? 12 : 0, 0, 5),
        });
    }

    private static string Read(JsonElement json, string field) => json.GetProperty(field).GetString() ?? "";
    private static string Mib(long bytes) => $"{bytes / 1048576.0:F1} MiB";

    private static string Status(string? reason) => reason switch
    {
        null => "Compatible candidate",
        "device_profile" => "Device capabilities unavailable",
        "abi" or "os_version" or "cpu_features" => "Incompatible device",
        "storage_space" => "Insufficient storage",
        "storage_unknown" => "Available storage unknown",
        "memory_budget" => "Insufficient available RAM",
        "memory_unknown" => "Peak RAM or memory budget unknown",
        "runtime_unavailable" => "Local runtime unavailable",
        "memory_pressure" => "Low memory",
        "thermal_pressure" => "Thermal pressure",
        "battery_pressure" => "Battery pressure",
        _ => "Compatibility unconfirmed",
    };
}

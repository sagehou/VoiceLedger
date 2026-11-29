using System;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using VoiceLedger.Core;

namespace VoiceLedger;

internal sealed class ExternalModelWindow : Window
{
    private readonly StackPanel fields = new() { Margin = new Thickness(18) };

    internal object? Request { get; private set; }

    internal ExternalModelWindow(Window owner, string sessionId, JsonElement presets,
        JsonElement? savedTracks = null, int sourceLanguage = 0)
    {
        bool summary = savedTracks is null;
        Owner = owner;
        Title = summary ? "Generate summary" : "External transcription";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        MaxHeight = SystemParameters.WorkArea.Height - 32;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        var tracks = new ComboBox
        {
            ItemsSource = savedTracks?.EnumerateArray()
                .Where(track => track.GetProperty("committed_chunks").GetInt64() > 0)
                .Select(track => new Track(Read(track, "id"),
                    Read(track, "source") == "mic" ? "Microphone" : "System loopback")).ToArray(),
            DisplayMemberPath = nameof(Track.Name),
            SelectedIndex = 0,
        };
        var preferences = PreferencesStore.ReadOrDefault();
        var modelDefault = summary ? preferences.Summary : preferences.Transcription;
        var options = PreferencesStore.ReadPresets(presets);
        var saved = preferences.Services.Select(profile => new ServiceChoice(
            options.First(provider => provider.Id == profile.Provider), profile, profile.Name));
        var manual = options.Select(provider => new ServiceChoice(provider, null, preferences.Services.Length == 0 ? provider.Name : $"{provider.Name} (one-time)"));
        var choices = saved.Concat(manual).ToArray();
        var providers = new ComboBox { ItemsSource = choices, DisplayMemberPath = nameof(ServiceChoice.Name) };
        var baseUrl = new TextBox { MaxLength = 2048 };
        var model = new TextBox { MaxLength = 192 };
        var language = new ComboBox
        {
            ItemsSource = SpeechWorker.Languages.Skip(1).ToArray(),
            SelectedIndex = sourceLanguage > 0 ? sourceLanguage - 1 : -1,
        };
        var credential = new PasswordBox { MaxLength = 4096 };

        if (!summary) AddField("Saved track", tracks);
        AddField("Service", providers);
        AddField("Base URL", baseUrl);
        AddField("Model ID", model);
        if (!summary) AddField("Audio language", language);
        var keyLabel = AddField("API key", credential);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        fields.Children.Add(status);
        bool savedKeyUnavailable = false;

        fields.Children.Add(new TextBlock
        {
            Text = summary
                ? "Saved transcript text will be sent to the service above, in parts for long sessions. Check its data handling and billing terms."
                : "Audio from the selected track will be sent to the service above. Check its data handling and billing terms.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 16, 0, 10),
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var send = new Button { Content = summary ? "Send text and generate" : "Send audio for transcription", Padding = new Thickness(9, 5, 9, 5) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(send);
        buttons.Children.Add(cancel);
        fields.Children.Add(buttons);

        void Refresh()
        {
            using var password = credential.SecurePassword;
            send.IsEnabled = (summary || (tracks.SelectedItem is Track && language.SelectedIndex >= 0))
                && providers.SelectedItem is ServiceChoice choice
                && !string.IsNullOrWhiteSpace(model.Text)
                && !string.IsNullOrWhiteSpace(baseUrl.Text)
                && (password.Length > 0 || (!savedKeyUnavailable
                    && (choice.Profile?.ProtectedKey is not null || choice.Preset.Id == "custom")));
        }

        providers.SelectionChanged += (_, _) =>
        {
            if (providers.SelectedItem is not ServiceChoice choice) return;
            savedKeyUnavailable = false;
            status.Visibility = Visibility.Collapsed;
            baseUrl.IsReadOnly = choice.Profile is not null || choice.Preset.Id != "custom";
            keyLabel.Content = choice.Profile?.ProtectedKey is not null ? "API key (uses saved key if blank)"
                : choice.Preset.Id == "custom" ? "API key (optional)" : "API key";
            baseUrl.Text = choice.Profile?.BaseUrl ?? choice.Preset.BaseUrl;
            model.Text = modelDefault is not null && choice.Profile?.Id == modelDefault.ServiceId
                ? modelDefault.ModelId : choice.Preset.ModelId;
            credential.Clear();
            Refresh();
        };
        baseUrl.TextChanged += (_, _) =>
        {
            credential.Clear();
            Refresh();
        };
        model.TextChanged += (_, _) => Refresh();
        language.SelectionChanged += (_, _) => Refresh();
        tracks.SelectionChanged += (_, _) => Refresh();
        credential.PasswordChanged += (_, _) => Refresh();
        send.Click += (_, _) =>
        {
            if (!send.IsEnabled || providers.SelectedItem is not ServiceChoice choice) return;
            string address = baseUrl.Text.Trim().TrimEnd('/');
            string? key = credential.Password.Trim();
            if (key.Length == 0 && choice.Profile is { ProtectedKey: not null } profile)
            {
                try { key = ServiceKey.Open(profile, address); }
                catch (Exception failure) when (ServiceKey.Failure(failure))
                {
                    savedKeyUnavailable = true;
                    status.Text = "The saved API key is unavailable. Enter a key or update the service in Settings.";
                    status.Visibility = Visibility.Visible;
                    Refresh();
                    return;
                }
            }
            var settings = new
            {
                provider = choice.Preset.Id, base_url = choice.Preset.Id == "custom" ? address : null,
                model_id = model.Text.Trim(), api_key = key,
            };
            if (summary)
                Request = new { op = "summarize", session_id = sessionId, approved = true, settings };
            else if (tracks.SelectedItem is Track track)
                Request = new
                {
                    op = "transcribe_external", session_id = sessionId, track_id = track.Id,
                    language = SpeechWorker.LanguageCode(language.SelectedIndex + 1), approved = true, settings,
                };
            else return;
            credential.Clear();
            DialogResult = true;
        };
        Closed += (_, _) => credential.Clear();
        providers.SelectedItem = choices.FirstOrDefault(choice => choice.Profile is { } profile && profile.Id == modelDefault?.ServiceId)
            ?? choices.First(choice => choice.Profile is null);
        Refresh();
    }

    private Label AddField(string name, Control control)
    {
        var label = new Label { Content = name, Target = control, Padding = new Thickness(0, 6, 0, 3) };
        fields.Children.Add(label);
        fields.Children.Add(control);
        return label;
    }

    private static string Read(JsonElement value, string key) => value.GetProperty(key).GetString() ?? "";

    private sealed record Track(string Id, string Name);
    private sealed record ServiceChoice(ProviderPreset Preset, ServiceProfile? Profile, string Name);
}

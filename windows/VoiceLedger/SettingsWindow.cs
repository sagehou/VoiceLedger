using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using VoiceLedger.Capture;
using VoiceLedger.Core;

namespace VoiceLedger;

internal sealed class SettingsWindow : Window
{
    private readonly StackPanel form = new() { Margin = new Thickness(24, 0, 24, 16), MaxWidth = 720 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly RecordingViewModel recording;
    private readonly ComboBox source = new()
    {
        ItemsSource = RecordingViewModel.SourceChoices,
        DisplayMemberPath = nameof(RecordingSource.Name),
        SelectedValuePath = nameof(RecordingSource.Mode),
    };
    private readonly ComboBox microphone = new() { DisplayMemberPath = nameof(DeviceChoice.Name) };
    private readonly ComboBox system = new() { DisplayMemberPath = nameof(DeviceChoice.Name) };
    private readonly ComboBox language = new() { ItemsSource = SpeechWorker.Languages };
    private readonly CheckBox live = new() { Content = "Live transcription by default" };
    private readonly CheckBox translate = new() { Content = "Translate English to Simplified Chinese by default" };
    private readonly ListBox profiles = new() { DisplayMemberPath = nameof(ServiceProfile.Name), MaxHeight = 145 };
    private readonly DefaultPicker transcription = new();
    private readonly DefaultPicker summary = new();
    private readonly List<ServiceProfile> services = new();
    private readonly TextBlock emptyServices = LedgerUi.Caption("No saved services.");
    private readonly StackPanel defaults = new();
    private PreferencesSnapshot? original;
    private bool saving;

    internal AppPreferences? Saved { get; private set; }

    internal SettingsWindow(RecordingViewModel recording)
    {
        this.recording = recording;
        Title = "Settings";
        Width = 660;
        Height = 740;
        MinWidth = 420;
        MinHeight = 400;
        MaxHeight = SystemParameters.WorkArea.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        LedgerUi.StyleWindow(this);
        var layout = new DockPanel();
        var header = LedgerUi.Heading("Settings", page: true);
        header.Margin = new Thickness(24, 20, 24, 14);
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        var footer = new StackPanel { Margin = new Thickness(24, 8, 24, 10) };
        var footerSurface = new Border { Child = footer, BorderThickness = new Thickness(0, 1, 0, 0) };
        footerSurface.SetResourceReference(Border.BackgroundProperty, "PaperBrush");
        footerSurface.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        DockPanel.SetDock(footerSurface, Dock.Bottom);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var save = LedgerUi.Primary(new Button { Content = "Save settings", IsEnabled = false });
        save.Click += async (_, _) => await SaveAsync(save);
        actions.Children.Add(save);
        actions.Children.Add(new Button
        {
            Content = "Close", IsCancel = true, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(8, 0, 0, 0),
        });
        footer.Children.Add(status);
        footer.Children.Add(actions);
        layout.Children.Add(footerSurface);
        layout.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = layout;
        Closing += (_, args) => { if (saving) args.Cancel = true; };

        var links = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        AddButton(links, "Local models", () => new ModelsWindow(() => recording.CanSelect) { Owner = this }.ShowDialog());
        AddButton(links, "Sync & privacy", () => new SyncPrivacyWindow { Owner = this }.ShowDialog());
        form.Children.Add(links);

        Loaded += async (_, _) =>
        {
            try
            {
                original = await Task.Run(() => PreferencesStore.Read());
                if (!IsLoaded) return;
                Build(original);
                save.IsEnabled = true;
            }
            catch (Exception failure) when (SettingsFailure(failure))
            {
                status.Text = "Could not load settings.";
            }
        };
    }

    private void Build(PreferencesSnapshot snapshot)
    {
        RecordingDefaults saved = snapshot.Preferences.Recording;
        var recordingFields = new StackPanel();
        recordingFields.Children.Add(LedgerUi.Heading("Recording and language"));
        source.SelectedValue = Enum.Parse<SourceMode>(saved.SourceMode, ignoreCase: true);
        Field(recordingFields, "Default recording source", source);
        LoadDevices(microphone, recording.Microphones, saved.MicrophoneId);
        Field(recordingFields, "Default microphone", microphone);
        LoadDevices(system, recording.RenderEndpoints, saved.SystemId);
        Field(recordingFields, "Default system audio device", system);
        live.IsChecked = saved.LiveTranscription;
        live.Margin = new Thickness(0, 10, 0, 6);
        recordingFields.Children.Add(live);
        language.SelectedIndex = SpeechWorker.LanguageIndex(saved.Language);
        Field(recordingFields, "Default transcription language", language);
        translate.IsChecked = saved.LiveTranslation;
        translate.Margin = new Thickness(0, 8, 0, 0);
        recordingFields.Children.Add(translate);
        form.Children.Add(LedgerUi.Panel(recordingFields));

        var serviceFields = new StackPanel();
        serviceFields.Children.Add(LedgerUi.Heading("External models"));
        serviceFields.Children.Add(emptyServices);
        services.AddRange(snapshot.Preferences.Services);
        AutomationProperties.SetName(profiles, "Saved services");
        serviceFields.Children.Add(profiles);
        var profileActions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var add = AddButton(profileActions, "Add service", () => EditProfile(snapshot, null));
        var edit = AddButton(profileActions, "Edit service", () =>
        {
            if (profiles.SelectedItem is ServiceProfile profile) EditProfile(snapshot, profile);
        });
        var remove = AddButton(profileActions, "Remove service", () =>
        {
            if (profiles.SelectedItem is not ServiceProfile profile) return;
            ModelDefault? speech = ReadDefault(transcription);
            ModelDefault? text = ReadDefault(summary);
            services.Remove(profile);
            RefreshProfiles(speech, text);
        });
        profiles.SelectionChanged += (_, _) => RefreshActions();
        serviceFields.Children.Add(profileActions);
        defaults.Margin = new Thickness(0, 14, 0, 0);
        defaults.Children.Add(LedgerUi.Heading("Default models"));
        Field(defaults, "Transcription service", transcription.Service);
        Field(defaults, "Transcription model ID", transcription.Model);
        Field(defaults, "Summary service", summary.Service);
        Field(defaults, "Summary model ID", summary.Model);
        serviceFields.Children.Add(defaults);
        form.Children.Add(LedgerUi.Panel(serviceFields));
        transcription.Service.SelectionChanged += (_, _) => FillModel(transcription, snapshot.ExternalTranscriptionProviders);
        summary.Service.SelectionChanged += (_, _) => FillModel(summary, snapshot.SummaryProviders);
        RefreshProfiles(snapshot.Preferences.Transcription, snapshot.Preferences.Summary);
        RefreshActions();

        void RefreshActions()
        {
            add.IsEnabled = services.Count < snapshot.ServiceLimit;
            edit.IsEnabled = remove.IsEnabled = profiles.SelectedItem is ServiceProfile;
        }
    }

    private void EditProfile(PreferencesSnapshot snapshot, ServiceProfile? profile)
    {
        if (profile is null && services.Count >= snapshot.ServiceLimit) return;
        var dialog = new ServiceProfileWindow(this, snapshot.ExternalTranscriptionProviders, profile);
        if (dialog.ShowDialog() != true || dialog.Saved is not { } saved) return;
        ModelDefault? speech = ReadDefault(transcription);
        ModelDefault? text = ReadDefault(summary);
        if (profile is null) services.Add(saved);
        else services[services.IndexOf(profile)] = saved;
        // A changed provider should offer that provider's model for each task.
        if (profile is not null && profile.Provider != saved.Provider)
        {
            if (speech?.ServiceId == saved.Id)
                speech = speech with { ModelId = snapshot.ExternalTranscriptionProviders.First(p => p.Id == saved.Provider).ModelId };
            if (text?.ServiceId == saved.Id)
                text = text with { ModelId = snapshot.SummaryProviders.First(p => p.Id == saved.Provider).ModelId };
        }
        RefreshProfiles(speech, text, saved.Id);
    }

    private void RefreshProfiles(ModelDefault? speech, ModelDefault? text, Guid? selected = null)
    {
        emptyServices.Visibility = services.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        defaults.Visibility = profiles.Visibility = services.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        profiles.ItemsSource = services.ToArray();
        profiles.SelectedItem = services.FirstOrDefault(profile => profile.Id == selected) ?? services.FirstOrDefault();
        var choices = new List<ServiceChoice> { new(null, "Choose when sending") };
        choices.AddRange(services.Select(profile => new ServiceChoice(profile, profile.Name)));
        SetDefault(transcription, speech, choices);
        SetDefault(summary, text, choices);
    }

    private static void SetDefault(DefaultPicker picker, ModelDefault? selection, List<ServiceChoice> choices)
    {
        picker.Service.ItemsSource = choices;
        picker.Service.SelectedItem = choices.FirstOrDefault(choice => choice.Profile?.Id == selection?.ServiceId) ?? choices[0];
        if (picker.Service.SelectedItem is ServiceChoice { Profile: not null })
            picker.Model.Text = selection?.ModelId ?? "";
    }

    private static void FillModel(DefaultPicker picker, ProviderPreset[] providers)
    {
        var profile = (picker.Service.SelectedItem as ServiceChoice)?.Profile;
        picker.Model.IsEnabled = profile is not null;
        picker.Model.Text = profile is null ? "" : providers.First(item => item.Id == profile.Provider).ModelId;
    }

    private static ModelDefault? ReadDefault(DefaultPicker picker) =>
        (picker.Service.SelectedItem as ServiceChoice)?.Profile is { } profile
            ? new ModelDefault(profile.Id, picker.Model.Text.Trim()) : null;

    private async Task SaveAsync(Button save)
    {
        if (!save.IsEnabled || original is not { } snapshot) return;
        saving = true;
        form.IsEnabled = false;
        save.IsEnabled = false;
        status.Text = "";
        var preferences = snapshot.Preferences with
        {
            Recording = snapshot.Preferences.Recording with
            {
                SourceMode = ((SourceMode)source.SelectedValue).ToString().ToLowerInvariant(),
                MicrophoneId = (microphone.SelectedItem as DeviceChoice)?.Id,
                SystemId = (system.SelectedItem as DeviceChoice)?.Id,
                LiveTranscription = live.IsChecked == true,
                Language = SpeechWorker.LanguageCode(language.SelectedIndex),
                LiveTranslation = translate.IsChecked == true,
            },
            Services = services.ToArray(), Transcription = ReadDefault(transcription), Summary = ReadDefault(summary),
        };
        try
        {
            Saved = await Task.Run(() => PreferencesStore.Save(preferences));
            saving = false;
            if (IsLoaded) DialogResult = true;
        }
        catch (CoreException failure)
        {
            status.Text = failure.Code switch
            {
                -39 => "Settings changed. Reopen this page and try again.",
                -41 => "Check the service addresses and default model IDs.",
                _ => "Could not save settings.",
            };
        }
        catch (Exception failure) when (SettingsFailure(failure))
        {
            status.Text = "Could not save settings.";
        }
        finally
        {
            saving = false;
            form.IsEnabled = true;
            save.IsEnabled = true;
        }
    }

    private static bool SettingsFailure(Exception failure) => failure is InvalidOperationException or JsonException
        or EntryPointNotFoundException or TypeInitializationException or DllNotFoundException;

    private static void LoadDevices(ComboBox picker, IReadOnlyList<CaptureEndpoint> devices, string? id)
    {
        var choices = new List<DeviceChoice> { new(null, "Windows default") };
        choices.AddRange(devices.Select(device => new DeviceChoice(device.Id, device.IsAvailable
            ? device.Name : $"{device.Name} (unavailable)")));
        if (id is not null && choices.All(choice => choice.Id != id))
            choices.Add(new DeviceChoice(id, "Saved device unavailable"));
        picker.ItemsSource = choices;
        picker.SelectedItem = choices.First(choice => choice.Id == id);
    }

    internal static Label Field(Panel panel, string name, Control control)
    {
        var label = new Label { Content = name, Target = control, Padding = new Thickness(0, 6, 0, 3) };
        panel.Children.Add(label);
        panel.Children.Add(control);
        return label;
    }

    private static Button AddButton(Panel panel, string text, Action click)
    {
        var button = new Button { Content = text, Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(0, 0, 7, 5) };
        button.Click += (_, _) => click();
        panel.Children.Add(button);
        return button;
    }

    private sealed record DeviceChoice(string? Id, string Name);
    private sealed record ServiceChoice(ServiceProfile? Profile, string Name);

    private sealed class DefaultPicker
    {
        internal ComboBox Service { get; } = new() { DisplayMemberPath = nameof(ServiceChoice.Name) };
        internal TextBox Model { get; } = new() { MaxLength = 192, IsEnabled = false };
    }
}

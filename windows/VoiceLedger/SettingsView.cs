using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using VoiceLedger.Capture;
using VoiceLedger.Core;

namespace VoiceLedger;

internal sealed class SettingsView : UserControl
{
    private readonly StackPanel form = new() { Margin = new Thickness(44, 0, 44, 24), MaxWidth = 980 };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Window owner;
    private readonly RecordingViewModel recording;
    private readonly Action<AppPreferences> apply;
    private readonly ComboBox source = new()
    {
        ItemsSource = RecordingViewModel.SourceChoices,
        DisplayMemberPath = nameof(RecordingSource.Name),
        SelectedValuePath = nameof(RecordingSource.Mode),
    };
    private readonly ComboBox microphone = new() { DisplayMemberPath = nameof(DeviceChoice.Name) };
    private readonly ComboBox system = new() { DisplayMemberPath = nameof(DeviceChoice.Name) };
    private readonly ComboBox language = new() { ItemsSource = SpeechWorker.Languages };
    private readonly CheckBox live = new() { Content = UiText.Get("LiveTranscription") };
    private readonly ComboBox liveModel = new() { ItemsSource = LiveTranscript.Models, DisplayMemberPath = nameof(LiveModelChoice.Name) };
    private readonly CheckBox translate = new()
    {
        Content = new TextBlock { Text = UiText.Get("TranslateEnglishToSimplifiedChinese"), TextWrapping = TextWrapping.Wrap },
    };
    private readonly ListBox profiles = new() { DisplayMemberPath = nameof(ServiceProfile.Name), MaxHeight = 145 };
    private readonly DefaultPicker transcription = new();
    private readonly DefaultPicker summary = new();
    private readonly List<ServiceProfile> services = new();
    private readonly TextBlock emptyServices = LedgerUi.Caption(UiText.Get("NoSavedServices"));
    private readonly StackPanel defaults = new();
    private Border? defaultModels;
    private readonly ComboBox interfaceLanguage = new()
    {
        DisplayMemberPath = nameof(LanguageChoice.Name), SelectedValuePath = nameof(LanguageChoice.Language),
    };
    private AppLanguage savedLanguage;
    private PreferencesSnapshot? original;

    internal bool IsSaving { get; private set; }

    internal SettingsView(Window owner, RecordingViewModel recording, Action<AppPreferences> apply)
    {
        this.owner = owner;
        this.recording = recording;
        this.apply = apply;
        var layout = new DockPanel();
        var header = LedgerUi.Heading(UiText.Get("Settings"), page: true);
        header.Margin = new Thickness(44, 30, 44, 22);
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        var footer = new StackPanel { Margin = new Thickness(44, 12, 44, 14) };
        var footerSurface = new Border { Child = footer, BorderThickness = new Thickness(0, 1, 0, 0) };
        footerSurface.SetResourceReference(Border.BackgroundProperty, "PaperBrush");
        footerSurface.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        DockPanel.SetDock(footerSurface, Dock.Bottom);
        var save = LedgerUi.Primary(new Button { Content = UiText.Get("SaveSettings"), IsEnabled = false, Margin = new Thickness(16, 0, 0, 0) });
        save.Click += async (_, _) => await SaveAsync(save);
        DockPanel.SetDock(save, Dock.Right);
        var actions = new DockPanel();
        actions.Children.Add(save);
        status.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        actions.Children.Add(status);
        footer.Children.Add(actions);
        layout.Children.Add(footerSurface);
        layout.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = layout;

        Loaded += async (_, _) =>
        {
            try
            {
                var (preferences, locale) = await Task.Run(() => (PreferencesStore.Read(), UiText.ReadLanguage()));
                if (!IsLoaded) return;
                original = preferences;
                savedLanguage = locale;
                Build(preferences);
                save.IsEnabled = true;
            }
            catch (Exception failure) when (SettingsFailure(failure))
            {
                status.Text = UiText.Get("CouldNotLoadSettings");
            }
        };
    }

    private void OpenLocalModels()
    {
        var dialog = new Window
        {
            Owner = owner, Title = UiText.Get("LocalModels"), Width = 680, Height = 710, MinWidth = 440, MinHeight = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        LedgerUi.StyleWindow(dialog);
        using var models = new ModelsView(dialog, () => recording.CanSelect, dialog.Close);
        dialog.Content = models;
        dialog.ShowDialog();
        _ = recording.RefreshLiveModelAsync();
    }

    private void Build(PreferencesSnapshot snapshot)
    {
        RecordingDefaults saved = snapshot.Preferences.Recording;
        var display = new StackPanel { MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left };
        interfaceLanguage.ItemsSource = new LanguageChoice[]
        {
            new(AppLanguage.System, UiText.Get("FollowSystem")),
            new(AppLanguage.SimplifiedChinese, "简体中文"),
            new(AppLanguage.English, "English"),
            new(AppLanguage.Japanese, "日本語"),
        };
        interfaceLanguage.SelectedValue = savedLanguage;
        interfaceLanguage.MinWidth = 230;
        AutomationProperties.SetAutomationId(interfaceLanguage, "InterfaceLanguageSelector");
        Field(display, UiText.Get("InterfaceLanguage"), interfaceLanguage);
        form.Children.Add(LedgerUi.Panel(display));

        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        form.Children.Add(columns);

        var recordingFields = new StackPanel();
        recordingFields.Children.Add(LedgerUi.Heading(UiText.Get("RecordingDefaults")));
        source.SelectedValue = Enum.Parse<SourceMode>(saved.SourceMode, ignoreCase: true);
        Field(recordingFields, UiText.Get("AudioSource"), source);
        LoadDevices(microphone, recording.Microphones, saved.MicrophoneId);
        Field(recordingFields, UiText.Get("Microphone"), microphone);
        LoadDevices(system, recording.RenderEndpoints, saved.SystemId);
        Field(recordingFields, UiText.Get("SystemAudioDevice"), system);
        live.IsChecked = saved.LiveTranscription;
        live.Margin = new Thickness(0, 10, 0, 6);
        recordingFields.Children.Add(live);
        liveModel.SelectedItem = LiveTranscript.SelectModel(saved.LiveModelId);
        AutomationProperties.SetAutomationId(liveModel, "DefaultLiveModelSelector");
        Field(recordingFields, UiText.Get("LiveModelLabel"), liveModel);
        language.SelectedIndex = SpeechWorker.LanguageIndex(saved.Language);
        Field(recordingFields, UiText.Get("TranscriptionLanguage"), language);
        translate.IsChecked = saved.LiveTranslation;
        translate.Margin = new Thickness(0, 8, 0, 0);
        recordingFields.Children.Add(translate);
        var local = new StackPanel();
        local.Children.Add(LedgerUi.Panel(recordingFields));
        var tools = new StackPanel();
        tools.Children.Add(LedgerUi.Heading(UiText.Get("Device")));
        var links = new WrapPanel();
        AddButton(links, UiText.Get("LocalModels"), OpenLocalModels);
        AddButton(links, UiText.Get("SyncPrivacy"), () => new SyncPrivacyWindow { Owner = owner }.ShowDialog());
        tools.Children.Add(links);
        local.Children.Add(LedgerUi.Panel(tools));
        columns.Children.Add(local);

        var external = new StackPanel();
        Grid.SetColumn(external, 2);
        columns.Children.Add(external);
        var serviceFields = new StackPanel();
        serviceFields.Children.Add(LedgerUi.Heading(UiText.Get("ExternalServices")));
        serviceFields.Children.Add(emptyServices);
        services.AddRange(snapshot.Preferences.Services);
        AutomationProperties.SetName(profiles, UiText.Get("SavedServices"));
        serviceFields.Children.Add(profiles);
        var profileActions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var add = AddButton(profileActions, UiText.Get("AddService"), () => EditProfile(snapshot, null));
        var edit = AddButton(profileActions, UiText.Get("EditService"), () =>
        {
            if (profiles.SelectedItem is ServiceProfile profile) EditProfile(snapshot, profile);
        });
        var remove = AddButton(profileActions, UiText.Get("RemoveService"), () =>
        {
            if (profiles.SelectedItem is not ServiceProfile profile) return;
            ModelDefault? speech = ReadDefault(transcription);
            ModelDefault? text = ReadDefault(summary);
            services.Remove(profile);
            RefreshProfiles(speech, text);
        });
        profiles.SelectionChanged += (_, _) => RefreshActions();
        serviceFields.Children.Add(profileActions);
        external.Children.Add(LedgerUi.Panel(serviceFields));
        defaults.Children.Add(LedgerUi.Heading(UiText.Get("DefaultModels")));
        Field(defaults, UiText.Get("TranscriptionService"), transcription.Service);
        Field(defaults, UiText.Get("TranscriptionModelId"), transcription.Model);
        Field(defaults, UiText.Get("SummaryService"), summary.Service);
        Field(defaults, UiText.Get("SummaryModelId"), summary.Model);
        defaultModels = LedgerUi.Panel(defaults);
        external.Children.Add(defaultModels);
        transcription.Service.SelectionChanged += (_, _) => FillModel(transcription, snapshot.ExternalTranscriptionProviders);
        summary.Service.SelectionChanged += (_, _) => FillModel(summary, snapshot.SummaryProviders);
        RefreshProfiles(snapshot.Preferences.Transcription, snapshot.Preferences.Summary);
        RefreshActions();

        void RefreshActions()
        {
            add.IsEnabled = services.Count < snapshot.ServiceLimit;
            edit.Visibility = remove.Visibility = services.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            edit.IsEnabled = remove.IsEnabled = profiles.SelectedItem is ServiceProfile;
        }
    }

    private void EditProfile(PreferencesSnapshot snapshot, ServiceProfile? profile)
    {
        if (profile is null && services.Count >= snapshot.ServiceLimit) return;
        var dialog = new ServiceProfileWindow(owner, snapshot.ExternalTranscriptionProviders, profile);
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
        profiles.Visibility = services.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (defaultModels is not null) defaultModels.Visibility = profiles.Visibility;
        profiles.ItemsSource = services.ToArray();
        profiles.SelectedItem = services.FirstOrDefault(profile => profile.Id == selected) ?? services.FirstOrDefault();
        var choices = new List<ServiceChoice> { new(null, UiText.Get("ChooseWhenSending")) };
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
        IsSaving = true;
        form.IsEnabled = false;
        save.IsEnabled = false;
        status.Text = "";
        var selectedLanguage = (AppLanguage)interfaceLanguage.SelectedValue;
        var preferences = snapshot.Preferences with
        {
            Recording = snapshot.Preferences.Recording with
            {
                SourceMode = ((SourceMode)source.SelectedValue).ToString().ToLowerInvariant(),
                MicrophoneId = (microphone.SelectedItem as DeviceChoice)?.Id,
                SystemId = (system.SelectedItem as DeviceChoice)?.Id,
                LiveTranscription = live.IsChecked == true,
                LiveModelId = (liveModel.SelectedItem as LiveModelChoice)?.Id,
                Language = SpeechWorker.LanguageCode(language.SelectedIndex),
                LiveTranslation = translate.IsChecked == true,
            },
            Services = services.ToArray(), Transcription = ReadDefault(transcription), Summary = ReadDefault(summary),
        };
        try
        {
            AppPreferences saved = await Task.Run(() => PreferencesStore.Save(preferences));
            original = snapshot with { Preferences = saved };
            apply(saved);
            if (selectedLanguage != savedLanguage)
            {
                try
                {
                    await Task.Run(() => UiText.SaveLanguage(selectedLanguage));
                    savedLanguage = selectedLanguage;
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    status.Text = UiText.Get("UiLanguageSaveFailed");
                    return;
                }
            }
            status.Text = UiText.Get(selectedLanguage == UiText.StartupLanguage ? "SettingsSaved" : "UiLanguageRestart");
        }
        catch (CoreException failure)
        {
            status.Text = failure.Code switch
            {
                -39 => UiText.Get("SettingsChangedReopenThisPageAnd"),
                -41 => UiText.Get("CheckTheServiceAddressesAndDefault"),
                _ => UiText.Get("CouldNotSaveSettings"),
            };
        }
        catch (Exception failure) when (SettingsFailure(failure))
        {
            status.Text = UiText.Get("CouldNotSaveSettings");
        }
        finally
        {
            IsSaving = false;
            form.IsEnabled = true;
            save.IsEnabled = true;
        }
    }

    private static bool SettingsFailure(Exception failure) => failure is InvalidOperationException or JsonException
        or EntryPointNotFoundException or TypeInitializationException or DllNotFoundException;

    private static void LoadDevices(ComboBox picker, IReadOnlyList<CaptureEndpoint> devices, string? id)
    {
        var choices = new List<DeviceChoice> { new(null, UiText.Get("WindowsDefault")) };
        choices.AddRange(devices.Select(device => new DeviceChoice(device.Id, device.IsAvailable
            ? device.Name : UiText.Format("DeviceUnavailableLabel", device.Name))));
        if (id is not null && choices.All(choice => choice.Id != id))
            choices.Add(new DeviceChoice(id, UiText.Get("SavedDeviceUnavailable")));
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

    private sealed record LanguageChoice(AppLanguage Language, string Name);
    private sealed record DeviceChoice(string? Id, string Name);
    private sealed record ServiceChoice(ServiceProfile? Profile, string Name);

    private sealed class DefaultPicker
    {
        internal ComboBox Service { get; } = new() { DisplayMemberPath = nameof(ServiceChoice.Name) };
        internal TextBox Model { get; } = new() { MaxLength = 192, IsEnabled = false };
    }
}

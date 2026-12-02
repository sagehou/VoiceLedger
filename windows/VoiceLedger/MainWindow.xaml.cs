using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace VoiceLedger;

public partial class MainWindow : Window
{
    private readonly RecordingViewModel viewModel = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Forms.NotifyIcon tray = new() { Icon = System.Drawing.SystemIcons.Application, Text = "VoiceLedger" };
    private readonly Forms.ToolStripMenuItem trayStop = new(UiText.Get("StopRecording"));
    private bool closePromptPending;

    public MainWindow()
    {
        InitializeComponent();
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(UiText.Culture.IetfLanguageTag);
        DataContext = viewModel;
        var menu = new Forms.ContextMenuStrip();
        var show = new Forms.ToolStripMenuItem(UiText.Get("ShowVoiceledger"));
        show.Click += (_, _) => Dispatcher.InvokeAsync(ShowFromTray);
        trayStop.Click += (_, _) => Dispatcher.InvokeAsync(() => { _ = viewModel.StopAsync(); });
        menu.Items.Add(show);
        menu.Items.Add(trayStop);
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => Dispatcher.InvokeAsync(ShowFromTray);

        viewModel.PropertyChanged += (_, _) => UpdateTray();
        timer.Tick += async (_, _) => await viewModel.RefreshRecordingAsync();
        Loaded += async (_, _) =>
        {
            await viewModel.InitializeAsync(initial: true);
            timer.Start();
        };
        SystemEvents.PowerModeChanged += PowerModeChanged;
    }

    private void FocusRecording(object sender, RoutedEventArgs e) => ShowRecording();

    private void ShowRecording()
    {
        if (WorkspaceHost.Content is SettingsView { IsSaving: true }) return;
        ShowWorkspace(null, RecordNav);
        RecordingScroll.ScrollToTop();
    }
    private async void RefreshDevices(object sender, RoutedEventArgs e) => await viewModel.InitializeAsync(initial: false);
    private async void StartRecording(object sender, RoutedEventArgs e) => await viewModel.StartAsync();
    private async void PauseRecording(object sender, RoutedEventArgs e) => await viewModel.PauseAsync();
    private async void ResumeRecording(object sender, RoutedEventArgs e) => await viewModel.ResumeAsync();
    private async void StopRecording(object sender, RoutedEventArgs e) => await viewModel.StopAsync();
    private void OpenRecordingFolder(object sender, RoutedEventArgs e) => viewModel.OpenFolder();
    private async void PlaySavedAudio(object sender, RoutedEventArgs e) => await viewModel.PlayAsync();
    private void StopPlayback(object sender, RoutedEventArgs e) => viewModel.StopPlayback();
    private void OpenSessions(object sender, RoutedEventArgs e)
    {
        if (WorkspaceHost.Content is ModelsView || WorkspaceHost.Content is SettingsView { IsSaving: true }) return;
        ShowSession();
    }

    private void OpenSavedNote(object sender, RoutedEventArgs e)
    {
        if (viewModel.SavedNoteId is { } sessionId) ShowSession(sessionId);
    }

    private void ShowSession(string? sessionId = null) =>
        ShowWorkspace(new ModelsView(this, () => viewModel.CanSelect, ShowRecording, sessions: true,
            initialSession: sessionId), SessionsNav);

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        if (WorkspaceHost.Content is SettingsView) return;
        ShowWorkspace(new SettingsView(this, viewModel, saved =>
        {
            viewModel.ApplyRecordingDefaults(saved.Recording);
            _ = viewModel.RefreshLiveModelAsync();
        }), SettingsNav);
    }

    private void ShowWorkspace(UserControl? page, Button selected)
    {
        if (WorkspaceHost.Content is IDisposable previous) previous.Dispose();
        WorkspaceHost.Content = page;
        WorkspaceHost.Visibility = page is null ? Visibility.Collapsed : Visibility.Visible;
        RecordingScroll.Visibility = page is null ? Visibility.Visible : Visibility.Collapsed;
        foreach (Button button in new[] { RecordNav, SessionsNav, SettingsNav })
        {
            bool active = button == selected;
            button.Tag = active ? "Selected" : null;
            System.Windows.Automation.AutomationProperties.SetItemStatus(button, active ? UiText.Get("SelectedPage") : "");
        }
    }

    private async void ReconnectEndpoint(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TrackRow row }) await viewModel.ReconnectAsync(row.Id);
    }

    private void PowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) viewModel.Suspend();
    }

    private void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        UpdateTray();
    }

    private void UpdateTray()
    {
        tray.Visible = viewModel.Active || !IsVisible;
        trayStop.Enabled = viewModel.CanStop;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || viewModel.Busy || WorkspaceHost.Content is SettingsView { IsSaving: true })
        {
            e.Cancel = true;
            return;
        }
        if (!viewModel.Active) return;
        e.Cancel = true;
        if (!closePromptPending)
        {
            closePromptPending = true;
            Dispatcher.InvokeAsync(() => { _ = ChooseCloseActionAsync(); });
        }
    }

    private async Task ChooseCloseActionAsync()
    {
        try
        {
            switch (PromptWhileRecording())
            {
                case CloseAction.Background:
                    Hide();
                    UpdateTray();
                    break;
                case CloseAction.StopAndClose:
                    await viewModel.StopAsync();
                    if (!viewModel.Active) Close();
                    break;
            }
        }
        finally
        {
            closePromptPending = false;
        }
    }

    protected override async void OnClosed(EventArgs e)
    {
        timer.Stop();
        if (WorkspaceHost.Content is IDisposable page) page.Dispose();
        SystemEvents.PowerModeChanged -= PowerModeChanged;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        await viewModel.DisposeAsync();
        base.OnClosed(e);
    }

    private CloseAction PromptWhileRecording()
    {
        var dialog = new Window
        {
            Owner = this, Title = UiText.Get("RecordingIsActive"), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.WidthAndHeight, ShowInTaskbar = false
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16) };
        var result = CloseAction.Cancel;
        AddButton(UiText.Get("ContinueInBackground"), CloseAction.Background);
        AddButton(UiText.Get("StopAndClose"), CloseAction.StopAndClose);
        AddButton(UiText.Get("Cancel"), CloseAction.Cancel);
        dialog.Content = actions;
        dialog.ShowDialog();
        return result;

        void AddButton(string label, CloseAction action)
        {
            var button = new Button { Content = label, Margin = new Thickness(4), Padding = new Thickness(10, 5, 10, 5),
                IsCancel = action == CloseAction.Cancel };
            button.Click += (_, _) => { result = action; dialog.Close(); };
            actions.Children.Add(button);
        }
    }

    private enum CloseAction { Cancel, Background, StopAndClose }
}

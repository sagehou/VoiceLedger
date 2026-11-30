using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using VoiceLedger.Core;

namespace VoiceLedger;

internal sealed class ServiceProfileWindow : Window
{
    internal ServiceProfile? Saved { get; private set; }

    internal ServiceProfileWindow(Window owner, ProviderPreset[] options, ServiceProfile? previous)
    {
        Owner = owner;
        Title = previous is null ? UiText.Get("AddExternalService") : UiText.Get("EditExternalService");
        Width = 440;
        MaxHeight = SystemParameters.WorkArea.Height;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        LedgerUi.StyleWindow(this);
        var fields = new StackPanel { Margin = new Thickness(18) };
        Content = new ScrollViewer { Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var name = new TextBox { MaxLength = 64, Text = previous?.Name ?? "" };
        var providers = new ComboBox { ItemsSource = options.Select(provider => provider.Id == "custom" ? provider with { Name = UiText.Get("CustomProvider") } : provider).ToArray(),
            DisplayMemberPath = nameof(ProviderPreset.Name) };
        var address = new TextBox { MaxLength = 2048 };
        var key = new PasswordBox { MaxLength = 4096 };
        var remember = new CheckBox { Content = UiText.Get("SaveApiKeyOnThisDevice"), Margin = new Thickness(0, 8, 0, 0) };
        SettingsView.Field(fields, UiText.Get("ServiceName"), name);
        SettingsView.Field(fields, UiText.Get("Provider"), providers);
        SettingsView.Field(fields, UiText.Get("BaseUrl"), address);
        var keyLabel = SettingsView.Field(fields, UiText.Get("ApiKey"), key);
        fields.Children.Add(remember);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        fields.Children.Add(status);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var save = new Button { Content = UiText.Get("ApplyService"), Padding = new Thickness(8, 5, 8, 5) };
        actions.Children.Add(save);
        actions.Children.Add(new Button
        {
            Content = UiText.Get("Cancel"), IsCancel = true, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(8, 0, 0, 0),
        });
        fields.Children.Add(actions);

        var providerChoices = (ProviderPreset[])providers.ItemsSource;
        providers.SelectedItem = providerChoices.FirstOrDefault(item => item.Id == previous?.Provider) ?? providerChoices[0];
        SetAddress(initial: true);
        remember.IsChecked = previous?.ProtectedKey is not null;

        providers.SelectionChanged += (_, _) => SetAddress(initial: false);
        address.TextChanged += (_, _) =>
        {
            key.Clear();
            remember.IsChecked = SameDestination() && previous?.ProtectedKey is not null;
            Refresh();
        };
        name.TextChanged += (_, _) => Refresh();
        key.PasswordChanged += (_, _) => Refresh();
        remember.Checked += (_, _) => Refresh();
        remember.Unchecked += (_, _) => { key.Clear(); Refresh(); };
        save.Click += (_, _) =>
        {
            if (!save.IsEnabled || providers.SelectedItem is not ProviderPreset provider) return;
            var profile = new ServiceProfile(previous?.Id ?? Guid.NewGuid(), name.Text.Trim(), provider.Id,
                provider.Id == "custom" ? NormalizedAddress() : null, null);
            try
            {
                if (remember.IsChecked == true)
                {
                    string typed = key.Password.Trim();
                    if (typed.Length != 0) profile = profile with { ProtectedKey = ServiceKey.Protect(profile, NormalizedAddress(), typed) };
                    else if (SameDestination()) profile = profile with { ProtectedKey = previous?.ProtectedKey };
                }
                Saved = profile;
                key.Clear();
                DialogResult = true;
            }
            catch (Exception error) when (ServiceKey.Failure(error))
            {
                status.Text = UiText.Get("CouldNotProtectTheApiKey");
            }
        };
        Closed += (_, _) => key.Clear();
        Refresh();

        string NormalizedAddress() => address.Text.Trim().TrimEnd('/');
        bool SameDestination() => providers.SelectedItem is ProviderPreset provider && previous?.Provider == provider.Id
            && (provider.Id != "custom" || previous?.BaseUrl == NormalizedAddress());

        void SetAddress(bool initial)
        {
            if (providers.SelectedItem is not ProviderPreset provider) return;
            address.IsReadOnly = provider.Id != "custom";
            address.Text = provider.Id == "custom" && initial ? previous?.BaseUrl ?? "" : provider.BaseUrl;
            if (!initial) remember.IsChecked = SameDestination() && previous?.ProtectedKey is not null;
            key.Clear();
            Refresh();
        }

        void Refresh()
        {
            bool savedKey = SameDestination() && previous?.ProtectedKey is not null;
            key.IsEnabled = remember.IsChecked == true;
            keyLabel.Content = savedKey ? UiText.Get("ApiKeyLeaveBlankToKeep") : UiText.Get("ApiKey");
            string typed = key.Password.Trim();
            save.IsEnabled = !string.IsNullOrWhiteSpace(name.Text) && !string.IsNullOrWhiteSpace(address.Text)
                && (remember.IsChecked != true || (typed.Length == 0 ? savedKey : ServiceKey.Valid(typed)));
        }
    }
}

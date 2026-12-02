using System.Windows;
using System.Windows.Controls;

namespace VoiceLedger;

internal static class LedgerUi
{
    internal static void StyleWindow(Window window)
    {
        window.Language = System.Windows.Markup.XmlLanguage.GetLanguage(UiText.Culture.IetfLanguageTag);
        window.SetResourceReference(FrameworkElement.StyleProperty, "LedgerWindow");
    }

    internal static Button Primary(Button button)
    {
        button.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        return button;
    }

    internal static TextBlock Heading(string text, bool page = false)
    {
        var heading = new TextBlock { Text = text, Margin = new Thickness(0, 0, 0, page ? 15 : 10) };
        heading.SetResourceReference(FrameworkElement.StyleProperty, page ? "PageTitle" : "SectionTitle");
        return heading;
    }

    internal static TextBlock Caption(string text)
    {
        var caption = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return caption;
    }

    internal static Border Panel(UIElement content)
    {
        var panel = new Border { Child = content, Margin = new Thickness(0, 0, 0, 14) };
        panel.SetResourceReference(FrameworkElement.StyleProperty, "Panel");
        return panel;
    }
}

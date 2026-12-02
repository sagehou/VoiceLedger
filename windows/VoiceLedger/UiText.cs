using System;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Windows.Markup;

namespace VoiceLedger;

internal enum AppLanguage
{
    System,
    SimplifiedChinese,
    English,
    Japanese,
}

internal static class UiText
{
    private const string PreferenceName = "interface-language.v1";
    private static readonly ResourceManager Strings = new("VoiceLedger.Resources.UiStrings", typeof(UiText).Assembly);

    internal static AppLanguage StartupLanguage { get; private set; }
    internal static CultureInfo Culture { get; private set; } = ResolveCulture(AppLanguage.System, CultureInfo.CurrentUICulture);

    internal static void Initialize()
    {
        StartupLanguage = ReadLanguage();
        Culture = ResolveCulture(StartupLanguage, CultureInfo.CurrentUICulture);
    }

    internal static string Get(string key) => Strings.GetString(key, Culture) ?? key;

    internal static string Format(string key, params object[] values) => string.Format(Culture, Get(key), values);

    internal static CultureInfo ResolveCulture(AppLanguage selection, CultureInfo system)
    {
        string name = selection switch
        {
            AppLanguage.SimplifiedChinese => "zh-CN",
            AppLanguage.English => "en",
            AppLanguage.Japanese => "ja-JP",
            _ => "",
        };
        if (name.Length != 0) return CultureInfo.GetCultureInfo(name);
        for (CultureInfo candidate = system; candidate.Name.Length != 0; candidate = candidate.Parent)
        {
            if (candidate.Name is "zh-Hans" or "en" or "ja") return system;
        }
        return CultureInfo.GetCultureInfo("en");
    }

    internal static AppLanguage ReadLanguage()
    {
        try
        {
            return File.ReadAllText(Path.Combine(SpeechWorker.ProfileDirectory, PreferenceName)).Trim() switch
            {
                "zh-Hans" => AppLanguage.SimplifiedChinese,
                "en" => AppLanguage.English,
                "ja" => AppLanguage.Japanese,
                _ => AppLanguage.System,
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return AppLanguage.System;
        }
    }

    internal static void SaveLanguage(AppLanguage language)
    {
        string root = SpeechWorker.ProfileDirectory;
        string tag = language switch
        {
            AppLanguage.SimplifiedChinese => "zh-Hans",
            AppLanguage.English => "en",
            AppLanguage.Japanese => "ja",
            _ => "system",
        };
        Directory.CreateDirectory(root);
        string temporary = Path.Combine(root, $"{PreferenceName}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, tag);
            File.Move(temporary, Path.Combine(root, PreferenceName), overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => UiText.Get(key);
}

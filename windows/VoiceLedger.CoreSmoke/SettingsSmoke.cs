using System.Globalization;
using System.Security.Cryptography;
using VoiceLedger;
using VoiceLedger.Core;

internal static class SettingsSmoke
{
    internal static void Run()
    {
        Expect(UiText.ResolveCulture(AppLanguage.System, CultureInfo.GetCultureInfo("zh-CN")).Name == "zh-CN");
        Expect(UiText.ResolveCulture(AppLanguage.System, CultureInfo.GetCultureInfo("ja-JP")).Name == "ja-JP");
        Expect(UiText.ResolveCulture(AppLanguage.System, CultureInfo.GetCultureInfo("fr-FR")).Name == "en");
        Expect(UiText.ResolveCulture(AppLanguage.English, CultureInfo.GetCultureInfo("ja-JP")).Name == "en");
        string directory = Path.Combine(Path.GetTempPath(), $"voiceledger-settings-{Guid.NewGuid():N}");
        var initial = PreferencesStore.Read(directory).Preferences;
        var profile = new ServiceProfile(Guid.NewGuid(), "Fixture service", "custom", "https://fixture.example/v1", null);
        string address = profile.BaseUrl!;
        string synthetic = "fixture-" + new string('x', 4088);
        profile = profile with { ProtectedKey = ServiceKey.Protect(profile, address, synthetic) };
        try
        {
            var defaults = new RecordingDefaults("both", "synthetic microphone", "synthetic render", true, "ja", true);
            PreferencesStore.Save(initial with
            {
                Recording = defaults,
                Services = [profile],
                Transcription = new ModelDefault(profile.Id, "fixture-audio"),
                Summary = new ModelDefault(profile.Id, "fixture-text"),
            }, directory);
            var loaded = PreferencesStore.Read(directory).Preferences;
            var restored = loaded.Services.Single();
            Expect(loaded.Recording == defaults);
            Expect(loaded.Transcription == new ModelDefault(profile.Id, "fixture-audio"));
            Expect(loaded.Summary == new ModelDefault(profile.Id, "fixture-text"));
            Expect(ServiceKey.Open(restored, address) == synthetic);
            bool rejected = false;
            try { _ = ServiceKey.Open(restored, "https://other.example/v1"); }
            catch (CryptographicException) { rejected = true; }
            Expect(rejected);
            Expect(!File.ReadAllText(Path.Combine(directory, "preferences.v1.json")).Contains(synthetic, StringComparison.Ordinal));
            PreferencesStore.Save(loaded with { Services = [restored with { ProtectedKey = null }] }, directory);
            Expect(PreferencesStore.Read(directory).Preferences.Services.Single().ProtectedKey is null);
            Console.WriteLine("Windows settings and endpoint-bound API key round-trip passed.");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static void Expect(bool condition)
    {
        if (!condition) throw new InvalidDataException("Windows settings verification failed.");
    }
}

using System;
using System.ComponentModel;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VoiceLedger.Core;

internal sealed record RecordingDefaults(
    string SourceMode = "mic", string? MicrophoneId = null, string? SystemId = null,
    bool LiveTranscription = false, string Language = "auto", bool LiveTranslation = false, string? LiveModelId = null);

internal sealed record ServiceProfile(Guid Id, string Name, string Provider, string? BaseUrl, string? ProtectedKey);

internal sealed record ModelDefault(Guid ServiceId, string ModelId);

internal sealed record ProviderPreset(string Id, string Name, string BaseUrl, string ModelId);

internal sealed record AppPreferences(
    long Revision, RecordingDefaults Recording, ServiceProfile[] Services, ModelDefault? Transcription, ModelDefault? Summary)
{
    internal static AppPreferences Empty { get; } = new(0, new(), [], null, null);
}

internal sealed record PreferencesSnapshot(
    AppPreferences Preferences, ProviderPreset[] ExternalTranscriptionProviders, ProviderPreset[] SummaryProviders, int ServiceLimit);

internal static class PreferencesStore
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    internal static PreferencesSnapshot Read(string? directory = null) => Request(new { op = "preferences" }, directory);

    internal static AppPreferences ReadOrDefault()
    {
        try { return Read().Preferences; }
        catch (Exception failure) when (failure is InvalidOperationException or JsonException
            or TypeInitializationException or EntryPointNotFoundException or DllNotFoundException)
        {
            return AppPreferences.Empty;
        }
    }

    internal static AppPreferences Save(AppPreferences preferences, string? directory = null) =>
        Request(new { op = "save_preferences", preferences = JsonSerializer.SerializeToElement(preferences, Json) }, directory)
            .Preferences;

    internal static ProviderPreset[] ReadPresets(JsonElement presets) =>
        presets.Deserialize<ProviderPreset[]>(Json) ?? throw new JsonException("External service presets are unavailable.");

    private static PreferencesSnapshot Request(object action, string? directory) =>
        JsonSerializer.Deserialize<PreferencesSnapshot>(NativeCore.SpeechRequest(SpeechWorker.Request(action, directory)), Json)
            ?? throw new JsonException("Settings are unavailable.");
}

internal static class ServiceKey
{
    internal static bool Valid(string text) => text.Length is > 0 and <= 4096
        && text.All(letter => letter is >= '!' and <= '~');

    internal static string Protect(ServiceProfile profile, string address, string key)
    {
        if (!Valid(key)) throw new ArgumentException("Invalid API key.");
        byte[] binding = Binding(profile, address);
        byte[] input = new byte[binding.Length + key.Length];
        binding.CopyTo(input, 0);
        Encoding.ASCII.GetBytes(key.AsSpan(), input.AsSpan(binding.Length));
        try
        {
            byte[] cipher = VaultKeyProtection.Wrap(input);
            try { return Convert.ToBase64String(cipher); }
            finally { CryptographicOperations.ZeroMemory(cipher); }
        }
        finally { CryptographicOperations.ZeroMemory(input); }
    }

    internal static string? Open(ServiceProfile profile, string address)
    {
        if (profile.ProtectedKey is null) return null;
        byte[] binding = Binding(profile, address);
        byte[] cipher = Convert.FromBase64String(profile.ProtectedKey);
        try
        {
            byte[] plain = VaultKeyProtection.Unwrap(cipher);
            try
            {
                if (plain.Length <= binding.Length || !CryptographicOperations.FixedTimeEquals(plain.AsSpan(0, binding.Length), binding))
                    throw new CryptographicException("API key belongs to a different service.");
                for (int index = binding.Length; index < plain.Length; index++)
                    if (plain[index] is < 33 or > 126) throw new CryptographicException("Invalid API key.");
                return Encoding.ASCII.GetString(plain.AsSpan(binding.Length));
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        finally { CryptographicOperations.ZeroMemory(cipher); }
    }

    internal static bool Failure(Exception error) => error is Win32Exception or CryptographicException
        or FormatException or ArgumentException or InvalidOperationException;

    private static byte[] Binding(ServiceProfile profile, string address) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"VoiceLedger/service-key/v1\n{profile.Id:D}\n{profile.Provider}\n{address}"));
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using VoiceLedger.Core;

namespace VoiceLedger;

internal sealed record LiveLine(string Caption, string Text, string? Translation, bool IsPartial);

internal sealed record LiveModelChoice(string Id, string Name);

internal static class LiveTranscript
{
    internal const string WhisperModelId = "whisper-tiny-multilingual-q5-1";
    internal const string SenseVoiceModelId = "sensevoice-small-int8";

    internal static IReadOnlyList<LiveModelChoice> Models { get; } =
    [
        new(WhisperModelId, "Whisper Tiny multilingual"),
        new(SenseVoiceModelId, "SenseVoice Small (ONNX INT8)"),
    ];

    internal static LiveModelChoice SelectModel(string? id) => Models.FirstOrDefault(model => model.Id == id) ?? Models[0];

    internal static string ModelStatus(string modelId)
    {
        string request = SpeechWorker.Request(new { op = "live_model", model_id = modelId });
        using var report = JsonDocument.Parse(NativeCore.SpeechRequest(request));
        return Text(report.RootElement, "status");
    }

    internal static (LiveLine[] Lines, bool TranslationPending, string? Stage, string? Reason) Read(
        string request, string progress, IReadOnlyDictionary<Guid, string> sources)
    {
        using var snapshot = JsonDocument.Parse(NativeCore.SpeechRequest(request));
        JsonElement report = snapshot.RootElement;
        var lines = report.GetProperty("lines").EnumerateArray().Reverse().Select(line =>
        {
            string track = line.GetProperty("source").GetString() == "mic" ? UiText.Get("Microphone") : UiText.Get("SystemLoopback");
            var translation = line.GetProperty("translation");
            string? translated = translation.ValueKind == JsonValueKind.Object
                ? UiText.Format(translation.GetProperty("stale").GetBoolean() ? "StaleLiveTranslation" : "LiveTranslation",
                    Text(translation, "text"))
                : null;
            return new LiveLine($"{track} · {SpeechWorker.LanguageName(Text(line, "language"))}",
                Text(line, "text"), translated, false);
        }).ToList();
        string? stage = null;
        if (progress.Length != 0)
        {
            using var current = JsonDocument.Parse(progress);
            stage = Text(current.RootElement, "stage");
            foreach (var partial in current.RootElement.GetProperty("partials").EnumerateArray())
            {
                if (partial.GetProperty("track_id").TryGetGuid(out Guid id) && sources.TryGetValue(id, out string? track))
                    lines.Insert(0, new LiveLine(UiText.Format("PartialCaption", track, SpeechWorker.LanguageName(Text(partial, "language"))),
                        Text(partial, "text"), null, true));
            }
        }
        var job = report.GetProperty("job");
        string? reason = job.ValueKind == JsonValueKind.Object ? job.GetProperty("reason").GetString() : null;
        return (lines.ToArray(), report.GetProperty("translation_pending").GetBoolean(), stage, reason);
    }

    private static string Text(JsonElement value, string field) => value.GetProperty(field).GetString() ?? "";
}

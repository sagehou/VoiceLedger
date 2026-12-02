using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using VoiceLedger;
using VoiceLedger.Core;

internal static class LiveSpeechSmoke
{
    internal static async Task RunAsync(string executable, string profile, string sample,
        string expectedLanguage = "en", string? comparison = null)
    {
        const string model = LiveTranscript.SenseVoiceModelId;
        if (!DeviceProfiler.Capture(profile)) throw new InvalidOperationException("Device profile unavailable.");
        string recordings = Path.Combine(profile, "Recordings");
        using var store = new AudioStore(recordings);
        Guid session = Guid.NewGuid();
        Guid track = Guid.NewGuid();
        store.Write(new
        {
            op = "create_session", id = session, createdAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), clock = "synthetic", clockOrigin = 0,
            tracks = new[] { new { id = track, source = "mic", endpointId = "synthetic" } },
        });
        store.Write(new
        {
            op = "begin_stream", trackId = track, epoch = 0, startNs = 0, rate = 48000,
            channels = 1, sampleFormat = "pcm_f32le", nativeFormat = "synthetic",
        });
        State(2, 0);

        string Request(object action) => JsonSerializer.Serialize(new
        {
            recordings, profiles = profile,
            adapters = Path.Combine(Path.GetDirectoryName(executable)!, "speech"), action,
        });
        string snapshot = Request(new { op = "live_transcript", session_id = session });
        var tracks = new Dictionary<Guid, string> { [track] = "Microphone" };
        var clock = Stopwatch.StartNew();
        var waiting = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var final = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        string expectedCaption = $"{UiText.Get("Microphone")} · {SpeechWorker.LanguageName(expectedLanguage)}";
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task<int> worker = SpeechWorker.RunAsync(
            Request(new { op = "transcribe_live", session_id = session, model_id = model, language = "auto", translate = false, approved = true }),
            progress =>
            {
                var report = LiveTranscript.Read(snapshot, progress, tracks);
                if (report.Stage == "waiting_for_audio") waiting.TrySetResult(clock.ElapsedMilliseconds);
                if (report.Lines.Any(line => !line.IsPartial && line.Caption == expectedCaption && line.Text.Length > 0))
                    final.TrySetResult(clock.ElapsedMilliseconds);
                return Task.CompletedTask;
            }, cancellation.Token, executable);
        try
        {
            await WaitAsync(waiting.Task, worker, cancellation.Token, "Waiting for saved audio");
            cancellation.CancelAfter(TimeSpan.FromSeconds(120));
            byte[] bytes = File.ReadAllBytes(sample);
            var samples = new float[bytes.Length / sizeof(float)];
            Buffer.BlockCopy(bytes, 0, samples, 0, bytes.Length);
            long end = 0;
            long feedStarted = clock.ElapsedMilliseconds;
            for (int offset = 0; offset < samples.Length; )
            {
                int count = Math.Min(samples.Length - offset, 2 * 48_000);
                long start = end;
                end += count * 1_000_000_000L / 48_000;
                if (comparison is not null)
                {
                    long delay = feedStarted + end / 1_000_000 - clock.ElapsedMilliseconds;
                    if (delay > 0) await Task.Delay(TimeSpan.FromMilliseconds(delay), cancellation.Token);
                }
                Guid chunk = Guid.NewGuid();
                store.Write(new { op = "begin_chunk", id = chunk, trackId = track, epoch = 0, startNs = start, endNs = end });
                store.Write(new
                {
                    op = "seal_chunk", id = chunk, endNs = end,
                    packets = new[] { new { startNs = start, endNs = end, frames = count,
                        devicePositionFrames = offset, qpc100ns = 0, flags = 0, estimatedTimestamp = false } },
                }, samples[offset..(offset + count)]);
                offset += count;
            }
            await WaitAsync(final.Task, worker, cancellation.Token, $"{model} final in {expectedLanguage} while the manifest is recording");
            State(5, end);
            cancellation.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                int code = await worker.WaitAsync(cancellation.Token);
                if (code != 0)
                    throw new InvalidOperationException($"The Windows speech worker exited with code {code} at Stop.");
            }
            catch (OperationCanceledException error)
            {
                throw new TimeoutException("The Windows speech worker did not drain at Stop.", error);
            }
            if (comparison is not null)
            {
                using var transcript = JsonDocument.Parse(NativeCore.SpeechRequest(Request(new { op = "transcript_page", session_id = session })));
                var evidence = new
                {
                    model, language = expectedLanguage,
                    fixture_sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
                    audio_ms = end / 1_000_000,
                    worker_ready_ms = await waiting.Task,
                    first_final_after_audio_start_ms = await final.Task - feedStarted,
                    lines = transcript.RootElement.GetProperty("lines").EnumerateArray().Select(line => new
                    {
                        language = line.GetProperty("language").GetString(),
                        text = line.GetProperty("text").GetString(),
                    }).ToArray(),
                };
                File.WriteAllText(comparison, JsonSerializer.Serialize(evidence));
                Console.WriteLine($"{model} reported a {expectedLanguage} final {evidence.first_final_after_audio_start_ms} ms after paced PCM started.");
                return;
            }
            NativeCore.SpeechRequest(Request(new { op = "rename_session", session_id = session, text = "Studio review" }));
            NativeCore.SpeechRequest(Request(new
            {
                op = "save_summary", session_id = session, expected_revision_id = (string?)null,
                text = "Review the recorded sample and keep the original audio with the notes.",
            }));
            Console.WriteLine("Packaged Windows speech worker reported readiness and returned an English final during synthetic capture.");
        }
        finally
        {
            await cancellation.CancelAsync();
            await worker;
        }

        void State(int state, long elapsedNs) =>
            store.Write(new { op = "session_state", id = session, state, elapsedNs, snapshot = new { } });
    }

    private static async Task WaitAsync(Task milestone, Task<int> worker, CancellationToken cancellation, string context)
    {
        try
        {
            if (await Task.WhenAny(milestone, worker).WaitAsync(cancellation) == worker && !milestone.IsCompletedSuccessfully)
                throw new InvalidOperationException($"{context} was missing. Worker exited with code {await worker}.");
        }
        catch (OperationCanceledException error)
        {
            throw new TimeoutException($"{context} timed out.", error);
        }
    }
}

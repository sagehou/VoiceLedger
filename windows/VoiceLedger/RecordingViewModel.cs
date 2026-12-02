using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using VoiceLedger.Capture;
using VoiceLedger.Core;

namespace VoiceLedger;

internal sealed record RecordingSource(SourceMode Mode, string Name);

internal sealed record TrackRow(Guid Id, string Source, string Endpoint, string Status, string Saved, bool CanReconnect);

internal sealed class RecordingViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private static readonly string RecordingRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VoiceLedger", "Recordings");
    private RecordingSession? session;
    private AudioStore? store;
    private WasapiOut? playback;
    private HistoryTrack? historySelection;
    private string seekTime = "0";
    private string? recoveryStatus;
    private SourceMode mode;
    private CaptureEndpoint? mic;
    private CaptureEndpoint? system;
    private bool busy;
    private bool refreshing;
    private TrackRow[] rows = Array.Empty<TrackRow>();
    private string? error;
    private CancellationTokenSource? liveWorker;
    private RecordingDefaults defaults = new();
    private bool defaultsPending;
    private bool liveEnabled;
    private LiveModelChoice liveModel = LiveTranscript.Models[0];
    private string? liveSetup;

    public string[] SpeechLanguages { get; } = SpeechWorker.Languages;
    public int SpeechLanguage { get; set; }
    public IReadOnlyList<LiveModelChoice> LiveModels => LiveTranscript.Models;
    public LiveModelChoice LiveModel
    {
        get => liveModel;
        set
        {
            if (value is null || value == liveModel) return;
            liveModel = value;
            liveSetup = null;
            Update();
            if (LiveEnabled) _ = RefreshLiveModelAsync();
        }
    }
    public bool TranslateLive { get; set; }
    public bool LiveEnabled
    {
        get => liveEnabled;
        set
        {
            if (liveEnabled == value) return;
            liveEnabled = value;
            if (value) _ = RefreshLiveModelAsync();
            Update();
        }
    }
    public bool CanConfigureSpeech => CanSelect && LiveEnabled;
    public bool ShowLiveTranscript => liveWorker is not null || liveStatus is not null || LiveLines.Length > 0;
    public string? LiveSetupStatus => LiveEnabled ? liveSetup : null;
    private string? liveStatus;
    public string? LiveStatus => liveStatus;
    public string? LiveTranslationStatus { get; private set; }
    public LiveLine[] LiveLines { get; private set; } = Array.Empty<LiveLine>();

    public event PropertyChangedEventHandler? PropertyChanged;
    internal static IReadOnlyList<RecordingSource> SourceChoices =>
    [
        new(SourceMode.Mic, UiText.Get("Microphone")),
        new(SourceMode.System, UiText.Get("SystemAudio")),
        new(SourceMode.Both, UiText.Get("MicrophoneAndSystemAudio")),
    ];
    public IReadOnlyList<RecordingSource> Modes { get; } = SourceChoices;
    public IReadOnlyList<CaptureEndpoint> Microphones { get; private set; } = Array.Empty<CaptureEndpoint>();
    public IReadOnlyList<CaptureEndpoint> RenderEndpoints { get; private set; } = Array.Empty<CaptureEndpoint>();
    public IReadOnlyList<TrackRow> Tracks => rows;
    public IReadOnlyList<HistoryTrack> History { get; private set; } = Array.Empty<HistoryTrack>();

    public HistoryTrack? HistorySelection
    {
        get => historySelection;
        set
        {
            if (historySelection == value) return;
            historySelection = value;
            SeekTime = ((value?.FirstNs ?? 0) / 1_000_000_000m).ToString(CultureInfo.CurrentCulture);
        }
    }

    public string SeekTime
    {
        get => seekTime;
        set { seekTime = value; Update(); }
    }

    public SourceMode Mode
    {
        get => mode;
        set { mode = value; Update(); }
    }

    public CaptureEndpoint? Microphone
    {
        get => mic;
        set { mic = value; Update(); }
    }

    public CaptureEndpoint? SystemEndpoint
    {
        get => system;
        set { system = value; Update(); }
    }

    public bool Active => session?.Active == true;
    public bool Busy => busy;
    public bool CanSelect => !busy && !Active;
    public bool CanSelectMic => CanSelect && mode != SourceMode.System;
    public bool CanSelectSystem => CanSelect && mode != SourceMode.Mic;
    public bool CanStart => CanSelect && store is not null && playback is null && !EndpointUnavailable;
    private bool EndpointUnavailable => (ShowMicrophone && mic?.IsAvailable != true)
        || (ShowSystemEndpoint && system?.IsAvailable != true);
    public bool ShowStartRecording => !Active;
    public bool ShowPauseRecording => session?.State == SessionState.Recording;
    public bool ShowResumeRecording => Active && session!.Tracks.Any(track => track.Core.State == TrackState.Paused);
    public bool ShowMicrophone => mode != SourceMode.System;
    public bool ShowSystemEndpoint => mode != SourceMode.Mic;
    public bool IsRecording => session?.State == SessionState.Recording;
    public bool IsPaused => session?.State == SessionState.Paused;
    public string CaptureState => session?.State switch
    {
        SessionState.Recording => UiText.Get("Recording"),
        SessionState.Paused => UiText.Get("Paused"),
        SessionState.Stopping => UiText.Get("SavingAudio"),
        SessionState.Preparing => UiText.Get("Preparing"),
        SessionState.Completed => UiText.Get("Saved"),
        SessionState.Interrupted => UiText.Get("Interrupted"),
        _ when busy => UiText.Get("Preparing"),
        _ when EndpointUnavailable => UiText.Get("CheckAudioSource"),
        _ => UiText.Get("Ready"),
    };
    public string? CaptureMessage
    {
        get
        {
            string message = Status;
            if (message == UiText.Get("Ready") && EndpointUnavailable)
            {
                return UiText.Get("SelectAnAvailableAudioDeviceBelow");
            }
            return message == CaptureState || message == (session is { } current ? StateLabel(current.State.ToString()) : null) ? null : message;
        }
    }
    public bool CanPause => !busy && session?.State == SessionState.Recording;
    public bool CanResume => !busy && Active && session!.Tracks.Any(track => track.Core.State == TrackState.Paused);
    public bool CanStop => !busy && Active;
    internal string? SavedNoteId => session is { JournalError: false, State: SessionState.Completed or SessionState.Interrupted }
        ? session.Id.ToString() : null;
    public bool CanOpenSavedNote => CanSelect && SavedNoteId is not null;
    public bool HasOutput => session is not null || historySelection is not null;
    public bool CanChooseHistory => CanSelect && playback is null;
    public bool CanPlay => CanChooseHistory && historySelection?.CommittedChunks > 0;
    public bool CanStopPlayback => !busy && playback is not null;
    public string Duration
    {
        get
        {
            var elapsed = TimeSpan.FromTicks((session?.ElapsedNs ?? 0) / 100);
            return $"{(long)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
        }
    }

    public string Status
    {
        get
        {
            if (error is not null) return error;
            if (busy) return UiText.Get("UpdatingRecording");
            if (playback is not null) return UiText.Get("PlayingSavedAudioStatus");
            if (!Active && (mode != SourceMode.System && defaults.MicrophoneId is not null && mic?.IsAvailable != true
                || mode != SourceMode.Mic && defaults.SystemId is not null && system?.IsAvailable != true))
                return UiText.Get("RecordingDeviceUnavailable");
            if (session is null) return recoveryStatus ?? UiText.Get("Ready");
            if (session.JournalError) return UiText.Get("RecordingMetadataCouldNotBeSaved");
            if (session.State == SessionState.Paused && session.Tracks.All(track => track.Core.State != TrackState.Paused))
                return UiText.Get("RecordingPausedReconnectASelectedEndpoint");
            if (session.State is SessionState.Completed or SessionState.Interrupted)
            {
                int saved = session.Tracks.Sum(track => track.Files.SealedSegments);
                bool hasLoss = session.Tracks.Any(track => track.HadLoss || track.Files.LossIntervals > 0);
                string result = saved == 0 ? UiText.Get("NoAudioSegmentsWereSaved") : UiText.Format("SavedSegmentCount", saved);
                return UiText.Format(hasLoss ? "CaptureEndedWithGaps" : "CaptureEnded", result);
            }
            return StateLabel(session.State.ToString());
        }
    }

    internal async Task InitializeAsync(bool initial)
    {
        if (initial)
        {
            var preferences = await Task.Run(PreferencesStore.ReadOrDefault);
            ApplyRecordingDefaults(preferences.Recording);
        }
        if (store is null)
        {
            await ExecuteAsync(async () =>
            {
                try { store = await Task.Run(() => new AudioStore(RecordingRoot)); }
                catch (CoreException failure) when (failure.Code == AudioStore.Locked)
                {
                    error = UiText.Get("RecordingLibraryAlreadyOpen");
                    return;
                }
                RecoveryReport report = store.Recovery();
                if (report.InterruptedSessions > 0 || report.RestoredChunks > 0 || report.MissingChunks > 0
                    || report.CorruptChunks > 0 || report.UncommittedChunks > 0 || report.QuarantinedFiles > 0)
                {
                    int gaps = report.MissingChunks + report.CorruptChunks + report.UncommittedChunks;
                    recoveryStatus = UiText.Format("CaptureRecoveryReport", report.ElapsedMs, report.InterruptedSessions,
                        report.RestoredChunks, gaps, report.KnownTailLossNs / 1_000_000d, report.QuarantinedFiles);
                }
                await RefreshHistoryAsync();
            }, UiText.Get("RecordingRecoveryFailed"));
            if (store is null) return;
        }
        await RefreshDevicesAsync(initial);
    }

    internal void ApplyRecordingDefaults(RecordingDefaults saved)
    {
        defaults = saved;
        defaultsPending = !CanSelect;
        if (defaultsPending) return;
        mode = Enum.Parse<SourceMode>(saved.SourceMode, ignoreCase: true);
        mic = Selection(Microphones, saved.MicrophoneId);
        system = Selection(RenderEndpoints, saved.SystemId);
        SpeechLanguage = SpeechWorker.LanguageIndex(saved.Language);
        LiveModel = LiveTranscript.SelectModel(saved.LiveModelId);
        TranslateLive = saved.LiveTranslation;
        LiveEnabled = saved.LiveTranscription;
        Update();
    }

    internal Task RefreshDevicesAsync(bool initial = false) => ExecuteAsync(async () =>
    {
        if (Active) return;
        string? previousMic = initial ? defaults.MicrophoneId : mic?.Id ?? defaults.MicrophoneId;
        string? previousSystem = initial ? defaults.SystemId : system?.Id ?? defaults.SystemId;
        var (endpoints, diagnostic) = await Task.Run(EndpointCatalog.Read);
        Microphones = endpoints.Where(item => item.Source == CaptureSource.Mic).ToArray();
        RenderEndpoints = endpoints.Where(item => item.Source == CaptureSource.System).ToArray();
        mic = Selection(Microphones, previousMic);
        system = Selection(RenderEndpoints, previousSystem);
        error = diagnostic ?? (endpoints.Any(item => item.IsAvailable) ? null : UiText.Get("NoActiveAudioEndpointsFound"));
    }, UiText.Get("AudioEndpointsCouldNotBeListed"));

    internal Task StartAsync() => ExecuteAsync(async () =>
    {
        if (Active || playback is not null) return;
        AudioStore library = store ?? throw new InvalidOperationException("Recording storage is unavailable.");
        var endpoints = new List<CaptureEndpoint>();
        if (mode != SourceMode.System && mic is { } microphone) endpoints.Add(microphone);
        if (mode != SourceMode.Mic && system is { } renderEndpoint) endpoints.Add(renderEndpoint);
        int requested = mode == SourceMode.Both ? 2 : 1;
        if (endpoints.Count != requested) throw new InvalidOperationException("Select the requested endpoints.");
        if (session is not null)
        {
            await session.DisposeAsync();
            Volatile.Write(ref session, null);
        }
        liveWorker?.Cancel();
        liveWorker = null;
        LiveLines = Array.Empty<LiveLine>();
        liveStatus = null;
        LiveTranslationStatus = null;
        RecordingSession recording;
        try { recording = await RecordingSession.StartAsync(library, endpoints); }
        catch (StorageReserveException)
        {
            error = UiText.Get("Free64MibOnTheRecording");
            return;
        }
        Volatile.Write(ref session, recording);
        if (recording.Active && LiveEnabled)
            _ = WatchSpeechAsync(recording, LiveModel, SpeechWorker.LanguageCode(SpeechLanguage), TranslateLive);
        else if (!recording.Active)
            await RefreshHistoryAsync();
    }, UiText.Get("RecordingCouldNotStartCheckThe"));

    internal Task PauseAsync() => ExecuteAsync(() => session?.PauseAsync() ?? Task.CompletedTask, UiText.Get("RecordingCouldNotBePaused"));
    internal Task ResumeAsync() => ExecuteAsync(() => session?.ResumeAsync() ?? Task.CompletedTask, UiText.Get("RecordingCouldNotResume"));
    internal Task ReconnectAsync(Guid id) => ExecuteAsync(() => session?.ReconnectAsync(id) ?? Task.CompletedTask,
        UiText.Get("TheSelectedEndpointCouldNotReconnect"));
    internal Task StopAsync() => ExecuteAsync(async () =>
    {
        if (session is not null) await session.StopAsync();
        if (!Active) liveWorker?.CancelAfter(TimeSpan.FromSeconds(45));
        await RefreshHistoryAsync();
    }, UiText.Get("RecordingCouldNotFinishCleanly"));

    internal Task PlayAsync() => ExecuteAsync(async () =>
    {
        if (Active || playback is not null || store is not { } library || historySelection is not { } selected) return;
        if (!decimal.TryParse(SeekTime, NumberStyles.Number, CultureInfo.CurrentCulture, out decimal seconds)
            || seconds < 0 || seconds > long.MaxValue / 1_000_000_000m)
        {
            error = UiText.Get("EnterAValidSessionTimeIn");
            return;
        }
        long atNs = (long)(seconds * 1_000_000_000m);
        PlaybackChunk first;
        try { first = await Task.Run(() => library.Seek(selected.Id, atNs)); }
        catch (CoreException failure) when (failure.Code == AudioStore.Unavailable)
        {
            await RefreshHistoryAsync();
            error = UiText.Get("SavedAudioIsUnavailableAtThat");
            return;
        }

        var output = new WasapiOut();
        playback = output;
        try
        {
            output.Init(new CommittedPlayback(at => library.Seek(selected.Id, at), first));
            output.PlaybackStopped += PlaybackStopped;
            output.Play();
        }
        catch
        {
            StopPlayback();
            throw;
        }
    }, UiText.Get("SavedAudioCouldNotBePlayed"));

    internal void StopPlayback()
    {
        if (playback is not { } output) return;
        playback = null;
        output.PlaybackStopped -= PlaybackStopped;
        output.Dispose();
        Update();
    }

    private void PlaybackStopped(object? sender, StoppedEventArgs result)
    {
        if (!ReferenceEquals(sender, playback)) return;
        error = result.Exception is null ? UiText.Get("PlaybackEnded") : UiText.Get("SavedAudioPlaybackStopped");
        StopPlayback();
    }

    internal async Task RefreshRecordingAsync()
    {
        if (busy || refreshing || session?.Active != true) return;
        refreshing = true;
        try
        {
            await session.RefreshAsync();
            if (!session.Active)
            {
                liveWorker?.CancelAfter(TimeSpan.FromSeconds(45));
                await RefreshHistoryAsync();
            }
        }
        catch (Exception) { error = UiText.Get("RecordingStateCouldNotBeRefreshed"); }
        finally
        {
            refreshing = false;
            Update();
        }
    }

    internal async Task RefreshLiveModelAsync()
    {
        if (!LiveEnabled) return;
        LiveModelChoice model = LiveModel;
        string setup;
        try
        {
            string status = await Task.Run(() => LiveTranscript.ModelStatus(model.Id));
            setup = status switch
            {
                "installed" => UiText.Get("LiveTranscriptionReadyForTheNext"),
                "not_installed" => UiText.Format("InstallLiveModel", model.Name),
                _ => UiText.Get("LocalRuntimeUnavailable"),
            };
        }
        catch (Exception error) when (error is InvalidOperationException or JsonException or TypeInitializationException
            or EntryPointNotFoundException)
        {
            setup = UiText.Get("CouldNotCheckTheTranscriptionModel");
        }
        if (!LiveEnabled || model != LiveModel) return;
        liveSetup = setup;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LiveSetupStatus)));
    }

    private async Task WatchSpeechAsync(RecordingSession recording, LiveModelChoice model, string language, bool translate)
    {
        using var worker = new CancellationTokenSource();
        liveWorker = worker;
        liveStatus = UiText.Get("StartingLiveTranscription");
        Update();
        string snapshot = SpeechWorker.Request(new { op = "live_transcript", session_id = recording.Id });
        var sources = recording.Tracks.ToDictionary(track => track.Files.Id, track =>
            track.Files.Endpoint.Source == CaptureSource.Mic ? UiText.Get("Microphone") : UiText.Get("SystemLoopback"));
        string? jobReason = null;
        async Task RefreshAsync(string partial)
        {
            if (liveWorker != worker) return;
            try
            {
                var (lines, pending, stage, reason) = await Task.Run(() => LiveTranscript.Read(snapshot, partial, sources));
                if (liveWorker != worker) return;
                jobReason = reason;
                string? message = stage switch
                {
                    "loading" => UiText.Format("LoadingLiveModel", model.Name),
                    "waiting_for_audio" => UiText.Get("WaitingForTheFirstSavedAudio"),
                    "listening" when lines.Length == 0 => UiText.Get("ListeningForSpeech"),
                    "listening" => UiText.Get("LiveTranscriptionActive"),
                    _ => liveStatus,
                };
                if (message != liveStatus)
                {
                    liveStatus = message;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LiveStatus)));
                }
                if (!LiveLines.SequenceEqual(lines))
                {
                    LiveLines = lines;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LiveLines)));
                }
                string? status = translate && pending ? UiText.Get("SimplifiedChineseTranslationsPending") : null;
                if (LiveTranslationStatus != status)
                {
                    LiveTranslationStatus = status;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LiveTranslationStatus)));
                }
            }
            catch (Exception error) when (error is InvalidOperationException or JsonException or TypeInitializationException
                or EntryPointNotFoundException) { }
        }

        int result = -31;
        try
        {
            bool profiled = await Task.Run(() => DeviceProfiler.Capture(SpeechWorker.ProfileDirectory));
            if (liveWorker != worker) return;
            result = profiled
                ? await SpeechWorker.RunAsync(SpeechWorker.Request(new
                    { op = "transcribe_live", session_id = recording.Id, model_id = model.Id, language, translate, approved = true }),
                    RefreshAsync, worker.Token)
                : -34;
            await RefreshAsync("");
        }
        finally
        {
            if (liveWorker == worker)
            {
                liveWorker = null;
                liveStatus = result switch
                {
                    0 when LiveLines.Length == 0 => UiText.Get("RecordingEndedWithoutRecognizedSpeech"),
                    0 => UiText.Get("TranscriptionComplete"),
                    -30 => UiText.Get("CouldNotReadOrSaveThe"),
                    -32 => UiText.Get("NoCommittedAudioForTranscription"),
                    -33 => UiText.Format("InstallLiveModel", model.Name),
                    -36 => UiText.Get("ModelChecksumFailed"),
                    -37 => UiText.Get("AnotherLocalSpeechTaskIsRunning"),
                    -38 => jobReason switch
                    {
                        "memory_pressure" => UiText.Get("TranscriptionPausedDueToLowMemory"),
                        "thermal_pressure" => UiText.Get("TranscriptionPausedDueToHighTemperature"),
                        "battery_pressure" => UiText.Get("TranscriptionPausedDueToLowBattery"),
                        "storage_pressure" => UiText.Get("TranscriptionPausedDueToLowStorage"),
                        _ => UiText.Get("TranscriptionDeferredResumeInSessions"),
                    },
                    -34 => UiText.Format("DeviceCannotLoadLiveModel", model.Name),
                    -4 => UiText.Get("TranscriptionPausedResumeInSessions"),
                    _ => UiText.Get("LocalSpeechWorkerUnavailableRetryIn"),
                };
                Update();
            }
        }
    }

    internal void Suspend() => Volatile.Read(ref session)?.Suspend();

    internal void OpenFolder()
    {
        string? path = session?.OutputDirectory;
        if (!Active && historySelection is { } selected && store is { } library)
            path = library.SessionDirectory(selected.SessionId);
        if (path is null) return;
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception)
        {
            error = UiText.Get("OpenRecordingFolderFailed");
            Update();
        }
    }

    private async Task RefreshHistoryAsync()
    {
        if (store is not { } library) return;
        Guid? selectedId = historySelection?.Id;
        HistoryTrack[] rows = await Task.Run(library.History);
        History = rows;
        HistorySelection = rows.FirstOrDefault(track => track.Id == selectedId) ?? rows.FirstOrDefault();
    }

    private async Task ExecuteAsync(Func<Task> operation, string failure)
    {
        if (busy) return;
        busy = true;
        error = null;
        Update();
        try { await operation(); }
        catch (Exception) { error = failure; }
        finally
        {
            busy = false;
            Update();
        }
    }

    private void Update()
    {
        if (defaultsPending && CanSelect)
        {
            ApplyRecordingDefaults(defaults);
            return;
        }
        TrackRow[] updated = session?.Tracks.Select(track => new TrackRow(track.Files.Id,
            track.Files.Endpoint.Source == CaptureSource.Mic ? UiText.Get("Microphone") : UiText.Get("SystemLoopback"),
            track.Files.Endpoint.Name,
            track.LastEnd is CaptureEnd reason && reason is not (CaptureEnd.Stop or CaptureEnd.Pause)
                ? $"{UiText.Get("Gap")} · {FailureLabel(reason)}"
                : track.Run?.QueuedPackets >= CaptureRun.QueuePackets * 3 / 4 ? UiText.Get("WriterLag") : StateLabel(track.Core.State.ToString()),
            UiText.Format("TrackCaptureStats", track.Files.SealedSegments, track.Core.Epoch,
                track.Run?.QueuedPackets ?? 0, CaptureRun.QueuePackets),
            !busy && Active && track.Core.State == TrackState.Disconnected)).ToArray() ?? Array.Empty<TrackRow>();
        if (!rows.SequenceEqual(updated)) rows = updated;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    private static CaptureEndpoint? Selection(IReadOnlyList<CaptureEndpoint> endpoints, string? id) =>
        id is null ? endpoints.FirstOrDefault(item => item.IsDefault && item.IsAvailable)
            : endpoints.FirstOrDefault(item => StringComparer.Ordinal.Equals(id, item.Id));

    private static string StateLabel(string state) => UiText.Get(state switch
    {
        nameof(TrackState.Disconnected) => "CaptureDisconnected",
        nameof(TrackState.Stopping) => "SavingAudio",
        nameof(TrackState.Completed) => "Saved",
        _ => state,
    });

    private static string FailureLabel(CaptureEnd reason) => reason switch
    {
        CaptureEnd.EndpointLost => UiText.Get("EndpointDisconnected"),
        CaptureEnd.FormatChanged => UiText.Get("EndpointFormatChanged"),
        CaptureEnd.SystemSuspend => UiText.Get("SystemSuspended"),
        CaptureEnd.QueueOverflow => UiText.Get("WriterQueueFull"),
        CaptureEnd.StorageFailure => UiText.Get("StorageWriteFailed"),
        CaptureEnd.StorageExhausted => UiText.Get("StorageIsBelowThe64Mib"),
        CaptureEnd.UnsupportedFormat => UiText.Get("EndpointPcmFormatUnsupported"),
        _ => UiText.Get("AudioSourceFailed")
    };

    public async ValueTask DisposeAsync()
    {
        liveWorker?.Cancel();
        liveWorker = null;
        StopPlayback();
        if (session is not null) await session.DisposeAsync();
        store?.Dispose();
    }
}

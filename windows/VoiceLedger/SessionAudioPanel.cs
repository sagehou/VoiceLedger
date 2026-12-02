using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using NAudio.Wave;
using VoiceLedger.Capture;
using VoiceLedger.Core;

namespace VoiceLedger;

internal sealed class SessionAudioPanel : StackPanel, IDisposable
{
    private const double Second = 1_000_000_000.0;

    private readonly string session;
    private readonly Func<bool> canPlay;
    private readonly ComboBox tracks = new();
    private readonly ListBox timeline = new() { MaxHeight = 180 };
    private readonly TextBox position = new() { MaxLength = 24 };
    private readonly Button play = new() { Content = UiText.Get("PlayTrack"), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button stop = new() { Content = UiText.Get("StopPlayback"), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button export = new() { Content = UiText.Get("ExportTrackAudio"), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private WasapiOut? player;
    private int selectionVersion;
    private int playVersion;
    private bool disposed;
    private bool exporting;

    internal event Action<string?>? TrackChanged;

    internal SessionAudioPanel(string session, JsonElement savedTracks, Func<bool> canPlay, string? selectedTrack)
    {
        this.session = session;
        this.canPlay = canPlay;
        tracks.Items.Add(new ComboBoxItem { Content = UiText.Get("AllTracks") });
        foreach (JsonElement saved in savedTracks.EnumerateArray())
        {
            string source = Read(saved, "source");
            var track = new Track(Read(saved, "id"), source, saved.GetProperty("first_ns").GetInt64(),
                saved.GetProperty("committed_chunks").GetInt64() > 0);
            tracks.Items.Add(new ComboBoxItem { Content = source == "mic" ? UiText.Get("Microphone") : UiText.Get("SystemLoopback"), Tag = track });
        }
        AutomationProperties.SetName(tracks, UiText.Get("SourceTrackFilter"));
        AutomationProperties.SetName(position, UiText.Get("StartTimeInSeconds"));
        AutomationProperties.SetName(timeline, UiText.Get("TrackTimeline"));
        Children.Add(tracks);
        Children.Add(timeline);
        Children.Add(position);
        Children.Add(play);
        Children.Add(stop);
        Children.Add(export);
        Children.Add(status);
        tracks.SelectionChanged += async (_, _) => await LoadTrackAsync();
        play.Click += async (_, _) => await PlayAsync();
        stop.Click += (_, _) => Stop();
        export.Click += async (_, _) => await ExportAsync();
        tracks.SelectedItem = tracks.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => item.Tag is Track track && track.Id == selectedTrack) ?? tracks.Items[0];
    }

    private Track? Selected => (tracks.SelectedItem as ComboBoxItem)?.Tag as Track;

    private async Task LoadTrackAsync()
    {
        int version = ++selectionVersion;
        Stop();
        Track? selected = Selected;
        TrackChanged?.Invoke(selected?.Id);
        timeline.ItemsSource = null;
        timeline.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        position.Visibility = play.Visibility = stop.Visibility = export.Visibility =
            selected?.HasAudio == true ? Visibility.Visible : Visibility.Collapsed;
        status.Text = selected is { HasAudio: false } ? UiText.Get("NoAudioSaved") : "";
        if (selected is null) return;
        position.Text = (selected.FirstNs / Second).ToString("G", CultureInfo.CurrentCulture);
        try
        {
            var rows = await Task.Run(() =>
            {
                using var doc = JsonDocument.Parse(Request(new { op = "track_timeline", session_id = session, track_id = selected.Id }));
                return doc.RootElement.EnumerateArray().Select(row =>
                {
                    string kind = Read(row, "kind") switch
                    {
                        "silence" => UiText.Get("Silence"),
                        "gap" => UiText.Get("Gap"),
                        "pending" => UiText.Get("PendingAudio"),
                        _ => UiText.Get("SavedAudio"),
                    };
                    double start = row.GetProperty("start_ns").GetInt64() / Second;
                    double end = row.GetProperty("end_ns").GetInt64() / Second;
                    return UiText.Format("TimelineRange", kind, start, end);
                }).ToArray();
            });
            if (!disposed && version == selectionVersion) timeline.ItemsSource = rows;
        }
        catch (Exception failure) when (failure is InvalidOperationException or JsonException or TypeInitializationException)
        {
            if (!disposed && version == selectionVersion) status.Text = UiText.Get("TheTrackTimelineIsUnavailable");
        }
    }

    private async Task ExportAsync()
    {
        if (disposed || exporting || Selected is not { } track) return;
        if (MessageBox.Show(Window.GetWindow(this), UiText.Get("ExportCreatesAnUnencryptedFile"), UiText.Get("ExportTrackAudio"),
                MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
        var picker = new SaveFileDialog
        {
            FileName = "VoiceLedger-" + (track.Source == "mic" ? "microphone" : "system"),
            Filter = UiText.Get("TrackFileFilter"),
            DefaultExt = ".zip",
        };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
        int version = selectionVersion;
        exporting = true;
        export.IsEnabled = false;
        try
        {
            await Task.Run(() => WriteArchive(picker.FileName, track.Id));
            if (!disposed && version == selectionVersion) status.Text = UiText.Get("TrackAudioExported");
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
            or InvalidOperationException or JsonException or TypeInitializationException)
        {
            if (!disposed && version == selectionVersion) status.Text = UiText.Get("TrackAudioExportFailed");
        }
        finally
        {
            exporting = false;
            export.IsEnabled = true;
        }
    }

    private void WriteArchive(string target, string track)
    {
        byte[] manifest = Request(new { op = "track_archive", session_id = session, track_id = track });
        using var index = JsonDocument.Parse(manifest);
        string temporary = Path.Combine(Path.GetDirectoryName(target)!, $".voiceledger-{Guid.NewGuid():N}.partial");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                {
                    WriteEntry(zip, "manifest.json", manifest);
                    foreach (JsonElement chunk in index.RootElement.GetProperty("chunks").EnumerateArray())
                    {
                        if (!Guid.TryParseExact(Read(chunk, "id"), "D", out Guid id))
                            throw new InvalidDataException("Invalid audio chunk ID.");
                        byte[] audio = Request(new { op = "track_archive_chunk", session_id = session, track_id = track, chunk_id = id });
                        try { WriteEntry(zip, $"chunks/{id:D}.opus", audio); }
                        finally { Array.Clear(audio); }
                    }
                }
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, target, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static void WriteEntry(ZipArchive zip, string name, byte[] bytes)
    {
        using Stream entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
        entry.Write(bytes);
    }

    private async Task PlayAsync()
    {
        if (disposed || player is not null || !canPlay() || Selected is not { } track) return;
        if (!decimal.TryParse(position.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out decimal seconds)
            || seconds < 0 || seconds > long.MaxValue / 1_000_000_000m)
        {
            status.Text = UiText.Get("EnterAValidStartTimeIn");
            return;
        }
        int version = ++playVersion;
        long start = (long)(seconds * 1_000_000_000m);
        PlaybackChunk Seek(long time) => AudioStore.DecodePlayback(Request(new
        {
            op = "playback", session_id = session, track_id = track.Id, position_ns = time,
        }), time);
        play.IsEnabled = false;
        try
        {
            PlaybackChunk first = await Task.Run(() => Seek(start));
            if (disposed || version != playVersion || !canPlay()) return;
            var output = new WasapiOut();
            player = output;
            output.PlaybackStopped += (_, result) => Dispatcher.InvokeAsync(() =>
            {
                if (!ReferenceEquals(player, output)) return;
                Stop(result.Exception is null ? UiText.Get("PlaybackEnded") : UiText.Get("SavedAudioPlaybackStopped"));
            });
            output.Init(new CommittedPlayback(Seek, first));
            output.Play();
            status.Text = UiText.Get("PlayingSavedAudio");
        }
        catch (Exception failure) when (failure is InvalidOperationException or ArgumentException
            or COMException or System.IO.IOException or TypeInitializationException)
        {
            if (!disposed && version == playVersion)
                Stop(failure is CoreException { Code: NativeCore.SpeechNoAudio } ? UiText.Get("NoSavedAudioAtThatTime") : UiText.Get("CouldNotPlayTheSavedTrack"));
        }
        finally
        {
            if (version == playVersion) play.IsEnabled = player is null;
        }
    }

    private void Stop(string message = "")
    {
        playVersion++;
        var output = player;
        player = null;
        output?.Dispose();
        play.IsEnabled = true;
        status.Text = message;
    }

    public void Dispose()
    {
        disposed = true;
        Stop();
    }

    private static byte[] Request(object action) => NativeCore.SpeechRequest(SpeechWorker.Request(action));
    private static string Read(JsonElement element, string property) => element.GetProperty(property).GetString() ?? "";
    private sealed record Track(string Id, string Source, long FirstNs, bool HasAudio);
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace Afterglow;

public partial class MainWindow
{
    private readonly LyricsStore lyricStore = new(Path.Combine(SceneSettings.DataPath, "lyrics"));
    private readonly HashSet<string> lyricMisses = [];
    private CancellationTokenSource? resolving;
    private string? resolvedKey, candidateKey;
    private double resolvedDuration, candidateDuration, candidateSince, lyricRetryAt = double.MaxValue;
    private bool lyricsAutomatic;
    private double missedAt = double.NegativeInfinity;

    private string Album => mode == Mode.Live ? live?.Album ?? "" : "";

    /// <summary>Restores saved lyrics for each new track, then looks online unless that is switched off.</summary>
    private void ResolveLyrics(double now)
    {
        string key = TrackKey();
        if (resolving is not null)
        {
            if (key != resolvedKey) resolving.Cancel();
            return;
        }
        double duration = Duration();
        if (preview || loadingLookup || mode == Mode.Demo || duration <= 0 || string.IsNullOrWhiteSpace(title)) return;
        if (mode == Mode.Live && live?.HasTimeline != true) return;
        if (key == resolvedKey && Math.Abs(duration - resolvedDuration) <= 2 && now < lyricRetryAt) return;
        if (key != candidateKey || Math.Abs(duration - candidateDuration) > 2)
        {
            // Players often publish a new title before its duration. Wait for both to settle.
            candidateKey = key;
            candidateDuration = duration;
            candidateSince = now;
            return;
        }
        if (now - candidateSince < (mode == Mode.Live ? 1.2 : .2)) return;

        resolvedKey = key;
        resolvedDuration = duration;
        lyricRetryAt = double.MaxValue;
        if (lyrics.Cues.Count > 0)
        {
            if (!lyricsAutomatic) return; // An imported file or sidecar wins.
            SetLyrics(Lyrics.Empty, automatic: false);
        }
        _ = ResolveLyricsAsync(key, title, artist, Album, duration);
    }

    private async Task ResolveLyricsAsync(string key, string forTitle, string forArtist, string forAlbum, double duration)
    {
        long revision = lyricRevision;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        resolving = cancel;
        try
        {
            string? raw = await Task.Run(() => lyricStore.Read(forTitle, forArtist, forAlbum, duration));
            string miss = key + "|" + Math.Round(duration);
            if (raw is null && scene.FindLyrics && !lyricMisses.Contains(miss))
            {
                raw = await LyricsLookup.FetchAsync(forTitle, forArtist, forAlbum, TimeSpan.FromSeconds(duration), cancel.Token);
                if (!HasText(raw)) { lyricMisses.Add(miss); missedAt = watch.Elapsed.TotalSeconds; }
                else lyricStore.Write(forTitle, forArtist, forAlbum, duration, raw!);
            }
            if (wasClosed || key != TrackKey() || revision != lyricRevision || !HasText(raw)) return;
            SetLyrics(Lyrics.Parse(raw!), automatic: true);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception)
        {
            // Offline or rate limited: stay quiet and try this track again in a minute.
            lyricRetryAt = watch.Elapsed.TotalSeconds + 60;
        }
        finally { resolving = null; }
    }

    private string LyricStatus(double now)
    {
        if (resolving is not null || loadingLookup) return "Looking for lyrics…";
        if (mode == Mode.Live && live?.HasTimeline != true) return "";
        return resolvedKey == TrackKey() && now - missedAt < 5 ? "No synced lyrics for this one" : "";
    }

    private static bool HasText(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) && Lyrics.Parse(raw).Cues.Any(cue => cue.Text.Length > 0);

    private void SetLyrics(Lyrics value, bool automatic)
    {
        lyricRevision++;
        lyrics = value;
        lyricsAutomatic = automatic;
        lookupKey = TrackKey();
        UpdateStage(Position());
        UpdateTransport();
    }

    private void RememberLyrics(string lrc)
    {
        if (!preview && mode != Mode.Demo) lyricStore.Write(title, artist, Album, Duration(), lrc);
    }

    private void RemoveLyrics(object sender, RoutedEventArgs e)
    {
        if (mode == Mode.Demo || lyrics.Cues.Count == 0) return;
        RememberLyrics("");
        SetLyrics(Lyrics.Empty, automatic: false);
        Notify("Lyrics removed for this track.");
        Keyboard.Focus(RootGrid);
    }

    private void NudgeLyrics(double seconds)
    {
        SyncSlider.Value = Math.Round(SyncSlider.Value + seconds, 2);
        Notify("Lyric timing " + SyncValue.Text, 1.6);
    }
}

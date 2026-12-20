using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Afterglow;

public partial class MainWindow
{
    private static readonly string HeardFolder = Path.Combine(SceneSettings.DataPath, "timing");
    private PlayerSound? sound;
    private Task<int>? findingPlayer;
    private string soundSource = "", listeningNote = "", songLanguage = "auto";
    private Lyrics plainLyrics = Lyrics.Empty, shownLyrics = Lyrics.Empty;
    private SungWord[] plainWords = [];
    private double[] shownTimes = [];
    private Dictionary<int, double> heardWords = [];
    private readonly List<(double At, double Shift)> evidence = [];
    private double shift, shiftGoal, takeStart, takeOffset, takeUntil, quietSince, soundRetryAt, lastSongTime, lastListenFrame;
    private int agreed, listens, soundTurn;
    private bool listening, listenedEnough, toldShift;

    /// <summary>Song time to look lyrics up at, after every timing correction.</summary>
    private double LyricTime(double seconds) => seconds + scene.Sync - shift;

    /// <summary>Compares what the player is singing with the lyrics, and moves the lyrics to match.</summary>
    private void ListenAlong(double now)
    {
        if (!ReferenceEquals(lyrics, shownLyrics))
        {
            if (mode != Mode.Demo && lyrics.Cues.Count > 0 && Duration() <= 0)
            {
                shift = shiftGoal = 0; // Saved timing is kept by length, which is not known yet.
                return;
            }
            AdoptLyrics();
        }
        var status = listeningNote.Length > 0 && scene.MatchMusic ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        if (MatchStatus.Visibility != status) MatchStatus.Visibility = status;
        if (MatchStatus.Text != listeningNote) MatchStatus.Text = listeningNote;
        double elapsed = Math.Clamp(now - lastListenFrame, 0, .1);
        lastListenFrame = now;
        shift += (shiftGoal - shift) * (1 - Math.Exp(-elapsed / .45)); // Glide, never jump.
        if (Math.Abs(shiftGoal - shift) < .003) shift = shiftGoal;

        double clock = PlayerSound.Clock, at = Position();
        bool going = mode switch
        {
            Mode.Live => live is { IsPlaying: true, HasTimeline: true } && Math.Abs(live.PlaybackRate - 1) < .01,
            Mode.Local => playing,
            _ => false
        };
        if (preview || !scene.MatchMusic || !WordListener.Available || !going || plainWords.Length < 8 || listenedEnough)
        {
            if (quietSince == 0) quietSince = clock;
            if (sound is not null && clock - quietSince > 3) StopListening();
            takeStart = 0;
            return;
        }
        quietSince = 0;
        if (!HearPlayer(clock)) return;

        // A take is an unbroken stretch of playing. Pausing, seeking, or a new song starts another.
        if (at < lastSongTime - 5 && heardWords.Count > 0) ShowHeard();
        lastSongTime = at;
        double offset = at - clock;
        if (takeStart == 0 || Math.Abs(offset - takeOffset) > .3)
        {
            (takeStart, takeOffset, takeUntil) = (clock, offset, clock);
            return;
        }
        takeOffset += (offset - takeOffset) * .02;
        if (listeningNote.Length == 0) listeningNote = "Listening to the song…";

        double wait = agreed == 0 ? 8 : agreed < 3 ? 10 : 17, from = Math.Max(takeStart + .1, clock - 26);
        if (listening || clock - takeUntil < wait || clock - from < 8) return;
        takeUntil = clock;
        double first = from + takeOffset, last = clock + takeOffset;
        if (shownTimes.Count(t => t + shiftGoal > first - 2 && t + shiftGoal < last) < 5) return; // Nothing much was sung.
        if (sound!.Copy(from, clock) is { } samples && samples.Any(s => Math.Abs((int)s) > 60)) _ = ListenAsync(samples, first);
        else if (agreed == 0 && !scene.React)
        {
            soundTurn++; // Silent: the sound may come from another copy of this player.
            StopListening();
        }
    }

    private bool HearPlayer(double clock)
    {
        string source = mode != Mode.Live ? "self" : live!.SourceId;
        if (sound is not null && (source != soundSource || sound.Failed))
        {
            if (sound.Failed) soundRetryAt = clock + 30;
            StopListening();
        }
        if (sound is not null) return true;
        if (clock < soundRetryAt) return false;
        if (findingPlayer is null)
        {
            if (source != soundSource) soundTurn = 0;
            soundSource = source;
            int turn = soundTurn;
            findingPlayer = source == "self" ? Task.FromResult(Environment.ProcessId) : Task.Run(() => PlayerSound.FindProcess(source, turn));
        }
        if (!findingPlayer.IsCompleted) return false;
        int process = findingPlayer.IsCompletedSuccessfully ? findingPlayer.Result : 0;
        findingPlayer = null;
        if (process == 0) soundRetryAt = clock + 30;
        if (process == 0 || source != soundSource) return false;
        sound = new PlayerSound(process);
        takeStart = 0;
        return false;
    }

    private async Task ListenAsync(short[] samples, double songStart)
    {
        var forLyrics = shownLyrics;
        listening = true;
        try
        {
            var (words, language) = await WordListener.ListenAsync(samples, songLanguage, lifetime.Token);
            if (wasClosed || !ReferenceEquals(forLyrics, shownLyrics) || !ReferenceEquals(lyrics, shownLyrics)) return;
            listens++;
            double length = samples.Length / (double)PlayerSound.Rate;
            // A word cut off at either end is easily misheard.
            var heard = words.Where(w => w.Seconds > .4 && w.Seconds < length - .5).Select(w => w with { Seconds = w.Seconds + songStart }).ToArray();
            if (SongMatch.Align(heard, plainWords, shownTimes) is not { } match) return;
            songLanguage = language;
            agreed++;
            foreach (var (word, at) in match.Found)
            {
                heardWords[word] = at;
                evidence.Add((at, at - shownTimes[word]));
            }
            double recent = match.Found.Max(x => x.At) - 45;
            evidence.RemoveAll(x => x.At < recent);
            double before = shiftGoal, goal = SongMatch.Median(evidence.Select(x => x.Shift));
            if (Math.Abs(goal - match.Shift) > 1.2) // The recording has an added or missing part. Trust what was just heard.
            {
                goal = match.Shift;
                evidence.Clear();
            }
            if (Math.Abs(goal - shiftGoal) > .08) shiftGoal = goal;
            HeardStore.Write(HeardFolder, plainLyrics, Duration(), heardWords);
            listeningNote = Math.Abs(shiftGoal) < .1 ? "Matched to the music." : $"Matched to the music: {Math.Abs(shiftGoal):0.0} s {(shiftGoal > 0 ? "later" : "earlier")}.";
            if (!toldShift && Math.Abs(shiftGoal - before) >= .4)
            {
                toldShift = true;
                Notify("Lyrics synced to the music", 2.5);
            }
            // A song already heard through only needs a quick check that its saved timing still fits.
            if (heardWords.Count > plainWords.Length * .6 && Math.Abs(shiftGoal) < .25) listenedEnough = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            System.Diagnostics.Trace.WriteLine("Afterglow listener: " + error.Message);
            soundRetryAt = PlayerSound.Clock + 60;
            StopListening();
        }
        finally { listening = false; }
    }

    private void AdoptLyrics()
    {
        plainLyrics = lyrics;
        plainWords = mode == Mode.Demo ? [] : WordTrack.From(lyrics);
        heardWords = plainWords.Length > 0 && scene.MatchMusic ? HeardStore.Read(HeardFolder, plainLyrics, Duration()) : [];
        agreed = listens = 0;
        listenedEnough = toldShift = false;
        songLanguage = "auto";
        listeningNote = "";
        lastSongTime = 0;
        ShowHeard();
        if (heardWords.Count >= 5) listeningNote = "Using the timing heard last time.";
    }

    private void ShowHeard()
    {
        var (timed, times) = SongMatch.Retime(plainLyrics, plainWords, heardWords);
        (lyrics, shownLyrics, shownTimes) = (timed, timed, times);
        shift = shiftGoal = 0;
        evidence.Clear();
    }

    private void StopListening()
    {
        sound?.Dispose();
        sound = null;
        takeStart = 0;
    }
}

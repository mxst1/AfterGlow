using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace Afterglow;

/// <summary>Chooses a scene for each song from how fast it is sung, its tempo, and where its chorus is.</summary>
internal static class StylePicker
{
    internal readonly record struct Plan(NightfallStyle Verse, NightfallStyle Chorus, (double From, double To)[] Choruses)
    {
        public NightfallStyle At(double time) => Choruses.Any(c => time >= c.From && time < c.To) ? Chorus : Verse;
    }

    private static readonly NightfallStyle[] Slow = [NightfallStyle.Embers, NightfallStyle.Rain, NightfallStyle.Constellation];
    private static readonly NightfallStyle[] Middle = [NightfallStyle.Orbit, NightfallStyle.Skyline, NightfallStyle.Neon];
    private static readonly NightfallStyle[] Fast = [NightfallStyle.Rush, NightfallStyle.Neon, NightfallStyle.Skyline];

    /// <param name="tempo">Beats per minute, or 0 when unknown.</param>
    public static Plan Choose(string song, Lyrics lyrics, double tempo)
    {
        int seed = SHA256.HashData(Encoding.UTF8.GetBytes(song.ToUpperInvariant()))[0];
        double pace = Pace(lyrics);
        if (pace <= 0) // No words to go by.
        {
            var any = tempo is > 0 and < 88 ? Slow : tempo > 132 ? Fast : Middle;
            return new Plan(any[seed % any.Length], any[seed % any.Length], []);
        }
        double speed = pace + (tempo is > 0 and < 84 ? -.3 : tempo > 138 ? .3 : 0);
        var verses = speed < 1.7 ? Slow : speed > 2.75 ? Fast : Middle;
        var verse = verses[seed % verses.Length];
        // The chorus gets something bigger.
        NightfallStyle[] big = speed < 1.7 ? [NightfallStyle.Orbit, NightfallStyle.Constellation, NightfallStyle.Embers] : [NightfallStyle.Embers, NightfallStyle.Rush, NightfallStyle.Orbit];
        var chorus = big.Where(s => s != verse).ElementAt(seed / 3 % 2);
        return new Plan(verse, chorus, Choruses(lyrics));
    }

    /// <summary>Words per second while someone is singing.</summary>
    internal static double Pace(Lyrics lyrics)
    {
        double words = 0, seconds = 0;
        for (int i = 0; i < lyrics.Cues.Count; i++)
        {
            string line = lyrics.Cues[i].Text.Split('\n')[0];
            int count = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            if (count == 0) continue;
            if (line.Any(SongMatch.IsCjk)) count = Math.Max(count, line.Count(SongMatch.IsCjk) / 2);
            words += count;
            seconds += i + 1 < lyrics.Cues.Count ? Math.Min(8, lyrics.Cues[i + 1].Seconds - lyrics.Cues[i].Seconds) : 4;
        }
        return seconds > 5 ? words / seconds : 0;
    }

    /// <summary>Finds blocks of at least two lines that come back later in the song.</summary>
    internal static (double, double)[] Choruses(Lyrics lyrics)
    {
        var cues = lyrics.Cues.Where(c => !string.IsNullOrWhiteSpace(c.Text)).ToArray();
        var keys = cues.Select(c => string.Concat(c.Text.Split('\n')[0].ToLowerInvariant().Where(char.IsLetterOrDigit))).ToArray();
        var again = new bool[cues.Length];
        for (int a = 0; a + 1 < cues.Length; a++)
            for (int b = a + 2; b + 1 < cues.Length; b++)
                if (keys[a] == keys[b] && keys[a + 1] == keys[b + 1] && keys[a].Length > 0 && keys[a] != keys[a + 1])
                    again[a] = again[a + 1] = again[b] = again[b + 1] = true;
        if (again.Count(x => x) > cues.Length * .7) return []; // Nearly everything repeats, so nothing stands out.
        var found = new List<(double From, double To)>();
        for (int i = 0; i < cues.Length; i++)
        {
            if (!again[i]) continue;
            int end = i;
            while (end + 1 < cues.Length && (again[end + 1] || end + 2 < cues.Length && again[end + 2])) end++;
            double from = cues[i].Seconds - .45, to = end + 1 < cues.Length ? Math.Min(cues[end + 1].Seconds - .45, cues[end].Seconds + 9) : double.PositiveInfinity;
            if (to - from >= 7) found.Add((from, to));
            i = end;
        }
        return found.ToArray();
    }
}

public partial class MainWindow
{
    private NightfallStyle shownStyle;
    private NightfallStyle? songStyle; // Chosen by hand for the current song.
    private StylePicker.Plan plan = new(NightfallStyle.Orbit, NightfallStyle.Orbit, []);
    private string planFor = "";
    private Lyrics? planLyrics;
    private double styleFade = 1, plannedTempo;

    /// <summary>The style on screen. It trails the wanted one briefly while the scenes cross over.</summary>
    private NightfallStyle ShownStyle => scene.ReduceMotion ? NightfallStyle.Lines : shownStyle;

    private static string SongKey(string title, string artist) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((title.Trim() + "\n" + artist.Trim()).ToUpperInvariant())))[..16];

    private NightfallStyle WantedStyle(double seconds)
    {
        if (scene.ReduceMotion) return NightfallStyle.Lines;
        if (songStyle is { } chosen) return chosen;
        if (mode != Mode.Demo && scene.SongStyles.TryGetValue(SongKey(title, artist), out var kept)) return kept;
        return scene.AutoStyle && !preview ? plan.At(LyricTime(seconds)) : scene.Style;
    }

    private void StepStyle(double seconds, double elapsed)
    {
        string song = TrackKey();
        if (song != planFor) { planFor = song; songStyle = null; planLyrics = null; plannedTempo = 0; pulse.NewSong(); }
        // Tempo can still change the choice before the first line, but never in the middle of a verse.
        bool early = plannedTempo == 0 && pulse.Tempo > 0 && (lyrics.Cues.Count == 0 || LyricTime(seconds) < lyrics.Cues[0].Seconds - 2);
        if (!ReferenceEquals(planLyrics, lyrics) || early)
        {
            bool sameSong = planLyrics is { Cues.Count: > 0 } && lyrics.Cues.Count > 0;
            planLyrics = lyrics;
            if (early) plannedTempo = pulse.Tempo;
            var fresh = StylePicker.Choose(title + artist, lyrics, plannedTempo);
            plan = sameSong && !early ? plan with { Choruses = fresh.Choruses } : fresh; // Retimed lyrics keep their scene.
        }
        var wanted = WantedStyle(seconds);
        bool visible = nightfallIntroAmount < .5 || ambientOpen;
        if (wanted != shownStyle)
        {
            styleFade = visible ? Math.Max(0, styleFade - elapsed / .10) : 0;
            if (styleFade > 0) return;
            shownStyle = wanted;
            ShowStyle();
        }
        else if (styleFade < 1) styleFade = Math.Min(1, styleFade + elapsed / .16);
    }

    /// <summary>With automatic styles on, choosing one changes only the current song.</summary>
    private void SetStyle(NightfallStyle style)
    {
        string song = SongKey(title, artist);
        if (mode != Mode.Demo && scene.SongStyles.ContainsKey(song)) scene.SongStyles[song] = style;
        if (scene.AutoStyle && !preview) { planFor = TrackKey(); songStyle = style; }
        else { scene.Style = style; songStyle = null; }
        if (preview) shownStyle = style;
        ShowStyle();
        if (scene.ReduceMotion && style != NightfallStyle.Lines) Notify("Reduce motion is on, so Nightfall shows Lines.");
    }

    private void KeepStyle(object? sender, RoutedEventArgs? e)
    {
        if (mode == Mode.Demo || string.IsNullOrWhiteSpace(title) || mode == Mode.Live && live is null) { Notify("Play a song first."); ShowStyle(); return; }
        string song = SongKey(title, artist);
        if (scene.SongStyles.Remove(song)) Notify("This song is back to " + (scene.AutoStyle ? "automatic styles" : "your usual style"));
        else
        {
            if (scene.SongStyles.Count > 1000) scene.SongStyles.Clear();
            scene.SongStyles[song] = WantedStyle(Position());
            Notify(scene.SongStyles[song] + " will always be used for this song");
        }
        songStyle = null;
        ShowStyle();
        scene.Save();
    }
}

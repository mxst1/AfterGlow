using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Afterglow;

/// <summary>Offline checks for lyric matching and storage, run by --self-test.</summary>
internal static class LyricsTests
{
    private const string Document = "version: '1.0'\nmetadata:\n  title: Test\nlines:\n"
        + "- text: 'Don''t: go'\n  start_ms: 1000\n  end_ms: 2000\n  words:\n  - text: 'Don''t: '\n    start_ms: 1000\n  - text: go\n    start_ms: 1500\n"
        + "- text: \"caf\\u00e9 now\"\n  start_ms: 61250\n  end_ms: 62000\n  words:\n  - text: \"caf\\u00e9 \"\n    start_ms: 61250\n  - text: now\n    start_ms: 61700\n"
        + "plain: |\n  ignored\n";

    public static void Run()
    {
        CheckWordTrack();
        CheckVideoTitle();
        CheckSongMatch();
        CheckPulse();
        var timed = Lyrics.Parse(LyricsFile.ToEnhancedLrc(Document) ?? throw new InvalidOperationException("Word-timed document"));
        Check(timed.Cues.Count == 4 && timed.Cues[0].Text == "Don't: go" && timed.Cues[2].Text == "café now", "Document text");
        Check(timed.Cues[0].Words is { Length: 2 } words && words[1] == new LyricWord(1.5, 7, 2), "Document word timing");
        Check(timed.Cues[1].Seconds == 2 && timed.Cues[1].Text.Length == 0, "Instrumental break");
        Check(LyricsFile.ToEnhancedLrc("lines:\n- text: |\n    block\n  start_ms: 1\n") is null, "Unsupported document falls back");
        Check(LyricsFile.ToEnhancedLrc("lines:\n- text: \"\\u00\"\n  start_ms: 1\n") is null, "Truncated escape");

        foreach (var (title, clean) in new[]
        {
            ("Song - Remastered 2009", "Song"), ("Song - 2011 Remaster", "Song"), ("Song (feat. Someone)", "Song"),
            ("Song [Official Music Video]", "Song"), ("Song (Live)", "Song (Live)"), ("Song - Acoustic", "Song - Acoustic"),
            ("Song (Someone Remix)", "Song (Someone Remix)"), ("Video Games", "Video Games"), ("(Official Video)", "(Official Video)")
        }) Check(LyricsLookup.CleanTitle(title) == clean, "Title: " + title);
        Check(LyricsLookup.PrimaryArtist("One, Two & Three") == "One" && LyricsLookup.PrimaryArtist("Malcolm X") == "Malcolm X", "Primary artist");

        // Task.Run keeps the awaits off the UI thread's context.
        Task.Run(MatchingAsync).GetAwaiter().GetResult();
        Store();
    }

    private static async Task MatchingAsync()
    {
        static object Row(string title, string artist, double duration, string? synced, string? file = null) => new
        { trackName = title, artistName = artist, albumName = "", duration, syncedLyrics = synced, hasWordSync = file is not null, lyricsfile = file };
        static Task<string?> Find(Server server, string title, string artist, int seconds) =>
            LyricsLookup.FetchAsync(new HttpClient(server) { BaseAddress = new Uri("https://example.test/") }, title, artist, "", TimeSpan.FromSeconds(seconds));

        var direct = new Server(_ => (HttpStatusCode.OK, Row("Song", "Artist", 100, "[00:01]line", Document)));
        Check((await Find(direct, "Song", "Artist - Topic", 100))?.Contains("<00:01.500>go") == true && direct.Requests.Count == 1, "Exact match prefers words");
        Check(direct.Requests[0].Contains("/api/get?") && !direct.Requests[0].Contains("Topic"), "Exact request");

        static Server Search(params object[] rows) => new(path => path.Contains("/api/get?") ? (HttpStatusCode.NotFound, new { }) : (HttpStatusCode.OK, rows));
        var loose = Search(Row("Other", "Artist", 100, "[00:01]wrong title"), Row("Song", "Someone", 100, "[00:01]wrong artist"),
            Row("Song (Live)", "Artist", 100, "[00:01]wrong version"), Row("Song", "Artist", 130, "[00:01]wrong length"),
            Row("song", "Artist", 102, "[00:01]near"), Row("Song", "Artist & Guest", 100, "[00:01]best"), Row("Song", "Artist", 100, "[00:01]tie"));
        Check(await Find(loose, "Song - Remastered 2009", "Artist", 100) == "[00:01]best", "Search match");
        Check(loose.Requests[1].Contains("track_name=Song&"), "Search uses the plain title");
        Check(await Find(Search(Row("Song", "Artist", 130, "[00:01]x")), "Song", "Artist", 100) is null, "Wrong length is rejected");

        try
        {
            var busy = new Server(_ => (HttpStatusCode.TooManyRequests, new { }));
            for (int i = 0; i < 2; i++)
                try { await Find(busy, "Song", "Artist", 100); throw new InvalidOperationException("Rate limit was ignored."); }
                catch (HttpRequestException) { }
            Check(busy.Requests.Count == 1, "No request while rate limited");
        }
        finally { LyricsLookup.PausedUntil = default; }
    }

    private static void Store()
    {
        string folder = Path.Combine(Path.GetTempPath(), "Afterglow-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LyricsStore(folder);
            Check(store.Read("A", "B", "", 100) is null, "Nothing saved");
            store.Write("A", "B", "", 100, "[00:01]one");
            store.Write("A", "B", "", 200, "[00:01]long");
            Check(store.Read("a ", "b", "", 101.6) == "[00:01]one" && store.Read("A", "B", "", 200) == "[00:01]long", "Saved versions");
            Check(store.Read("A", "B", "Album", 100) is null && store.Read("A", "B", "", 150) is null, "Saved track identity");
            store.Write("A", "B", "", 101, "");
            Check(store.Read("A", "B", "", 100) == "" && Directory.GetFiles(folder).Length == 2, "Removed lyrics stay removed");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    private static void CheckPulse()
    {
        // Drums at 120 beats per minute under a held chord.
        var music = new MusicPulse();
        var block = new double[256];
        int beats = 0, seen = 0;
        for (int hop = 0; hop < 1300; hop++)
        {
            for (int i = 0; i < block.Length; i++)
            {
                double t = (hop * 256 + i) / 16000.0, since = t % .5;
                block[i] = .08 * Math.Sin(2 * Math.PI * 440 * t) + .5 * Math.Exp(-since * 18) * Math.Sin(2 * Math.PI * 60 * since);
            }
            double before = music.Hits.Count > 0 ? music.Hits[^1] : -1;
            music.Listen(block, hop * 256 / 16000.0);
            if (hop > 200 && music.Hits.Count > 0 && music.Hits[^1] != before) seen++;
            if (hop > 200 && (hop * 256 % 8000) < 256) beats++;
        }
        Check(Math.Abs(seen - beats) <= 2, "Drum hits: heard " + seen + " of " + beats);
        Check(Math.Abs(music.Tempo - 120) < 4, "Tempo: " + music.Tempo);

        var song = Lyrics.Parse("[00:10]walking down a quiet road\n[00:14]thinking of the words you said\n[00:18]light it up tonight\n[00:22]never let it go\n[00:26]sing it out again\n[00:30]morning came and you were gone\n[00:34]nothing left for me to say\n[00:38]light it up tonight\n[00:42]never let it go\n[00:46]sing it out again\n[00:50]goodbye my friend");
        var choruses = StylePicker.Choruses(song);
        Check(choruses.Length == 2 && Math.Abs(choruses[0].Item1 - 17.55) < .1 && Math.Abs(choruses[1].Item2 - 49.55) < .1, "Choruses found");
        var plan = StylePicker.Choose("Song", song, 0);
        Check(plan.At(12) == plan.Verse && plan.At(20) == plan.Chorus && plan.Verse != plan.Chorus, "A chorus gets its own style");
    }

    private static void CheckSongMatch()
    {
        var song = Lyrics.Parse("[00:10]I left my window open for the rain\n[00:16]You were dancing slowly on the kitchen floor\n[00:22]Every yellow taxi carries home a stranger\n[00:28]Nobody remembers what we waited for");
        var words = WordTrack.From(song);
        var times = words.Select(w => w.Start).ToArray();
        // Heard 2.3 seconds later than published, with one word misheard and one missed.
        var heard = words.Select((w, i) => new HeardWord(i == 4 ? "hopping" : w.Text, w.Start + 2.3 + (i % 3 - 1) * .1)).Where((_, i) => i != 9).ToArray();
        var match = SongMatch.Align(heard, words, times);
        Check(match is { } found && Math.Abs(found.Shift - 2.3) < .12 && found.Found.Count >= words.Length - 3, "Heard words line up");
        var other = "captain sold his compass to a moon while sailors laughed into our sea".Split(' ').Select((w, i) => new HeardWord(w, 11 + i * .6)).ToArray();
        Check(SongMatch.Align(other, words, times) is null, "Unrelated words are ignored");
        Check(SongMatch.Align(Enumerable.Repeat(0, 12).Select((_, i) => new HeardWord("the", 11 + i)).ToArray(), words, times) is null, "Repeated words are ignored");
        var (moved, newTimes) = SongMatch.Retime(song, words, match!.Value.Found.ToDictionary(f => f.Word, f => f.At));
        Check(moved.Cues.Count == 4 && Math.Abs(moved.Cues[1].Seconds - 18.3) < .25 && moved.Cues[1].Words is { Length: 8 }
            && newTimes.Zip(newTimes.Skip(1)).All(p => p.Second > p.First), "Lyrics move to where they were heard");
        Check(WordTrack.From(moved).Length == words.Length, "Retimed lyrics keep their words");
        Check(ReferenceEquals(SongMatch.Retime(song, words, new Dictionary<int, double>()).Lyrics, song), "Unheard lyrics stay as published");
    }

    private static void CheckVideoTitle()
    {
        LyricsLookup.PausedUntil = default;
        var server = new Server(url => url.Contains("/api/search") && url.Contains("artist_name=Ann")
            ? (HttpStatusCode.OK, new[] { new { trackName = "Blue", artistName = "Ann", duration = 100.0, syncedLyrics = "[00:01]hey" } })
            : url.Contains("/api/search") ? (HttpStatusCode.OK, Array.Empty<object>()) : (HttpStatusCode.NotFound, new { }));
        using var client = new HttpClient(server) { BaseAddress = new Uri("https://example.test/") };
        Check(LyricsLookup.FetchAsync(client, "Ann - Blue (Official Video)", "AnnVEVO", "", TimeSpan.FromSeconds(101)).GetAwaiter().GetResult() == "[00:01]hey", "Artist in a video title");
        Check(new SceneSettings().FindLyrics, "Automatic lyrics default");
    }

    private static void CheckWordTrack()
    {
        var timed = WordTrack.From(Lyrics.Parse("[00:01]<00:01>Hel<00:01.2>lo <00:02>you\n[00:01]Hola\n[00:04]\n[00:09]<00:09>End"));
        Check(timed.Select(w => w.Text).SequenceEqual(["Hello", "you", "End"]), "Syllables join and translations stay out");
        Check(timed[0] is { Start: 1, End: 2 } && timed[1].End <= 4 && timed[2].Start == 9, "Word track timing");
        var guessed = WordTrack.From(Lyrics.Parse("[00:02]one two three\n[00:03]four"));
        Check(guessed.Length == 4 && guessed[0].Start == 2 && guessed[2].Start < 3 && guessed[3].Start == 3, "Estimated words stay inside their line");
        Check(guessed.Zip(guessed.Skip(1)).All(p => p.First.Start < p.Second.Start && p.First.End <= p.Second.Start + .001), "Word order");
        Check(WordTrack.From(Lyrics.Empty).Length == 0, "Empty word track");
    }

    private sealed class Server(Func<string, (HttpStatusCode, object)> reply) : HttpMessageHandler
    {
        public readonly List<string> Requests = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            var (status, body) = reply(request.RequestUri.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(JsonSerializer.Serialize(body)) });
        }
    }

    private static void Check(bool ok, string what) { if (!ok) throw new InvalidOperationException(what); }
}

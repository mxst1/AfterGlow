using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Afterglow;

/// <summary>Lines heard words up with the lyrics, and moves lyrics to where they were heard.</summary>
internal static class SongMatch
{
    private const double Reach = 15;

    /// <summary>Which lyric words were heard and when. Null unless the evidence is strong.</summary>
    /// <param name="expected">Where each lyric word is thought to be, in song time.</param>
    public static (double Shift, List<(int Word, double At)> Found)? Align(IReadOnlyList<HeardWord> heard, SungWord[] words, double[] expected)
    {
        var h = heard.SelectMany(x => Units(x.Text).Select(u => (Text: u, At: x.Seconds))).ToArray();
        if (h.Length < 5) return null;
        var l = new List<(string Text, double At, int Word)>();
        for (int i = 0; i < words.Length; i++)
            if (expected[i] > h[0].At - Reach && expected[i] < h[^1].At + Reach)
                foreach (string unit in Units(words[i].Text)) l.Add((unit, expected[i], i));
        if (l.Count < 5) return null;

        // Every plausible pair votes for the shift it implies. Common words say less.
        var pairs = new List<(int H, int L, double Shift, double Weight)>();
        for (int i = 0; i < h.Length; i++)
        {
            var same = Enumerable.Range(0, l.Count).Where(k => Math.Abs(h[i].At - l[k].At) <= Reach)
                .Select(k => (L: k, Like: Like(h[i].Text, l[k].Text))).Where(x => x.Like > 0).ToArray();
            foreach (var (k, like) in same)
                pairs.Add((i, k, h[i].At - l[k].At, like * Math.Min(1, .3 + .14 * h[i].Text.Length) / Math.Sqrt(same.Length)));
        }
        var votes = new double[301];
        for (int s = 0; s < votes.Length; s++)
        {
            double shift = (s - 150) * .1;
            votes[s] = pairs.GroupBy(p => p.H).Sum(g => g.Max(p => p.Weight * Math.Exp(-Math.Pow((p.Shift - shift) / .6, 2) / 2))) * (1 - .012 * Math.Abs(shift));
        }
        int best = Array.IndexOf(votes, votes.Max());
        double rival = votes.Where((_, s) => Math.Abs(s - best) > 20).Max();
        if (votes[best] < 1.6 || votes[best] < rival * 1.35) return null;

        // Keep the pairs that agree, in order.
        double around = (best - 150) * .1;
        var near = pairs.Where(p => Math.Abs(p.Shift - around) <= 1.6).ToDictionary(p => (p.H, p.L), p => p.Weight * (1.2 - .5 * Math.Abs(p.Shift - around) / 1.6));
        var score = new double[h.Length + 1, l.Count + 1];
        for (int i = h.Length - 1; i >= 0; i--)
            for (int k = l.Count - 1; k >= 0; k--)
                score[i, k] = Math.Max(Math.Max(score[i + 1, k], score[i, k + 1]), near.TryGetValue((i, k), out double w) ? w + score[i + 1, k + 1] : 0);
        var found = new List<(int Word, double At)>();
        var shifts = new List<double>();
        for (int i = 0, k = 0; i < h.Length && k < l.Count;)
        {
            if (near.TryGetValue((i, k), out double w) && score[i, k] <= w + score[i + 1, k + 1] + 1e-9)
            {
                if (found.Count == 0 || found[^1].Word != l[k].Word) found.Add((l[k].Word, h[i].At));
                shifts.Add(h[i].At - l[k].At);
                i++; k++;
            }
            else if (score[i + 1, k] >= score[i, k + 1]) i++;
            else k++;
        }
        int different = found.Select(f => Fold(words[f.Word].Text)).Distinct().Count();
        double middle = Median(shifts), spread = Median(shifts.Select(x => Math.Abs(x - middle)));
        if (different < 5 || shifts.Count < h.Length * .4 || spread > .7) return null;
        return (middle, found);
    }

    /// <summary>Moves lyrics to where they were heard. Lines not heard yet follow their neighbors.</summary>
    /// <returns>New lyrics, and the new time of every word of the original.</returns>
    public static (Lyrics Lyrics, double[] Times) Retime(Lyrics original, SungWord[] words, IReadOnlyDictionary<int, double> heard)
    {
        var times = words.Select(x => x.Start).ToArray();
        var known = heard.Where(x => x.Key >= 0 && x.Key < words.Length).OrderBy(x => x.Key).ToArray();
        if (known.Length < 5) return (original, times);
        var cues = new List<LyricCue>();
        double previous = double.NegativeInfinity, shift = 0;
        int next = 0;
        for (int c = 0; c < original.Cues.Count; c++)
        {
            var cue = original.Cues[c];
            int first = next;
            while (next < words.Length && words[next].Cue == c) next++;
            if (next > first || c == 0)
                shift = Median(known.OrderBy(x => Math.Abs(x.Key - (first + next - 1) / 2.0)).Take(11).Select(x => x.Value - words[x.Key].Start));
            LyricWord[]? timed = cue.Words?.Select(x => x with { Seconds = Math.Max(0, x.Seconds + shift) }).ToArray();
            double start = cue.Seconds + shift;
            for (int i = first; i < next; i++) times[i] = words[i].Start + shift;
            if (cue.Words is not { Length: > 0 } && next > first)
            {
                // Only line times were published. Use the words that were heard, and fit the rest between them.
                var anchors = known.Where(x => x.Key >= first && x.Key < next && Math.Abs(x.Value - words[x.Key].Start - shift) < 2.2).ToArray();
                if (anchors.Length >= Math.Max(2, (next - first) * .5))
                {
                    for (int i = first; i < next; i++)
                    {
                        var before = anchors.LastOrDefault(x => x.Key <= i, new(-1, 0));
                        var after = anchors.FirstOrDefault(x => x.Key >= i, new(-1, 0));
                        times[i] = before.Key == i ? before.Value
                            : before.Key < 0 ? after.Value - (words[after.Key].Start - words[i].Start)
                            : after.Key < 0 ? before.Value + (words[i].Start - words[before.Key].Start)
                            : before.Value + (after.Value - before.Value) * (words[i].Start - words[before.Key].Start) / Math.Max(.01, words[after.Key].Start - words[before.Key].Start);
                        times[i] = Math.Max(0, Math.Max(times[i], i > first ? times[i - 1] + .04 : previous + .04));
                    }
                    timed = Places(cue.Text, words, times, first, next);
                    start = times[first];
                }
            }
            start = Math.Max(Math.Max(0, start), previous + .02);
            cues.Add(new LyricCue(start, cue.Text, timed));
            previous = start;
        }
        return (Lyrics.From(cues), times);
    }

    private static LyricWord[]? Places(string text, SungWord[] words, double[] times, int first, int end)
    {
        var placed = new LyricWord[end - first];
        int from = 0;
        for (int i = first; i < end; i++)
        {
            int at = text.IndexOf(words[i].Text, from, StringComparison.Ordinal);
            if (at < 0) return null;
            placed[i - first] = new LyricWord(times[i], at, words[i].Text.Length);
            from = at + words[i].Text.Length;
        }
        return placed;
    }

    internal static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(x => x).ToArray();
        return sorted.Length == 0 ? 0 : sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
    }

    internal static bool IsCjk(char c) => c is >= '\u3040' and <= '\u30FF' or >= '\u3400' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7AF';

    private static IEnumerable<string> Units(string text)
    {
        string fold = Fold(text);
        return fold.Length == 0 ? [] : fold.Any(IsCjk) ? fold.Select(c => c.ToString()) : [fold];
    }

    /// <summary>Ignores case, accents and punctuation.</summary>
    private static string Fold(string text) =>
        string.Concat(text.Normalize(NormalizationForm.FormKD).ToLowerInvariant().Where(char.IsLetterOrDigit)).Normalize(NormalizationForm.FormKC);

    private static double Like(string a, string b)
    {
        if (a == b) return 1;
        int longest = Math.Max(a.Length, b.Length);
        if (longest < 4 || Math.Abs(a.Length - b.Length) > longest / 3) return 0;
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int corner = row[0];
            row[0] = i;
            for (int k = 1; k <= b.Length; k++)
            {
                int up = row[k];
                row[k] = Math.Min(Math.Min(up, row[k - 1]) + 1, corner + (a[i - 1] == b[k - 1] ? 0 : 1));
                corner = up;
            }
        }
        return row[b.Length] <= longest / 3 ? .6 : 0;
    }
}

/// <summary>Remembers where each word of a song was heard, on this PC.</summary>
internal static class HeardStore
{
    private static string PathFor(string folder, Lyrics lyrics, double duration)
    {
        string identity = Math.Round(duration).ToString(CultureInfo.InvariantCulture) + "\n"
            + string.Join('\n', lyrics.Cues.Select(c => c.Seconds.ToString("0.00", CultureInfo.InvariantCulture) + c.Text));
        return Path.Combine(folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..32] + ".json");
    }

    public static Dictionary<int, double> Read(string folder, Lyrics lyrics, double duration)
    {
        try
        {
            string path = PathFor(folder, lyrics, duration);
            if (File.Exists(path) && new FileInfo(path).Length < Lyrics.Limit)
                return JsonSerializer.Deserialize<Dictionary<int, double>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return [];
    }

    public static void Write(string folder, Lyrics lyrics, double duration, Dictionary<int, double> heard)
    {
        try
        {
            Directory.CreateDirectory(folder);
            string path = PathFor(folder, lyrics, duration);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(heard.ToDictionary(x => x.Key, x => Math.Round(x.Value, 2))));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

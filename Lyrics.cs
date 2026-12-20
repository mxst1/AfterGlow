using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Afterglow;

internal readonly record struct LyricWord(double Seconds, int Start, int Length);
internal readonly record struct LyricCue(double Seconds, string Text, LyricWord[]? Words = null);
internal sealed class Lyrics
{
    // Bounded parsing. Inline Enhanced LRC timestamps are absolute song times.
    private const string Clock = @"(?<m>[0-9]{1,4}):(?<s>[0-5]?[0-9])(?:[.:](?<f>[0-9]{1,3}))?";
    private static readonly Regex Stamps = new(@"\[" + Clock + @"\]", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
    private static readonly Regex WordStamps = new("<" + Clock + ">", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
    private static readonly Regex Offset = new(@"^\[offset\s*:\s*(?<offset>[+-]?[0-9]{1,7})\s*\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
    public const int Limit = 1_000_000;
    public static readonly Lyrics Empty = new(Array.Empty<LyricCue>());
    public static readonly Lyrics Demo = Parse("""
        [00:00.00]<00:00.00>The <00:00.63>city <00:01.25>turns <00:02.50>to <00:03.13>violet
        [00:05.00]<00:05.00>Blue <00:05.63>light <00:06.25>on <00:06.88>the <00:07.50>avenue
        [00:10.00]<00:10.00>Windows <00:11.25>float <00:12.50>like <00:13.13>little <00:13.75>islands
        [00:15.00]<00:15.00>Every <00:15.63>one <00:16.25>a <00:16.88>different <00:18.13>view
        [00:20.00]<00:20.00>Let <00:20.63>the <00:21.25>whole <00:21.88>night <00:22.50>breathe <00:23.13>in <00:23.75>color
        [00:25.00]<00:25.00>Let <00:25.63>the <00:26.25>traffic <00:27.50>fade <00:28.13>away
        [00:30.00]<00:30.00>Keep <00:30.63>a <00:31.25>little <00:31.88>of <00:32.50>the <00:33.13>afterglow
        [00:35.00]<00:35.00>When <00:35.63>the <00:36.25>sky <00:37.50>goes <00:38.13>gray
        [00:40.00]<00:40.00>Keep <00:40.63>a <00:41.25>little <00:41.88>of <00:42.50>the <00:43.13>afterglow
        [00:45.00]
        """);
    public IReadOnlyList<LyricCue> Cues { get; }
    private Lyrics(IReadOnlyList<LyricCue> cues) => Cues = cues;
    internal static Lyrics From(IReadOnlyList<LyricCue> cues) => new(cues);

    public static Lyrics Load(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > Limit) throw new InvalidDataException("That lyrics file is larger than 1 MB.");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return Parse(reader.ReadToEnd());
    }

    private static double ParseClock(Match match)
    {
        var raw = match.Groups["f"].Value;
        double fraction = raw.Length == 0 ? 0 : int.Parse(raw, CultureInfo.InvariantCulture) / Math.Pow(10, raw.Length);
        return int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture) * 60
             + int.Parse(match.Groups["s"].Value, CultureInfo.InvariantCulture) + fraction;
    }

    public static Lyrics Parse(string content)
    {
        if (content.Length > Limit) throw new InvalidDataException("That lyrics file is larger than 1 MB.");
        var entries = new List<LyricCue>();
        double offsetSeconds = 0;
        using var reader = new StringReader(content);
        for (string? line; (line = reader.ReadLine()) != null;)
        {
            line = line.Trim().TrimStart('\uFEFF');
            var timing = Offset.Match(line);
            if (timing.Success && int.TryParse(timing.Groups["offset"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms))
            {
                // Positive offset displays lyrics earlier; negative offset displays later.
                offsetSeconds = -Math.Clamp(ms, -600_000, 600_000) / 1000.0;
                continue;
            }
            if (!line.StartsWith('[')) continue;
            int index = 0;
            var times = new List<double>(2);
            for (var match = Stamps.Match(line); match.Success && match.Index == index && times.Count < 25; match = match.NextMatch())
            {
                times.Add(ParseClock(match));
                index += match.Length;
            }
            if (times.Count == 0) continue;
            var (text, ranges) = ParseText(line[index..].Trim());
            foreach (var at in times)
            {
                var shifted = ranges is null || at == times[0] ? ranges
                    : ranges.Select(word => word with { Seconds = word.Seconds + at - times[0] }).ToArray();
                entries.Add(new LyricCue(at, text, shifted));
            }
            if (entries.Count > 20_000) throw new InvalidDataException("That lyrics file contains too many timestamps.");
        }
        // Different same-time rows can be translations. Keep first line's exact word timing.
        var merged = entries.OrderBy(x => x.Seconds).GroupBy(x => Align(x.Seconds + offsetSeconds))
            .Select(group =>
            {
                var rows = group.Where(x => x.Text.Length != 0).DistinctBy(x => x.Text).Take(2).ToArray();
                if (rows.Length == 0) return new LyricCue(group.Key, "");
                var words = rows[0].Words?.Select(word => word with { Seconds = Align(word.Seconds + offsetSeconds) }).ToArray();
                return new LyricCue(group.Key, string.Join("\n", rows.Select(x => x.Text)), words);
            }).ToArray();
        return new Lyrics(merged);
    }

    private static double Align(double seconds) => Math.Round(Math.Max(0, seconds), 3);

    private static (string, LyricWord[]?) ParseText(string source)
    {
        var words = new List<LyricWord>();
        var text = new StringBuilder(Math.Min(360, source.Length));
        int read = 0;
        double time = -1;
        for (var tag = WordStamps.Match(source); tag.Success; tag = tag.NextMatch())
        {
            AppendPart(tag.Index);
            read = tag.Index + tag.Length;
            time = ParseClock(tag);
        }
        AppendPart(source.Length);
        return (text.ToString().TrimEnd(), words.Count > 0 ? words.ToArray() : null);

        void AppendPart(int end)
        {
            int start = read;
            if (text.Length == 0) while (start < end && char.IsWhiteSpace(source[start])) start++;
            int original = end - start;
            int keep = Math.Min(original, 360 - text.Length);
            if (keep <= 0) return;
            int position = text.Length;
            text.Append(source, start, keep);
            if (time < 0) return;
            int leading = 0;
            while (leading < keep && char.IsWhiteSpace(source[start + leading])) leading++;
            int trailing = keep;
            while (trailing > leading && char.IsWhiteSpace(source[start + trailing - 1])) trailing--;
            if (trailing > leading)
                words.Add(new LyricWord(time, position + leading, trailing - leading));
        }
    }

    public int ActiveAt(double playback, double adjustment)
    {
        int lo = 0, hi = Cues.Count;
        double target = playback + adjustment;
        while (lo < hi)
        {
            int m = lo + (hi - lo) / 2;
            if (Cues[m].Seconds <= target) lo = m + 1;
            else hi = m;
        }
        return lo - 1;
    }
}


using System;
using System.Collections.Generic;
using System.Linq;

namespace Afterglow;

/// <summary>One sung word. End is when the next one starts, or when this one has plainly finished.</summary>
internal readonly record struct SungWord(string Text, double Start, double End, int Cue);

/// <summary>Lyrics as a single run of words, for scenes that show words rather than lines.</summary>
internal static class WordTrack
{
    /// <remarks>Lines without word timing get an even, length-weighted estimate.</remarks>
    public static SungWord[] From(Lyrics lyrics)
    {
        var starts = new List<(string Text, double At, int Cue)>();
        for (int i = 0; i < lyrics.Cues.Count; i++)
        {
            var cue = lyrics.Cues[i];
            string line = cue.Text.Split('\n')[0]; // A second row is a translation.
            if (string.IsNullOrWhiteSpace(line)) continue;
            double next = i + 1 < lyrics.Cues.Count ? lyrics.Cues[i + 1].Seconds : cue.Seconds + 6;
            if (cue.Words is { Length: > 0 } words) AddTimed(line, words, i);
            else AddEstimated(line, cue.Seconds, next, i);
        }
        var result = new SungWord[starts.Count];
        for (int i = 0; i < result.Length; i++)
        {
            var (text, at, cue) = starts[i];
            double limit = cue + 1 < lyrics.Cues.Count ? lyrics.Cues[cue + 1].Seconds : double.PositiveInfinity;
            double next = i + 1 < result.Length ? starts[i + 1].At : double.PositiveInfinity;
            result[i] = new SungWord(text, at, Math.Max(at + .05, Math.Min(at + 1.6, Math.Min(next, limit))), cue);
        }
        return result;

        void AddTimed(string line, LyricWord[] words, int cue)
        {
            int end = -1;
            foreach (var word in words)
            {
                if (word.Start >= line.Length) break;
                string text = line.Substring(word.Start, Math.Min(word.Length, line.Length - word.Start)).Trim();
                if (text.Length == 0) continue;
                // Syllables of one word arrive without a space between them; show the whole word at its first syllable.
                if (word.Start == end && starts.Count > 0 && !IsCjk(text[0]) && !text.Contains(' '))
                    starts[^1] = (starts[^1].Text + text, starts[^1].At, cue);
                else
                {
                    double at = starts.Count > 0 ? Math.Max(starts[^1].At + .02, word.Seconds) : word.Seconds;
                    starts.Add((text, at, cue));
                }
                end = word.Start + word.Length;
            }
        }

        void AddEstimated(string line, double start, double next, int cue)
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .SelectMany(p => p.Length > 5 && p.Any(IsCjk) ? p.Chunk(4).Select(c => new string(c)) : [p]).ToArray();
            double weight = parts.Sum(p => 2.0 + Math.Min(10, p.Length));
            double span = Math.Min(Math.Max(.3, (next - start) * .86), weight * .068);
            double passed = 0;
            foreach (string part in parts)
            {
                starts.Add((part, start + span * passed / weight, cue));
                passed += 2.0 + Math.Min(10, part.Length);
            }
        }
    }

    private static bool IsCjk(char c) => c is >= '\u3040' and <= '\u30FF' or >= '\u3400' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7AF';
}

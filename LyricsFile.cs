using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Afterglow;

/// <summary>
/// Converts the word-timed "lyricsfile" documents returned by LRCLIB to enhanced LRC.
/// This reads only the small YAML subset LRCLIB emits. Anything unexpected returns null,
/// so callers can fall back to the ordinary line-timed lyrics.
/// </summary>
internal static class LyricsFile
{
    private const long InstrumentalGap = 5000;
    private sealed class Line
    {
        public string? Text;
        public long Start = -1, End = -1;
        public readonly List<(string Text, long Start)> Words = [];
    }

    public static string? ToEnhancedLrc(string? yaml)
    {
        if (string.IsNullOrWhiteSpace(yaml) || yaml.Length > Lyrics.Limit) return null;
        var lines = Read(yaml);
        if (lines is null || lines.Count == 0 || !lines.Exists(x => x.Words.Count > 0)) return null;

        var output = new StringBuilder();
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Text is null || line.Start < 0) return null;
            output.Append('[').Append(Clock(line.Start)).Append(']');
            int read = 0;
            foreach (var (word, start) in line.Words)
            {
                string trimmed = word.Trim();
                if (trimmed.Length == 0) continue;
                int at = line.Text.IndexOf(trimmed, read, StringComparison.Ordinal);
                if (at < 0 || start < 0) return null;
                output.Append(line.Text, read, at - read).Append('<').Append(Clock(start)).Append('>').Append(trimmed);
                read = at + trimmed.Length;
            }
            output.Append(line.Text, read, line.Text.Length - read).Append('\n');
            // Clear the last sung line through a long instrumental break.
            long next = i + 1 < lines.Count ? lines[i + 1].Start : long.MaxValue;
            if (line.End > line.Start && next - line.End > InstrumentalGap)
                output.Append('[').Append(Clock(line.End)).Append("]\n");
        }
        return output.ToString();
    }

    private static List<Line>? Read(string yaml)
    {
        var lines = new List<Line>();
        Line? line = null;
        bool inside = false, words = false;
        string? word = null;
        foreach (var source in yaml.Split('\n'))
        {
            string row = source.TrimEnd('\r', ' ');
            if (row.Length == 0) continue;
            if (!inside) { inside = row == "lines:"; continue; }
            if (row[0] is not (' ' or '-')) break; // The next top-level section.

            int indent = 0;
            while (indent < row.Length && row[indent] == ' ') indent++;
            string body = row[indent..];
            bool item = body.StartsWith("- ", StringComparison.Ordinal);
            if (item) body = body[2..];
            int colon = body.IndexOf(':');
            if (colon <= 0) return null;
            string key = body[..colon], value = body[(colon + 1)..].Trim();

            if (item && indent == 0)
            {
                lines.Add(line = new Line());
                words = false;
                word = null;
            }
            if (line is null) return null;
            if (words && (item && indent > 0 || indent > 2))
            {
                if (item) word = null;
                if (key == "text") { word = Scalar(value); if (word is null) return null; }
                else if (key == "start_ms")
                {
                    if (word is null || !Milliseconds(value, out long start)) return null;
                    line.Words.Add((word, start));
                }
                continue;
            }
            words = false;
            switch (key)
            {
                case "text": line.Text = Scalar(value); if (line.Text is null) return null; break;
                case "start_ms": if (!Milliseconds(value, out line.Start)) return null; break;
                case "end_ms": if (!Milliseconds(value, out line.End)) line.End = -1; break;
                case "words": words = value.Length == 0; break;
            }
        }
        return lines;
    }

    private static bool Milliseconds(string value, out long result) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result < 86_400_000;

    private static string? Scalar(string value)
    {
        if (value.Length == 0) return "";
        if (value[0] is '|' or '>' or '&' or '*' or '!' or '[' or '{') return null;
        if (value[0] == '\'')
            return value.Length >= 2 && value[^1] == '\'' ? value[1..^1].Replace("''", "'") : null;
        if (value[0] != '"') return value;
        if (value.Length < 2 || value[^1] != '"') return null;
        var text = new StringBuilder(value.Length);
        for (int i = 1; i < value.Length - 1; i++)
        {
            if (value[i] != '\\') { text.Append(value[i]); continue; }
            if (++i >= value.Length - 1) return null;
            int digits = value[i] switch { 'x' => 2, 'u' => 4, _ => 0 };
            if (digits > 0)
            {
                if (i + digits >= value.Length - 1 || !int.TryParse(value.AsSpan(i + 1, digits), NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture, out int code)) return null;
                text.Append((char)code);
                i += digits;
                continue;
            }
            switch (value[i])
            {
                case '"' or '\\' or '/': text.Append(value[i]); break;
                case 'n' or 'r' or 't': text.Append(' '); break;
                default: return null;
            }
        }
        return text.ToString();
    }

    private static string Clock(long ms) =>
        string.Create(CultureInfo.InvariantCulture, $"{ms / 60000:00}:{ms / 1000 % 60:00}.{ms % 1000:000}");
}

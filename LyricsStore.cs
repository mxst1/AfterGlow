using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Afterglow;

/// <summary>
/// Remembers the lyrics chosen for each track as plain .lrc files on this PC.
/// The rounded duration is part of the file name, so an edit and an album version stay apart.
/// An empty file means the listener removed the lyrics for that track.
/// </summary>
internal sealed class LyricsStore(string folder)
{
    private const double Tolerance = 2.5;

    /// <returns>Null when nothing is saved, or an empty string when lyrics were removed.</returns>
    public string? Read(string title, string artist, string album, double duration)
    {
        try
        {
            var path = Find(title, artist, album, duration);
            if (path is null || new FileInfo(path).Length > Lyrics.Limit) return null;
            return File.ReadAllText(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Write(string title, string artist, string album, double duration, string lrc)
    {
        try
        {
            Directory.CreateDirectory(folder);
            while (Find(title, artist, album, duration) is string old) File.Delete(old);
            string path = Path.Combine(folder, Key(title, artist, album) + "-"
                + ((long)Math.Round(Math.Max(0, duration))).ToString(CultureInfo.InvariantCulture) + ".lrc");
            File.WriteAllText(path + ".tmp", lrc);
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private string? Find(string title, string artist, string album, double duration)
    {
        if (!Directory.Exists(folder)) return null;
        string? best = null;
        double closest = Tolerance;
        foreach (var path in Directory.EnumerateFiles(folder, Key(title, artist, album) + "-*.lrc"))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (!long.TryParse(name.AsSpan(name.LastIndexOf('-') + 1), NumberStyles.None, CultureInfo.InvariantCulture, out long saved)) continue;
            double difference = Math.Abs(saved - duration);
            if (difference > closest) continue;
            closest = difference;
            best = path;
        }
        return best;
    }

    private static string Key(string title, string artist, string album)
    {
        string identity = string.Join('\n', title.Trim(), artist.Trim(), album.Trim()).ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..32];
    }
}

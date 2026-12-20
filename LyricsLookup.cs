using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Afterglow;

/// <summary>Finds timed lyrics on LRCLIB (https://lrclib.net/docs).</summary>
public static class LyricsLookup
{
    private static readonly HttpClient Client = CreateClient();
    private static readonly TimeSpan RegexLimit = TimeSpan.FromMilliseconds(200);
    // Labels players add to a title without changing the song's timing. Live, remix, acoustic, and
    // similar labels are deliberately absent because those versions need their own lyrics.
    private const string Label = @"(?:(?:[0-9]{4}\s+)?(?:digital\s+)?remaster(?:ed)?\b[^()\[\]]*|feat\b[^()\[\]]*|ft\b[^()\[\]]*|featuring\b[^()\[\]]*|with\s[^()\[\]]*|(?:official\s+)?(?:music\s+|lyrics?\s+|hd\s+)?(?:video|audio|visuali[sz]er)|official|lyrics?|explicit|clean|mono|stereo|(?:mono|stereo)\s+(?:mix|version)|album\s+version|single\s+version|bonus\s+track|hd|hq|4k)";
    private static readonly Regex Bracketed = new(@"\s*[\(\[]\s*" + Label + @"\s*[\)\]]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexLimit);
    private static readonly Regex Dashed = new(@"\s+[-–—]\s+" + Label + @"\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexLimit);
    private static readonly Regex Featuring = new(@"\s+(?:feat\.?|ft\.?|featuring)\s.*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexLimit);
    private static readonly Regex OtherArtists = new(@"\s*(?:,|;|/|\s&\s|\s[x×]\s).*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexLimit);

    /// <summary>LRCLIB requires clients to wait when it asks them to.</summary>
    internal static DateTime PausedUntil { get; set; }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri("https://lrclib.net/"),
            Timeout = TimeSpan.FromSeconds(12),
            // A search returns up to 20 complete records, each holding three copies of its lyrics.
            MaxResponseContentBufferSize = 8 * 1024 * 1024,
        };
        string version = typeof(LyricsLookup).Assembly.GetName().Version?.ToString(2) ?? "1";
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Afterglow/{version} (Windows desktop)");
        return client;
    }

    public static Task<string?> FetchAsync(string title, string artist, string album, TimeSpan duration,
        CancellationToken cancellationToken = default) =>
        FetchAsync(Client, title, artist, album, duration, cancellationToken);

    /// <returns>LRC text, with word timing when LRCLIB has it, or null without a confident match.</returns>
    internal static async Task<string?> FetchAsync(HttpClient client, string title, string artist, string album,
        TimeSpan duration, CancellationToken cancellationToken = default)
    {
        string? found = await FindAsync(client, title, artist, album, duration, cancellationToken).ConfigureAwait(false);
        if (found is not null || title is null) return found;
        // Video sites put "Artist - Song" in the title and a channel name in the artist.
        int split = title.IndexOf(" - ", StringComparison.Ordinal);
        if (split <= 0 || Dashed.IsMatch(title) && title.IndexOf(" - ", split + 3, StringComparison.Ordinal) < 0) return null;
        await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        return await FindAsync(client, CleanTitle(title[(split + 3)..]), title[..split], "", duration, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string?> FindAsync(HttpClient client, string title, string artist, string album,
        TimeSpan duration, CancellationToken cancellationToken)
    {
        title = title?.Trim() ?? "";
        artist = CleanArtist(artist);
        album = album?.Trim() ?? "";
        if (title.Length == 0 || title.Length > 250 || artist.Length > 250)
            return null;
        long seconds = (long)Math.Round(duration.TotalSeconds);
        if (artist.Length > 0 && seconds is > 0 and <= 3600)
        {
            string endpoint = "api/get?track_name=" + Uri.EscapeDataString(title)
                + "&artist_name=" + Uri.EscapeDataString(artist)
                + "&duration=" + seconds.ToString(CultureInfo.InvariantCulture);
            using var exact = await GetPayloadAsync(client, endpoint, cancellationToken).ConfigureAwait(false);
            if (exact is not null && GetSynced(exact.RootElement) is string synced)
                return synced;
            await Task.Delay(250, cancellationToken).ConfigureAwait(false); // LRCLIB asks for spacing.
        }

        string search = "api/search?track_name=" + Uri.EscapeDataString(CleanTitle(title));
        if (artist.Length > 0)
            search += "&artist_name=" + Uri.EscapeDataString(PrimaryArtist(artist));
        using var results = await GetPayloadAsync(client, search, cancellationToken).ConfigureAwait(false);
        if (results is null || results.RootElement.ValueKind != JsonValueKind.Array)
            return null;

        string? best = null;
        double bestScore = double.MaxValue;
        bool ambiguous = false;
        foreach (var row in results.RootElement.EnumerateArray())
        {
            if (!SameTitle(title, Field(row, "trackName"))
                || (artist.Length > 0 && !SameArtist(artist, Field(row, "artistName"))))
                continue;
            double score = 0;
            if (seconds > 0)
            {
                if (!row.TryGetProperty("duration", out var dur)
                    || dur.ValueKind != JsonValueKind.Number || !dur.TryGetDouble(out var value))
                    continue;
                score = Math.Abs(value - seconds);
                if (score > 4)
                    continue;
                if (!HasWords(row)) score += 1;
                if (album.Length > 0 && Fold(album) != Fold(Field(row, "albumName") ?? "")) score += .5;
            }
            else if (artist.Length == 0)
                continue;
            if (score > bestScore || GetSynced(row) is not string synced)
                continue;
            if (score < bestScore)
            {
                bestScore = score;
                best = synced;
                ambiguous = false;
            }
            else if (!string.Equals(best, synced, StringComparison.Ordinal))
                ambiguous = true;
        }
        // Title, artist, and duration together identify the recording, so near-identical community
        // entries are safe to choose between. Without a duration they could be different versions.
        return ambiguous && (seconds <= 0 || artist.Length == 0) ? null : best;
    }

    internal static string CleanTitle(string title)
    {
        string cleaned = Featuring.Replace(Dashed.Replace(Bracketed.Replace(title, ""), ""), "").Trim();
        return cleaned.Length == 0 ? title.Trim() : cleaned;
    }

    private static string CleanArtist(string? artist)
    {
        artist = artist?.Trim() ?? "";
        // YouTube's generated channels are named "Artist - Topic".
        return artist.EndsWith(" - Topic", StringComparison.OrdinalIgnoreCase) ? artist[..^8].TrimEnd() : artist;
    }

    internal static string PrimaryArtist(string artist)
    {
        string first = OtherArtists.Replace(Featuring.Replace(artist, ""), "").Trim();
        return first.Length == 0 ? artist : first;
    }

    private static bool SameTitle(string a, string? b) => b is not null && Fold(CleanTitle(a)) == Fold(CleanTitle(b));
    private static bool SameArtist(string a, string? b) =>
        b is not null && (Fold(a) == Fold(b) || Fold(PrimaryArtist(a)) == Fold(PrimaryArtist(b)));

    /// <summary>Ignore case, punctuation, spacing, and typographic variants.</summary>
    private static string Fold(string text)
    {
        string normal = text.Trim().Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        string letters = string.Concat(normal.Where(c => char.IsLetterOrDigit(c) || char.IsSurrogate(c)
            || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark));
        return letters.Length == 0 ? normal : letters;
    }

    private static string? Field(JsonElement row, string key) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var field)
        && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static bool HasWords(JsonElement row) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty("hasWordSync", out var flag) && flag.ValueKind == JsonValueKind.True;

    private static string? GetSynced(JsonElement row)
    {
        if (HasWords(row) && LyricsFile.ToEnhancedLrc(Field(row, "lyricsfile")) is string words) return words;
        string? lyrics = Field(row, "syncedLyrics");
        return string.IsNullOrWhiteSpace(lyrics) ? null : lyrics;
    }

    private static async Task<JsonDocument?> GetPayloadAsync(HttpClient client, string endpoint, CancellationToken cancellationToken)
    {
        if (DateTime.UtcNow < PausedUntil) throw new HttpRequestException("LRCLIB asked Afterglow to wait.");
        using var response = await client.GetAsync(endpoint, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
        {
            var retry = response.Headers.RetryAfter;
            double wait = retry?.Delta?.TotalSeconds ?? (retry?.Date - DateTimeOffset.UtcNow)?.TotalSeconds ?? 30;
            PausedUntil = DateTime.UtcNow.AddSeconds(Math.Clamp(wait, 1, 3600) * (1 + Random.Shared.NextDouble() * .3));
        }
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}

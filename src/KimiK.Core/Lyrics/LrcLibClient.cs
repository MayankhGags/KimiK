using System.Net;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using KimiK.Core.Models;

namespace KimiK.Core.Lyrics;

public sealed partial class LrcLibClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    [GeneratedRegex(@"\s*[\(\[](?:feat\.?|ft\.?|with|prod\.?|official\s*(?:music\s*)?video|official\s*audio|lyric\s*video|lyrics?|audio|visualizer|remaster(?:ed)?(?:\s*\d{4})?|explicit|clean|radio\s*edit|slowed(?:\s*\+\s*reverb)?|sped\s*up|hq|hd|4k|mv|live(?:\s+at[^\)\]]*)?)[^\)\]]*[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex NoiseParensRegex();

    [GeneratedRegex(@"\s*(?:-\s*(?:remaster(?:ed)?(?:\s*\d{4})?|single\s*version|album\s*version|radio\s*edit)|\|\s*(?:official\s*(?:music\s*)?video|official\s*audio|lyrics?|audio|mv)).*$", RegexOptions.IgnoreCase)]
    private static partial Regex NoiseDashRegex();

    private sealed class LrcLibResponse
    {
        [JsonPropertyName("trackName")]
        public string? TrackName { get; set; }

        [JsonPropertyName("artistName")]
        public string? ArtistName { get; set; }

        [JsonPropertyName("duration")]
        public double Duration { get; set; }

        [JsonPropertyName("instrumental")]
        public bool Instrumental { get; set; }

        [JsonPropertyName("syncedLyrics")]
        public string? SyncedLyrics { get; set; }

        [JsonPropertyName("plainLyrics")]
        public string? PlainLyrics { get; set; }
    }

    private const int MaxResponseBytes = 2_000_000;

    public LrcLibClient(HttpClient? httpClient = null)
    {
        if (httpClient is null)
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("KimiK/1.0.0 (+https://github.com/MayankhGags/KimiK)");
            _ownsHttp = true;
        }
        else
        {
            _http = httpClient;
            _ownsHttp = false;
        }
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }

    public static string CleanTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return string.Empty;

        var s = NoiseParensRegex().Replace(title, string.Empty);
        s = NoiseDashRegex().Replace(s, string.Empty);
        s = s.Replace(" - YouTube Music", string.Empty, StringComparison.OrdinalIgnoreCase);
        return s.Trim();
    }

    public static string CleanArtist(string artist)
    {
        if (string.IsNullOrWhiteSpace(artist))
            return string.Empty;

        // Browser YT Music often emits "Artist - Topic" or "Artist • Album" or "Artist, Featured"
        var s = artist.Replace(" - Topic", string.Empty, StringComparison.OrdinalIgnoreCase);
        int bullet = s.IndexOf('•');
        if (bullet > 0)
            s = s[..bullet];
        int comma = s.IndexOf(',');
        if (comma > 0)
            s = s[..comma];
        return s.Trim();
    }

    public async Task<LyricResult> FetchAsync(TrackInfo track, CancellationToken ct = default)
    {
        if (!track.HasTrack)
            return LyricResult.Empty(LyricStatus.Idle, "Play a track to see synced lyrics");

        string cleanTitle = CleanTitle(track.Title);
        string cleanArtist = CleanArtist(track.Artist);
        if (string.IsNullOrWhiteSpace(cleanTitle))
            cleanTitle = track.Title.Trim();
        if (string.IsNullOrWhiteSpace(cleanArtist))
            cleanArtist = track.Artist.Trim();

        try
        {
            var query = new List<string>
            {
                $"track_name={Uri.EscapeDataString(cleanTitle)}",
                $"artist_name={Uri.EscapeDataString(cleanArtist)}"
            };
            if (!string.IsNullOrWhiteSpace(track.Album))
                query.Add($"album_name={Uri.EscapeDataString(track.Album.Trim())}");
            if (track.Duration.TotalSeconds >= 5)
                query.Add($"duration={(int)Math.Round(track.Duration.TotalSeconds)}");

            var url = "https://lrclib.net/api/get?" + string.Join("&", query);
            using var response = await _http.GetAsync(url, ct);

            if (response.IsSuccessStatusCode)
            {
                var payload = await ReadBoundedJsonAsync<LrcLibResponse>(response, ct);
                var mapped = MapPayload(payload, track.Duration);
                if (mapped.Status == LyricStatus.Synced)
                    return mapped;

                var best = await TryFallbackSearchesAsync(cleanTitle, cleanArtist, track.Artist, track.Duration, ct);
                return best.Status == LyricStatus.Synced ? best : mapped;
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
                return await TryFallbackSearchesAsync(cleanTitle, cleanArtist, track.Artist, track.Duration, ct);

            return LyricResult.Empty(LyricStatus.Error, $"Lyrics service returned HTTP {(int)response.StatusCode}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return LyricResult.Empty(LyricStatus.Error, "Couldn't reach lrclib.net — check your connection");
        }
    }

    private async Task<LyricResult> TryFallbackSearchesAsync(string cleanTitle, string cleanArtist, string originalArtist, TimeSpan duration, CancellationToken ct)
    {
        var found = await SearchFallbackAsync(cleanTitle, cleanArtist, duration, ct);
        if (found.Status == LyricStatus.Synced)
            return found;

        // Retry with full artist string (handles comma names like "Tyler, The Creator")
        string rawArtist = originalArtist.Replace(" - Topic", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        if (!string.IsNullOrWhiteSpace(rawArtist) && !string.Equals(rawArtist, cleanArtist, StringComparison.OrdinalIgnoreCase))
        {
            var retry = await SearchFallbackAsync(cleanTitle, rawArtist, duration, ct);
            if (retry.Status == LyricStatus.Synced)
                return retry;
            if (found.Status == LyricStatus.NotFound || retry.Status == LyricStatus.Error)
                found = retry;
        }

        // YouTube Music video titles often embed "Artist - Song Title"
        int dash = cleanTitle.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 1 && dash + 3 < cleanTitle.Length)
        {
            string left = cleanTitle[..dash].Trim();
            string right = cleanTitle[(dash + 3)..].Trim();
            var swapped = await SearchFallbackAsync(right, left, duration, ct);
            if (swapped.Status == LyricStatus.Synced)
                return swapped;
            if (found.Status == LyricStatus.NotFound || swapped.Status == LyricStatus.Error)
                found = swapped;
        }

        // Final fallback: title-only search ONLY if duration can verify the match (avoids wrong-song lyrics like Cher vs camoufly!)
        bool looksLikeChannel = string.IsNullOrWhiteSpace(cleanArtist) ||
                                originalArtist.Contains("VEVO", StringComparison.OrdinalIgnoreCase) ||
                                originalArtist.Contains("Official", StringComparison.OrdinalIgnoreCase) ||
                                originalArtist.Contains("Records", StringComparison.OrdinalIgnoreCase) ||
                                originalArtist.Contains("YouTube", StringComparison.OrdinalIgnoreCase);
        if (duration.TotalSeconds >= 10 || looksLikeChannel)
        {
            var titleOnly = await SearchFallbackAsync(cleanTitle, string.Empty, duration, ct, minScore: duration.TotalSeconds >= 10 ? 90 : 75);
            if (titleOnly.Status == LyricStatus.Synced)
                return titleOnly;
            if (found.Status == LyricStatus.NotFound && titleOnly.Status == LyricStatus.Error)
                found = titleOnly;
        }

        return found;
    }

    private async Task<LyricResult> SearchFallbackAsync(string cleanTitle, string cleanArtist, TimeSpan duration, CancellationToken ct, double minScore = 50)
    {
        var q = $"{cleanArtist} {cleanTitle}".Trim();
        if (string.IsNullOrEmpty(q))
            return LyricResult.Empty(LyricStatus.NotFound, "No synced lyrics found for this track");

        var url = $"https://lrclib.net/api/search?q={Uri.EscapeDataString(q)}";
        using var response = await _http.GetAsync(url, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return LyricResult.Empty(LyricStatus.NotFound, "No synced lyrics found for this track");
        if (!response.IsSuccessStatusCode)
            return LyricResult.Empty(LyricStatus.Error, $"Lyrics search returned HTTP {(int)response.StatusCode}");

        var items = await ReadBoundedJsonAsync<List<LrcLibResponse>>(response, ct);
        if (items is null || items.Count == 0)
            return LyricResult.Empty(LyricStatus.NotFound, "No synced lyrics found for this track");

        var scored = items
            .Where(item => TitleMatches(item.TrackName, cleanTitle))
            .Select(item => (Item: item, Score: ScoreCandidate(item, cleanTitle, cleanArtist, duration)))
            .OrderByDescending(x => x.Score)
            .FirstOrDefault();

        if (scored.Item is null || scored.Score < minScore)
            return LyricResult.Empty(LyricStatus.NotFound, "No synced lyrics found for this track");

        return MapPayload(scored.Item, duration);
    }

    private static bool TitleMatches(string? candidateTitle, string targetTitle)
    {
        var tTitle = targetTitle.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(tTitle))
            return true;
        var cTitle = CleanTitle(candidateTitle ?? string.Empty).ToLowerInvariant();
        return !string.IsNullOrEmpty(cTitle) && (cTitle == tTitle || cTitle.Contains(tTitle) || tTitle.Contains(cTitle));
    }

    private static async Task<T?> ReadBoundedJsonAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is long len && len > MaxResponseBytes)
            throw new InvalidDataException("Lyrics response exceeded size limit.");

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[16384];
        int total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (total > MaxResponseBytes)
                throw new InvalidDataException("Lyrics response exceeded size limit.");
            ms.Write(buffer, 0, read);
        }
        ms.Position = 0;
        return await System.Text.Json.JsonSerializer.DeserializeAsync<T>(ms, cancellationToken: ct);
    }

    private static double ScoreCandidate(LrcLibResponse candidate, string targetTitle, string targetArtist, TimeSpan targetDuration)
    {
        double score = 0;
        var cTitle = CleanTitle(candidate.TrackName ?? string.Empty).ToLowerInvariant();
        var cArtist = CleanArtist(candidate.ArtistName ?? string.Empty).ToLowerInvariant();
        var tTitle = targetTitle.ToLowerInvariant();
        var tArtist = targetArtist.ToLowerInvariant();

        if (!string.IsNullOrEmpty(tTitle))
        {
            if (cTitle == tTitle) score += 50;
            else if (cTitle.Contains(tTitle) || tTitle.Contains(cTitle)) score += 28;
            else score -= 25;
        }

        if (!string.IsNullOrEmpty(tArtist))
        {
            if (cArtist == tArtist) score += 40;
            else if (cArtist.Contains(tArtist) || tArtist.Contains(cArtist)) score += 22;
            else score -= 20;
        }

        if (targetDuration.TotalSeconds >= 5 && candidate.Duration >= 5)
        {
            double diff = Math.Abs(candidate.Duration - targetDuration.TotalSeconds);
            if (diff <= 2) score += 25;
            else if (diff <= 6) score += 12;
            else if (diff <= 15) score += 2;
            else score -= 20;
        }

        if (!string.IsNullOrWhiteSpace(candidate.SyncedLyrics))
            score += 30;
        else if (candidate.Instrumental)
            score += 5;

        return score;
    }

    private static LyricResult MapPayload(LrcLibResponse? payload, TimeSpan duration)
    {
        if (payload is null)
            return LyricResult.Empty(LyricStatus.NotFound, "No synced lyrics found for this track");

        if (payload.Instrumental)
            return LyricResult.Empty(LyricStatus.Instrumental, "Instrumental track — no lyrics");

        var parsed = LrcParser.Parse(payload.SyncedLyrics, duration);
        if (parsed.Count > 0)
            return new LyricResult(LyricStatus.Synced, parsed, "Synced lyrics loaded", payload.PlainLyrics);

        if (!string.IsNullOrWhiteSpace(payload.PlainLyrics))
            return new LyricResult(
                LyricStatus.UnsyncedOnly,
                Array.Empty<LyricLine>(),
                "No synced lyrics available (plain text only)",
                payload.PlainLyrics);

        return LyricResult.Empty(LyricStatus.NotFound, "No synced lyrics found for this track");
    }
}

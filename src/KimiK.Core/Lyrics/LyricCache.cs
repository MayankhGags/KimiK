using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KimiK.Core.Models;

namespace KimiK.Core.Lyrics;

public sealed class LyricCache
{
    private const int MaxCachedFiles = 500;
    private readonly string _cacheDir;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _negativeTtl;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private sealed record CachedWord(long StartMs, long EndMs, string Text);
    private sealed record CacheEntry(
        DateTimeOffset CachedAtUtc,
        LyricStatus Status,
        string Message,
        string? PlainLyrics,
        List<CachedLine> Lines);

    private sealed record CachedLine(long StartMs, long EndMs, string Text, List<CachedWord>? Words = null);

    public LyricCache(string? cacheDir = null, Func<DateTimeOffset>? clock = null, TimeSpan? negativeTtl = null)
    {
        _cacheDir = cacheDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KimiK",
            "lyric-cache");
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _negativeTtl = negativeTtl ?? TimeSpan.FromHours(12);
    }

    public async Task<LyricResult?> TryGetAsync(string trackKey, CancellationToken ct = default)
    {
        var path = GetPathForKey(trackKey);
        if (!File.Exists(path))
            return null;

        try
        {
            await using var stream = File.OpenRead(path);
            var entry = await JsonSerializer.DeserializeAsync<CacheEntry>(stream, JsonOptions, ct);
            if (entry is null)
                return null;

            bool isNegative = entry.Status is LyricStatus.NotFound or LyricStatus.Error or LyricStatus.UnsyncedOnly;
            if (isNegative && (_clock() - entry.CachedAtUtc) > _negativeTtl)
                return null;

            var lines = new List<LyricLine>(entry.Lines.Count);
            foreach (var l in entry.Lines)
            {
                var start = TimeSpan.FromMilliseconds(l.StartMs);
                var end = TimeSpan.FromMilliseconds(l.EndMs);
                IReadOnlyList<LyricWord> words;
                if (l.Words is { Count: > 0 })
                {
                    var restored = new LyricWord[l.Words.Count];
                    for (int i = 0; i < l.Words.Count; i++)
                    {
                        var cw = l.Words[i];
                        restored[i] = new LyricWord(cw.Text, TimeSpan.FromMilliseconds(cw.StartMs), TimeSpan.FromMilliseconds(cw.EndMs));
                    }
                    words = restored;
                }
                else
                {
                    words = WordTimingEstimator.Estimate(l.Text, start, end);
                }
                lines.Add(new LyricLine(start, end, l.Text, words));
            }

            return new LyricResult(entry.Status, lines, entry.Message, entry.PlainLyrics, FromCache: true);
        }
        catch
        {
            return null;
        }
    }

    public async Task SaveAsync(string trackKey, LyricResult result, CancellationToken ct = default)
    {
        var path = GetPathForKey(trackKey);
        var tempPath = path + ".tmp";
        try
        {
            Directory.CreateDirectory(_cacheDir);
            var entry = new CacheEntry(
                CachedAtUtc: _clock(),
                Status: result.Status,
                Message: result.Message,
                PlainLyrics: result.PlainLyrics,
                Lines: result.Lines.Select(l => new CachedLine(
                    (long)Math.Round(l.Start.TotalMilliseconds),
                    (long)Math.Round(l.End.TotalMilliseconds),
                    l.Text,
                    l.Words.Count > 0
                        ? l.Words.Select(w => new CachedWord(
                            (long)Math.Round(w.Start.TotalMilliseconds),
                            (long)Math.Round(w.End.TotalMilliseconds),
                            w.Text)).ToList()
                        : null)).ToList());

            await using (var stream = File.Create(tempPath))
            {
                await JsonSerializer.SerializeAsync(stream, entry, JsonOptions, ct);
            }
            File.Move(tempPath, path, overwrite: true);
            PruneCacheIfNeeded();
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            // Caching failure should never disrupt playback or display.
        }
    }

    private void PruneCacheIfNeeded()
    {
        try
        {
            var dir = new DirectoryInfo(_cacheDir);
            if (!dir.Exists)
                return;

            // Remove stale temp files left by crashes or cancellations
            foreach (var tmp in dir.EnumerateFiles("*.tmp"))
            {
                if ((_clock() - tmp.LastWriteTimeUtc) > TimeSpan.FromMinutes(10))
                    try { tmp.Delete(); } catch { }
            }

            var files = dir.GetFiles("*.json");
            if (files.Length <= MaxCachedFiles)
                return;

            int toRemove = files.Length - MaxCachedFiles;
            foreach (var old in files.OrderBy(f => f.LastWriteTimeUtc).Take(toRemove))
            {
                try { old.Delete(); } catch { }
            }
        }
        catch { }
    }

    private string GetPathForKey(string trackKey)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(trackKey))).ToLowerInvariant();
        return Path.Combine(_cacheDir, hash + ".json");
    }
}

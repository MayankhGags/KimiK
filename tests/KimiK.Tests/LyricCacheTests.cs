using KimiK.Core.Lyrics;
using KimiK.Core.Models;
using Xunit;

namespace KimiK.Tests;

public class LyricCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kimik_cache_test_" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task SaveAndLoad_RoundTripsSyncedLyrics()
    {
        var cache = new LyricCache(_dir);
        var line = new LyricLine(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), "Hello world",
            WordTimingEstimator.Estimate("Hello world", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)));
        var result = new LyricResult(LyricStatus.Synced, new[] { line }, "Synced", "Hello world");

        await cache.SaveAsync("artist|song|180", result);
        var loaded = await cache.TryGetAsync("artist|song|180");

        Assert.NotNull(loaded);
        Assert.True(loaded!.FromCache);
        Assert.Equal(LyricStatus.Synced, loaded.Status);
        Assert.Single(loaded.Lines);
        Assert.Equal("Hello world", loaded.Lines[0].Text);
    }

    [Fact]
    public async Task SaveAndLoad_PreservesExactEnhancedWordTimings()
    {
        var cache = new LyricCache(_dir);
        var words = new[]
        {
            new LyricWord("I", TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(1300)),
            new LyricWord("stay", TimeSpan.FromMilliseconds(1300), TimeSpan.FromMilliseconds(2450))
        };
        var line = new LyricLine(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(2450), "I stay", words);
        var result = new LyricResult(LyricStatus.Synced, new[] { line }, "Synced");

        await cache.SaveAsync("artist|enhanced|180", result);
        var loaded = await cache.TryGetAsync("artist|enhanced|180");

        Assert.NotNull(loaded);
        Assert.Equal(2, loaded!.Lines[0].Words.Count);
        Assert.Equal(TimeSpan.FromMilliseconds(1300), loaded.Lines[0].Words[1].Start);
        Assert.Equal(TimeSpan.FromMilliseconds(2450), loaded.Lines[0].Words[1].End);
    }

    [Fact]
    public async Task TryGet_ExpiredNegativeResult_ReturnsNull()
    {
        var now = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        var cache = new LyricCache(_dir, () => now, negativeTtl: TimeSpan.FromHours(1));

        await cache.SaveAsync("missing|track|100", LyricResult.Empty(LyricStatus.NotFound, "Not found"));
        Assert.NotNull(await cache.TryGetAsync("missing|track|100"));

        now = now.AddHours(2);
        Assert.Null(await cache.TryGetAsync("missing|track|100"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }
}

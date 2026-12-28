using KimiK.Core.Lyrics;
using KimiK.Core.Models;

namespace KimiK.App.Services;

public sealed class LyricService : IDisposable
{
    private readonly LyricCache _cache = new(negativeTtl: TimeSpan.FromMinutes(30));
    private readonly LrcLibClient _client = new();
    private CancellationTokenSource? _cts;
    private string _activeIdentity = string.Empty;

    public LyricResult CurrentLyrics { get; private set; } =
        LyricResult.Empty(LyricStatus.Idle, "Play a track to see synced lyrics.");

    public event Action<LyricResult>? LyricsChanged;

    public void OnTrackChanged(TrackInfo track)
    {
        if (!track.HasTrack)
        {
            CancelInFlight();
            _activeIdentity = string.Empty;
            Publish(LyricResult.Empty(LyricStatus.Idle, "Play a track to see synced lyrics."));
            return;
        }

        // Key by artist+title so Chrome updating duration from 0s -> real length doesn't cancel/refetch lyrics!
        string identity = $"{track.Artist.Trim().ToLowerInvariant()}|{track.Title.Trim().ToLowerInvariant()}";
        if (identity == _activeIdentity)
            return;

        _activeIdentity = identity;
        CancelInFlight();
        var cts = new CancellationTokenSource();
        _cts = cts;

        _ = LoadLyricsAsync(track, identity, cts);
    }

    private async Task LoadLyricsAsync(TrackInfo track, string cacheKey, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        Publish(LyricResult.Empty(LyricStatus.Loading, "Finding synced lyrics…"));

        try
        {
            var cached = await _cache.TryGetAsync(cacheKey, ct);
            if (ct.IsCancellationRequested)
                return;

            if (cached is not null)
            {
                Publish(cached);
                return;
            }

            var fetched = await _client.FetchAsync(track, ct);
            if (ct.IsCancellationRequested)
                return;

            if (fetched.Status != LyricStatus.Error)
                await _cache.SaveAsync(cacheKey, fetched, ct);

            if (!ct.IsCancellationRequested)
                Publish(fetched);
        }
        catch (OperationCanceledException)
        {
            // Rapid track skip cancelled this request cleanly.
        }
        finally
        {
            if (ReferenceEquals(_cts, cts))
                _cts = null;
            try { cts.Dispose(); } catch { }
        }
    }

    private void Publish(LyricResult result)
    {
        CurrentLyrics = result;
        LyricsChanged?.Invoke(result);
    }

    private void CancelInFlight()
    {
        try { _cts?.Cancel(); } catch { }
    }

    public void Dispose()
    {
        CancelInFlight();
        _client.Dispose();
    }
}

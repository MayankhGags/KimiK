using System.Security.Cryptography;
using KimiK.Core.Models;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace KimiK.App.Services;

public sealed class MediaSessionService : IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private string _lastTrackIdentity = string.Empty; // artist|title (independent of late browser duration!)
    private DateTimeOffset _trackSwitchedUtc = DateTimeOffset.MinValue;
    private byte[]? _cachedCoverBytes;
    private string _cachedCoverHash = string.Empty;
    private string _lastRealCoverHash = string.Empty;
    private string _prevTrackCoverHash = string.Empty;
    private ImageDecoder.ThumbSignature? _lastRealCoverSig;
    private ImageDecoder.ThumbSignature? _prevTrackCoverSig;
    private bool _hasRealCoverForTrack;
    private bool _artAcceptedFromStaleFallback;
    private bool _staleArtConfirmed;
    private volatile bool _mediaPropsDirty = true;
    private volatile bool _refreshPending;
    private DateTimeOffset _monotonicAnchorUtc = DateTimeOffset.UtcNow;
    private TimeSpan _monotonicAnchorPos = TimeSpan.Zero;
    private MediaPlaybackState _lastStatus = MediaPlaybackState.Stopped;
    private CancellationTokenSource? _artRetryCts;
    private bool _disposed;

    public TrackInfo CurrentTrack { get; private set; } = TrackInfo.Empty;
    public event Action<TrackInfo>? TrackChanged;
    public event Action<string>? StatusMessage;

    public async Task InitializeAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += OnCurrentSessionChanged;
            _manager.SessionsChanged += OnSessionsChanged;
            AttachSession(PickBestSession());
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke($"Windows media controls unavailable: {ex.Message}");
        }
    }

    private GlobalSystemMediaTransportControlsSession? PickBestSession()
    {
        if (_manager is null)
            return null;

        var current = _manager.GetCurrentSession();
        if (current is not null)
        {
            var info = current.GetPlaybackInfo();
            if (info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                return current;
        }

        var sessions = _manager.GetSessions();
        var playing = sessions.FirstOrDefault(s =>
            s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);

        return playing ?? current ?? sessions.FirstOrDefault();
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        AttachSession(PickBestSession());
        _ = RefreshAsync();
    }

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        AttachSession(PickBestSession());
        _ = RefreshAsync();
    }

    private void AttachSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (_currentSession == session)
            return;

        if (_currentSession is not null)
        {
            _currentSession.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            _currentSession.PlaybackInfoChanged -= OnSessionChanged;
            _currentSession.TimelinePropertiesChanged -= OnSessionChanged;
        }

        _currentSession = session;

        if (_currentSession is not null)
        {
            _currentSession.MediaPropertiesChanged += OnMediaPropertiesChanged;
            _currentSession.PlaybackInfoChanged += OnSessionChanged;
            _currentSession.TimelinePropertiesChanged += OnSessionChanged;
        }
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        // Always mark media properties dirty so late artwork swaps are NEVER ignored!
        _mediaPropsDirty = true;
        _ = RefreshAsync();
    }

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        _ = RefreshAsync();
    }

    private void ScheduleArtRetries(bool isBrowser)
    {
        try { _artRetryCts?.Cancel(); } catch { }
        var cts = new CancellationTokenSource();
        _artRetryCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                // Players (especially Chrome/YT Music) frequently emit the new song title
                // BEFORE updating the GSMTC thumbnail (0.5s–4s+ lag).
                var delays = isBrowser
                    ? new[] { 450, 750, 1000, 1200, 1400 } // cumulative ~4.8s
                    : new[] { 450, 750, 1000 };            // cumulative ~2.2s

                for (int i = 0; i < delays.Length; i++)
                {
                    await Task.Delay(delays[i], token);
                    if (_disposed || token.IsCancellationRequested)
                        return;

                    // On the final retry, allow accepting same-hash art (handles consecutive tracks from the same album)
                    // while keeping _artAcceptedFromStaleFallback=true so a late real cover still replaces it!
                    if (i == delays.Length - 1)
                        _staleArtConfirmed = true;

                    await RefreshAsync();
                    if (_hasRealCoverForTrack && !_artAcceptedFromStaleFallback)
                        return;
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (ReferenceEquals(_artRetryCts, cts))
                    _artRetryCts = null;
                try { cts.Dispose(); } catch { }
            }
        });
    }

    public async Task RefreshAsync()
    {
        if (_disposed)
            return;

        // Never silently drop MediaPropertiesChanged or art-retry events while a refresh is in flight!
        _refreshPending = true;
        bool acquired;
        try
        {
            acquired = await _refreshLock.WaitAsync(0);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        if (!acquired)
            return;

        try
        {
            while (_refreshPending && !_disposed)
            {
                _refreshPending = false;
                await RefreshOnceAsync();
            }
        }
        finally
        {
            try { _refreshLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task RefreshOnceAsync()
    {
        try
        {
            var session = PickBestSession();
            AttachSession(session);

            if (session is null)
            {
                _lastTrackIdentity = string.Empty;
                _cachedCoverBytes = null;
                _cachedCoverHash = string.Empty;
                _hasRealCoverForTrack = false;
                _artAcceptedFromStaleFallback = false;
                _staleArtConfirmed = false;
                _mediaPropsDirty = false;
                UpdateTrack(TrackInfo.Empty);
                return;
            }

            GlobalSystemMediaTransportControlsSessionMediaProperties? props = null;
            try
            {
                props = await session.TryGetMediaPropertiesAsync();
            }
            catch { }

            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            string sourceAppId = session.SourceAppUserModelId ?? string.Empty;
            bool isBrowser = ImageDecoder.IsBrowserApp(sourceAppId);

            string title = props?.Title ?? string.Empty;
            string artist = props?.Artist ?? string.Empty;
            string album = props?.AlbumTitle ?? string.Empty;

            var status = playback?.PlaybackStatus switch
            {
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => MediaPlaybackState.Playing,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => MediaPlaybackState.Paused,
                _ => MediaPlaybackState.Stopped
            };

            if ((props is null || string.IsNullOrWhiteSpace(title)) && status == MediaPlaybackState.Playing && CurrentTrack.HasTrack)
                return;

            TimeSpan duration = timeline.EndTime - timeline.StartTime;
            if (duration < TimeSpan.Zero)
                duration = TimeSpan.Zero;

            TimeSpan position = timeline.Position - timeline.StartTime;
            if (position < TimeSpan.Zero)
                position = TimeSpan.Zero;
            if (duration > TimeSpan.Zero && position > duration)
                position = duration;

            var lastUpdated = timeline.LastUpdatedTime;
            var nowUtc = DateTimeOffset.UtcNow;
            var rawTimestamp = lastUpdated.Year >= 2000
                ? lastUpdated.ToUniversalTime()
                : nowUtc;

            // Track identity excludes duration so Chrome reporting 0s initially doesn't trigger a false track switch
            string trackIdentity = TrackInfo.BuildIdentityKey(artist, title);
            bool trackSwitched = trackIdentity != _lastTrackIdentity;
            bool statusChanged = status != _lastStatus;

            var rawEstimated = position;
            if (status == MediaPlaybackState.Playing && rawTimestamp <= nowUtc && (nowUtc - rawTimestamp) < TimeSpan.FromMinutes(15))
                rawEstimated = position + (nowUtc - rawTimestamp);
            if (duration > TimeSpan.Zero && rawEstimated > duration)
                rawEstimated = duration;

            if (trackSwitched || statusChanged)
            {
                _monotonicAnchorPos = rawEstimated;
                _monotonicAnchorUtc = nowUtc;
            }
            else if (status == MediaPlaybackState.Playing)
            {
                var currentMonotonic = _monotonicAnchorPos + (nowUtc - _monotonicAnchorUtc);
                double driftSec = (rawEstimated - currentMonotonic).TotalSeconds;
                if (Math.Abs(driftSec) > 1.2)
                {
                    _monotonicAnchorPos = rawEstimated;
                    _monotonicAnchorUtc = nowUtc;
                }
                else
                {
                    _monotonicAnchorPos = currentMonotonic + TimeSpan.FromSeconds(driftSec * 0.2);
                    _monotonicAnchorUtc = nowUtc;
                }
            }
            else
            {
                _monotonicAnchorPos = position;
                _monotonicAnchorUtc = nowUtc;
            }

            _lastStatus = status;
            if (trackSwitched)
            {
                // Preserve the last *real* cover hash across rapid skips (A -> B -> C)
                // so empty placeholder B never blinds stale-art detection on C!
                if (!string.IsNullOrEmpty(_lastRealCoverHash))
                {
                    _prevTrackCoverHash = _lastRealCoverHash;
                    _prevTrackCoverSig = _lastRealCoverSig;
                }
                _lastTrackIdentity = trackIdentity;
                _trackSwitchedUtc = nowUtc;
                _hasRealCoverForTrack = false;
                _artAcceptedFromStaleFallback = false;
                _staleArtConfirmed = false;
                _cachedCoverBytes = null;
                _cachedCoverHash = string.Empty;
                ScheduleArtRetries(isBrowser);
            }

            bool propsDirty = _mediaPropsDirty;
            _mediaPropsDirty = false;
            bool withinWatchWindow = (nowUtc - _trackSwitchedUtc) < (isBrowser ? TimeSpan.FromSeconds(15) : TimeSpan.FromSeconds(6));

            // Re-read thumbnail on track switch, MediaPropertiesChanged, missing art, or bounded watch window
            // (stops polling every 1.5s on same-album tracks once the window elapses; MediaPropertiesChanged still fires!)
            bool shouldFetchArt = trackSwitched ||
                                  propsDirty ||
                                  !_hasRealCoverForTrack ||
                                  (withinWatchWindow && !string.IsNullOrEmpty(_prevTrackCoverHash) && _cachedCoverHash == _prevTrackCoverHash);

            if (shouldFetchArt && props?.Thumbnail is not null)
            {
                var candidate = await ReadThumbnailAsync(props.Thumbnail);
                if (candidate is not null && candidate.Length > 0)
                {
                    string hash = Convert.ToHexString(SHA256.HashData(candidate));
                    // Decode once with SKCodec dimension bounds (prevents decompression-bomb OOM & 3x decode waste!)
                    using var decoded = ImageDecoder.DecodeBoundedBitmap(candidate);
                    if (decoded is not null)
                    {
                        bool isFallbackIcon = ImageDecoder.IsLikelyBrowserFallbackIcon(decoded, sourceAppId);
                        var sig = ImageDecoder.ComputeThumbSignature(decoded);
                        bool matchesPrevExact = _prevTrackCoverHash.Length > 0 && hash == _prevTrackCoverHash;
                        bool matchesPrevVisual = sig.HasValue && _prevTrackCoverSig.HasValue &&
                                                 ImageDecoder.AreSignaturesSimilar(sig.Value, _prevTrackCoverSig.Value);
                        bool isSameAsPrev = matchesPrevExact || matchesPrevVisual;

                        if (isFallbackIcon)
                        {
                            if (!_hasRealCoverForTrack)
                            {
                                _cachedCoverBytes = null;
                                _cachedCoverHash = string.Empty;
                            }
                        }
                        else if (isSameAsPrev && !_staleArtConfirmed)
                        {
                            // Reject stale previous-song artwork while the player finishes swapping in the new cover
                            if (!_hasRealCoverForTrack)
                            {
                                _cachedCoverBytes = null;
                                _cachedCoverHash = string.Empty;
                            }
                        }
                        else
                        {
                            // Center-crop widescreen/pillarboxed browser thumbnails neatly to crisp square cover art
                            var cleaned = isBrowser ? ImageDecoder.NormalizeSquareCoverArt(decoded, candidate) : candidate;
                            if (hash != _cachedCoverHash)
                            {
                                _cachedCoverBytes = cleaned;
                                _cachedCoverHash = hash;
                            }
                            if (!isSameAsPrev)
                            {
                                _lastRealCoverHash = hash;
                                _lastRealCoverSig = sig;
                                _artAcceptedFromStaleFallback = false;
                            }
                            else
                            {
                                // Accepted only after retries confirmed same cover (same-album track or very slow player)
                                _artAcceptedFromStaleFallback = true;
                            }
                            _hasRealCoverForTrack = true;
                        }
                    }
                }
            }

            // Keep previously known non-zero duration if Chrome briefly emits 0s on poll
            if (duration == TimeSpan.Zero && !trackSwitched && CurrentTrack.Duration > TimeSpan.Zero)
                duration = CurrentTrack.Duration;

            var track = new TrackInfo(
                Title: title,
                Artist: artist,
                Album: album,
                Duration: duration,
                Position: _monotonicAnchorPos,
                PositionTimestampUtc: _monotonicAnchorUtc,
                Status: status,
                CoverArtBytes: _cachedCoverBytes,
                SourceAppId: sourceAppId);

            UpdateTrack(track);
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke($"Media read warning: {ex.Message}");
        }
    }

    private void UpdateTrack(TrackInfo track)
    {
        CurrentTrack = track;
        TrackChanged?.Invoke(track);
    }

    private static async Task<byte[]?> ReadThumbnailAsync(IRandomAccessStreamReference? thumbnail)
    {
        if (thumbnail is null)
            return null;

        try
        {
            using var stream = await thumbnail.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > 12_000_000)
                return null;

            using var reader = new DataReader(stream);
            var size = (uint)stream.Size;
            await reader.LoadAsync(size);
            var bytes = new byte[size];
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch
        {
            return null;
        }
    }

    public async Task TogglePlayPauseAsync()
    {
        if (_currentSession is null)
            return;
        try
        {
            await _currentSession.TryTogglePlayPauseAsync();
            await Task.Delay(120);
            await RefreshAsync();
        }
        catch { }
    }

    public async Task SkipNextAsync()
    {
        if (_currentSession is null)
            return;
        try
        {
            await _currentSession.TrySkipNextAsync();
            await Task.Delay(220);
            await RefreshAsync();
        }
        catch { }
    }

    public async Task SkipPreviousAsync()
    {
        if (_currentSession is null)
            return;
        try
        {
            await _currentSession.TrySkipPreviousAsync();
            await Task.Delay(220);
            await RefreshAsync();
        }
        catch { }
    }

    public async Task SeekRelativeAsync(TimeSpan delta)
    {
        if (_currentSession is null)
            return;
        try
        {
            var timeline = _currentSession.GetTimelineProperties();
            var nowPos = CurrentTrack.EstimatePosition(DateTimeOffset.UtcNow);
            var target = nowPos + delta;
            if (target < TimeSpan.Zero)
                target = TimeSpan.Zero;
            if (CurrentTrack.Duration > TimeSpan.Zero && target > CurrentTrack.Duration)
                target = CurrentTrack.Duration;

            var absTarget = timeline.StartTime + target;
            _monotonicAnchorPos = target;
            _monotonicAnchorUtc = DateTimeOffset.UtcNow;
            await _currentSession.TryChangePlaybackPositionAsync(absTarget.Ticks);
            await Task.Delay(100);
            await RefreshAsync();
        }
        catch { }
    }

    public async Task SeekToAsync(TimeSpan target)
    {
        if (_currentSession is null)
            return;
        try
        {
            var timeline = _currentSession.GetTimelineProperties();
            if (target < TimeSpan.Zero)
                target = TimeSpan.Zero;
            if (CurrentTrack.Duration > TimeSpan.Zero && target > CurrentTrack.Duration)
                target = CurrentTrack.Duration;

            var absTarget = timeline.StartTime + target;
            _monotonicAnchorPos = target;
            _monotonicAnchorUtc = DateTimeOffset.UtcNow;
            await _currentSession.TryChangePlaybackPositionAsync(absTarget.Ticks);
            await Task.Delay(80);
            await RefreshAsync();
        }
        catch { }
    }

    public void Dispose()
    {
        _disposed = true;
        _refreshPending = false;
        try { _artRetryCts?.Cancel(); } catch { }
        AttachSession(null);
        if (_manager is not null)
        {
            _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
            _manager.SessionsChanged -= OnSessionsChanged;
        }
        // Intentionally avoid disposing _refreshLock while a background refresh could still be unwinding
    }
}

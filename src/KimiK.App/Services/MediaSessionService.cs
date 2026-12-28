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
    private byte[]? _cachedCoverBytes;
    private string _cachedCoverHash = string.Empty;
    private string _prevTrackCoverHash = string.Empty;
    private bool _hasRealCoverForTrack;
    private bool _staleArtConfirmed;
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

    private static bool IsBrowserSession(string? sourceAppId) =>
        !string.IsNullOrEmpty(sourceAppId) && (
            sourceAppId.Contains("chrome", StringComparison.OrdinalIgnoreCase) ||
            sourceAppId.Contains("msedge", StringComparison.OrdinalIgnoreCase) ||
            sourceAppId.Contains("brave", StringComparison.OrdinalIgnoreCase) ||
            sourceAppId.Contains("opera", StringComparison.OrdinalIgnoreCase) ||
            sourceAppId.Contains("vivaldi", StringComparison.OrdinalIgnoreCase) ||
            sourceAppId.Contains("firefox", StringComparison.OrdinalIgnoreCase));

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
            _currentSession.MediaPropertiesChanged -= OnSessionChanged;
            _currentSession.PlaybackInfoChanged -= OnSessionChanged;
            _currentSession.TimelinePropertiesChanged -= OnSessionChanged;
        }

        _currentSession = session;

        if (_currentSession is not null)
        {
            _currentSession.MediaPropertiesChanged += OnSessionChanged;
            _currentSession.PlaybackInfoChanged += OnSessionChanged;
            _currentSession.TimelinePropertiesChanged += OnSessionChanged;
        }
    }

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        _ = RefreshAsync();
    }

    private void ScheduleBrowserArtRetries()
    {
        try { _artRetryCts?.Cancel(); } catch { }
        var cts = new CancellationTokenSource();
        _artRetryCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                // Chrome/YT Music frequently keeps the old song's art OR Chrome icon for 0.6s–4s after track change
                var delays = new[] { 650, 1200, 1800, 2400 };
                for (int i = 0; i < delays.Length; i++)
                {
                    await Task.Delay(delays[i], token);
                    if (_disposed || token.IsCancellationRequested)
                        return;

                    // On the final retry, allow accepting same-hash art (handles consecutive tracks from the same album!)
                    if (i == delays.Length - 1)
                        _staleArtConfirmed = true;

                    await RefreshAsync();
                    if (_hasRealCoverForTrack)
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

        if (!await _refreshLock.WaitAsync(0))
            return;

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
            bool isBrowser = IsBrowserSession(sourceAppId);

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
            string trackIdentity = $"{artist.Trim().ToLowerInvariant()}|{title.Trim().ToLowerInvariant()}";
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
                _prevTrackCoverHash = _cachedCoverHash;
                _lastTrackIdentity = trackIdentity;
                _hasRealCoverForTrack = false;
                _staleArtConfirmed = false;
                _cachedCoverBytes = null;
                _cachedCoverHash = string.Empty;
                if (isBrowser)
                    ScheduleBrowserArtRetries();
            }

            // Re-read thumbnail while browser hasn't given us verified new album art yet
            bool shouldFetchArt = trackSwitched || !_hasRealCoverForTrack || (isBrowser && props?.Thumbnail is not null && _cachedCoverBytes is null);
            if (shouldFetchArt && props?.Thumbnail is not null)
            {
                var candidate = await ReadThumbnailAsync(props.Thumbnail);
                if (candidate is not null && candidate.Length > 0)
                {
                    string hash = Convert.ToHexString(SHA256.HashData(candidate));
                    bool isFallbackIcon = ImageDecoder.IsLikelyBrowserFallbackIcon(candidate, sourceAppId);
                    bool isStalePrevArt = isBrowser && !_staleArtConfirmed &&
                                          _prevTrackCoverHash.Length > 0 && hash == _prevTrackCoverHash;

                    if (!isFallbackIcon && !isStalePrevArt)
                    {
                        // Center-crop widescreen/pillarboxed YouTube Music thumbnails neatly to crisp square cover art
                        var cleaned = isBrowser ? ImageDecoder.NormalizeSquareCoverArt(candidate) : candidate;
                        if (hash != _cachedCoverHash)
                        {
                            _cachedCoverBytes = cleaned;
                            _cachedCoverHash = hash;
                        }
                        _hasRealCoverForTrack = true;
                    }
                    else if (isBrowser && !_hasRealCoverForTrack)
                    {
                        // Reject Chrome icon or stale previous-song thumbnail until YT Music swaps in the new cover
                        _cachedCoverBytes = null;
                        _cachedCoverHash = string.Empty;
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
        finally
        {
            try { _refreshLock.Release(); } catch (ObjectDisposedException) { }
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
        try { _artRetryCts?.Cancel(); } catch { }
        AttachSession(null);
        if (_manager is not null)
        {
            _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
            _manager.SessionsChanged -= OnSessionsChanged;
        }
        _refreshLock.Dispose();
    }
}

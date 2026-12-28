using KimiK.App.Services;
using KimiK.Core.Models;
using SkiaSharp;

namespace KimiK.App.Rendering;

/// <summary>
/// Shared live vinyl playback state (cover art, 5-sleeve recently played stack,
/// realistic 33 1/3 RPM platter inertia, and pivoting tonearm physics) shared across
/// Desktop Wallpaper windows and the Fullscreen Vinyl Room window.
/// </summary>
public sealed class VinylPlaybackState : IDisposable
{
    private readonly List<SKBitmap> _recentCovers = new();
    private readonly List<string> _recentTrackKeys = new();
    private string _lastTrackKey = string.Empty;
    private byte[]? _lastArtRef;
    private float _lastTime;

    public TrackInfo Track { get; private set; } = TrackInfo.Empty;
    public SKBitmap? CoverBitmap { get; private set; }
    public IReadOnlyList<SKBitmap> RecentCovers => _recentCovers;

    public float SpinAngleDegrees { get; private set; }
    public float AngularVelocity { get; private set; }
    public float TonearmProgress { get; private set; }
    public float TrackProgress { get; private set; }
    public float Pulse { get; private set; }
    public float TimeSeconds { get; private set; }
    public bool IsPlaying { get; private set; }
    public string ActiveLyricLine { get; private set; } = string.Empty;
    public string PreviousLyricLine { get; private set; } = string.Empty;

    public bool IsCoasting
    {
        get
        {
            float targetArm = IsPlaying ? (0.04f + TrackProgress * 0.94f) : 0f;
            return AngularVelocity > 0.6f || MathF.Abs(TonearmProgress - targetArm) > 0.004f;
        }
    }

    public void UpdateTrack(TrackInfo track)
    {
        bool artChanged = !ReferenceEquals(_lastArtRef, track.CoverArtBytes);
        bool keyChanged = track.HasTrack && track.TrackKey != _lastTrackKey;

        if (keyChanged && CoverBitmap is not null && !string.IsNullOrEmpty(_lastTrackKey))
            PushRecentCover(_lastTrackKey, CoverBitmap);

        if (track.HasTrack)
            _lastTrackKey = track.TrackKey;

        Track = track;
        IsPlaying = track.Status == MediaPlaybackState.Playing;

        if (artChanged)
        {
            _lastArtRef = track.CoverArtBytes;
            CoverBitmap?.Dispose();
            CoverBitmap = ImageDecoder.DecodeBitmap(track.CoverArtBytes);
        }
    }

    public void StepFrame(float pulse, float trackProgress, bool isPlaying, string activeLine, string prevLine, float timeSeconds)
    {
        float dt = TextLayoutHelpers.ComputeDeltaSeconds(ref _lastTime, timeSeconds);
        TimeSeconds = timeSeconds;
        Pulse = pulse;
        TrackProgress = Math.Clamp(trackProgress, 0f, 1f);
        IsPlaying = isPlaying;
        ActiveLyricLine = activeLine;
        PreviousLyricLine = prevLine;

        // Realistic 33 1/3 RPM platter inertia (185 deg/s target speed)
        float targetVel = isPlaying ? 185f : 0f;
        AngularVelocity += (targetVel - AngularVelocity) * (1f - MathF.Exp(-dt * (isPlaying ? 3.2f : 2.1f)));
        SpinAngleDegrees = (SpinAngleDegrees + AngularVelocity * dt) % 360f;

        // Smooth pivoting tonearm motion
        float targetArm = isPlaying ? (0.04f + TrackProgress * 0.94f) : 0f;
        TonearmProgress += (targetArm - TonearmProgress) * (1f - MathF.Exp(-dt * 4.5f));
    }

    public void ResetClock() => _lastTime = 0f;

    public VinylRenderState BuildRenderState(AppSettings settings) =>
        new(
            settings.VinylScene,
            settings.VinylFraming,
            settings.GetVinylLyricMode(settings.VinylScene),
            Track,
            CoverBitmap,
            _recentCovers,
            SpinAngleDegrees,
            TonearmProgress,
            TrackProgress,
            IsPlaying,
            ActiveLyricLine,
            PreviousLyricLine,
            settings.AudioReactiveEnabled ? Pulse : 0f,
            TimeSeconds,
            (float)Math.Clamp(settings.CozyWarmth, 0.0, 1.0),
            settings.FilmGrainEnabled,
            settings.DustMotesEnabled);

    private void PushRecentCover(string trackKey, SKBitmap previous)
    {
        try
        {
            int existing = _recentTrackKeys.IndexOf(trackKey);
            if (existing >= 0)
            {
                var moved = _recentCovers[existing];
                _recentCovers.RemoveAt(existing);
                _recentTrackKeys.RemoveAt(existing);
                _recentCovers.Insert(0, moved);
                _recentTrackKeys.Insert(0, trackKey);
                return;
            }

            var info = new SKImageInfo(160, 160, SKColorType.Bgra8888, SKAlphaType.Premul);
            var copy = new SKBitmap(info);
            previous.ScalePixels(copy, SKFilterQuality.Medium);
            _recentCovers.Insert(0, copy);
            _recentTrackKeys.Insert(0, trackKey);
            while (_recentCovers.Count > 5)
            {
                _recentCovers[^1].Dispose();
                _recentCovers.RemoveAt(_recentCovers.Count - 1);
                _recentTrackKeys.RemoveAt(_recentTrackKeys.Count - 1);
            }
        }
        catch { }
    }

    public void Dispose()
    {
        CoverBitmap?.Dispose();
        CoverBitmap = null;
        foreach (var b in _recentCovers)
            b.Dispose();
        _recentCovers.Clear();
        _recentTrackKeys.Clear();
    }
}

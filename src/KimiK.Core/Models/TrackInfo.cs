namespace KimiK.Core.Models;

public enum MediaPlaybackState
{
    Stopped,
    Paused,
    Playing
}

public sealed record TrackInfo(
    string Title,
    string Artist,
    string Album,
    TimeSpan Duration,
    TimeSpan Position,
    DateTimeOffset PositionTimestampUtc,
    MediaPlaybackState Status,
    byte[]? CoverArtBytes,
    string SourceAppId)
{
    public string TrackKey => BuildTrackKey(Artist, Title, Duration);

    public string IdentityKey => BuildIdentityKey(Artist, Title);

    public static string BuildIdentityKey(string artist, string title) =>
        $"{artist.Trim().ToLowerInvariant()}|{title.Trim().ToLowerInvariant()}";

    public static string BuildTrackKey(string artist, string title, TimeSpan duration) =>
        $"{BuildIdentityKey(artist, title)}|{(int)Math.Round(duration.TotalSeconds)}";

    public bool HasTrack => !string.IsNullOrWhiteSpace(Title) || !string.IsNullOrWhiteSpace(Artist);

    /// <summary>Clean artist name for UI &amp; poster display (strips YouTube Music "- Topic" suffix).</summary>
    public string DisplayArtist
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Artist))
                return string.Empty;
            var s = Artist.Replace(" - Topic", string.Empty, StringComparison.OrdinalIgnoreCase);
            return s.Trim();
        }
    }

    public TimeSpan EstimatePosition(DateTimeOffset utcNow)
    {
        if (Status != MediaPlaybackState.Playing)
            return ClampDuration(Position);

        var elapsed = utcNow - PositionTimestampUtc;
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;

        // Avoid runaway interpolation if a player stops emitting updates
        if (elapsed > TimeSpan.FromMinutes(15))
            elapsed = TimeSpan.FromMinutes(15);

        return ClampDuration(Position + elapsed);
    }

    private TimeSpan ClampDuration(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
            return TimeSpan.Zero;
        if (Duration > TimeSpan.Zero && value > Duration)
            return Duration;
        return value;
    }

    public static TrackInfo Empty { get; } = new(
        Title: string.Empty,
        Artist: string.Empty,
        Album: string.Empty,
        Duration: TimeSpan.Zero,
        Position: TimeSpan.Zero,
        PositionTimestampUtc: DateTimeOffset.UtcNow,
        Status: MediaPlaybackState.Stopped,
        CoverArtBytes: null,
        SourceAppId: string.Empty);
}

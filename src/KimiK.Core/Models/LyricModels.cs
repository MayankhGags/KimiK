namespace KimiK.Core.Models;

public sealed record LyricWord(string Text, TimeSpan Start, TimeSpan End);

public sealed record LyricLine(
    TimeSpan Start,
    TimeSpan End,
    string Text,
    IReadOnlyList<LyricWord> Words);

public enum LyricStatus
{
    Idle,
    Loading,
    Synced,
    UnsyncedOnly,
    Instrumental,
    NotFound,
    Error
}

public sealed record LyricResult(
    LyricStatus Status,
    IReadOnlyList<LyricLine> Lines,
    string Message,
    string? PlainLyrics = null,
    bool FromCache = false)
{
    public static LyricResult Empty(LyricStatus status, string message) =>
        new(status, Array.Empty<LyricLine>(), message);
}

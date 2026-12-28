using KimiK.Core.Lyrics;
using KimiK.Core.Models;
using Xunit;

namespace KimiK.Tests;

public class LrcParserTests
{
    [Fact]
    public void Parse_ValidSyncedLrc_ReturnsSortedLinesWithDurations()
    {
        const string lrc = """
            [ar:Test Artist]
            [ti:Test Song]
            [00:12.50]Second line
            [00:05.00]First line
            [00:20.250]Third line
            """;

        var lines = LrcParser.Parse(lrc, TimeSpan.FromSeconds(30));

        Assert.Equal(3, lines.Count);
        Assert.Equal("First line", lines[0].Text);
        Assert.Equal(TimeSpan.FromSeconds(5), lines[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(12.5), lines[0].End);

        Assert.Equal("Second line", lines[1].Text);
        Assert.Equal(TimeSpan.FromSeconds(12.5), lines[1].Start);
        Assert.Equal(TimeSpan.FromSeconds(20.25), lines[1].End);

        Assert.Equal("Third line", lines[2].Text);
        Assert.Equal(TimeSpan.FromSeconds(30), lines[2].End);
    }

    [Fact]
    public void Parse_DuplicateTimestamps_ExpandsIntoMultipleLines()
    {
        const string lrc = "[00:10.00][00:40.00]Chorus line";

        var lines = LrcParser.Parse(lrc, TimeSpan.FromMinutes(1));

        Assert.Equal(2, lines.Count);
        Assert.Equal(TimeSpan.FromSeconds(10), lines[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(40), lines[1].Start);
        Assert.All(lines, l => Assert.Equal("Chorus line", l.Text));
    }

    [Fact]
    public void Parse_BlankOrUnsyncedText_ReturnsEmptyList()
    {
        Assert.Empty(LrcParser.Parse("", TimeSpan.FromMinutes(2)));
        Assert.Empty(LrcParser.Parse("Just plain text\nNo timestamps here", TimeSpan.FromMinutes(2)));
    }

    [Fact]
    public void FindActiveLineIndex_RespectsOffsetAndBoundaries()
    {
        var lines = LrcParser.Parse(
            "[00:05.00]One\n[00:10.00]Two\n[00:15.00]Three",
            TimeSpan.FromSeconds(25));

        Assert.Equal(-1, LrcParser.FindActiveLineIndex(lines, TimeSpan.FromSeconds(4.9)));
        Assert.Equal(0, LrcParser.FindActiveLineIndex(lines, TimeSpan.FromSeconds(5.0)));
        Assert.Equal(1, LrcParser.FindActiveLineIndex(lines, TimeSpan.FromSeconds(10.2)));
        // Positive offset shifts lyrics earlier (as if playback were further ahead)
        Assert.Equal(1, LrcParser.FindActiveLineIndex(lines, TimeSpan.FromSeconds(9.6), offsetMs: 500));
        // Negative offset delays lyrics
        Assert.Equal(0, LrcParser.FindActiveLineIndex(lines, TimeSpan.FromSeconds(10.2), offsetMs: -500));
        Assert.Equal(2, LrcParser.FindActiveLineIndex(lines, TimeSpan.FromSeconds(22.0)));
    }

    [Fact]
    public void Parse_EnhancedInlineWordTags_PreservesExactWordTimings()
    {
        const string lrc = "[00:05.00] <00:05.00>I <00:05.40>can't <00:06.10>lose";
        var lines = LrcParser.Parse(lrc, TimeSpan.FromSeconds(10));

        Assert.Single(lines);
        Assert.Equal("I can't lose", lines[0].Text);
        Assert.Equal(3, lines[0].Words.Count);
        Assert.Equal(TimeSpan.FromSeconds(5.4), lines[0].Words[1].Start);
        Assert.Equal(TimeSpan.FromSeconds(6.1), lines[0].Words[2].Start);
    }

    [Fact]
    public void CleanTitleAndArtist_StripsRemasterFeatAndTopicNoise()
    {
        Assert.Equal("Snooze", LrcLibClient.CleanTitle("Snooze (feat. Justin Bieber) [Official Audio]"));
        Assert.Equal("Blinding Lights", LrcLibClient.CleanTitle("Blinding Lights - Remastered 2023"));
        Assert.Equal("Nightcall", LrcLibClient.CleanTitle("Nightcall | Official Music Video"));
        Assert.Equal("SZA", LrcLibClient.CleanArtist("SZA - Topic"));
        Assert.Equal("SZA", LrcLibClient.CleanArtist("SZA • SOS"));
        Assert.Equal("Travis Scott", LrcLibClient.CleanArtist("Travis Scott, SZA"));
    }

    [Fact]
    public void TrackInfo_BuildTrackKey_MatchesProperty()
    {
        var track = new TrackInfo("Snooze", "SZA", "SOS", TimeSpan.FromSeconds(201.4),
            TimeSpan.Zero, DateTimeOffset.UtcNow, MediaPlaybackState.Playing, null, "test");
        Assert.Equal(TrackInfo.BuildTrackKey("  sza ", "SNOOZE ", TimeSpan.FromSeconds(201.4)), track.TrackKey);
    }

    [Fact]
    public void TrackInfo_DisplayArtist_StripsTopicSuffix()
    {
        var track = new TrackInfo("24 Songs", "Playboi Carti - Topic", "", TimeSpan.FromSeconds(224),
            TimeSpan.Zero, DateTimeOffset.UtcNow, MediaPlaybackState.Playing, null, "chrome");
        Assert.Equal("Playboi Carti", track.DisplayArtist);
    }
}

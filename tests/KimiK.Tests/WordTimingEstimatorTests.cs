using KimiK.Core.Lyrics;
using Xunit;

namespace KimiK.Tests;

public class WordTimingEstimatorTests
{
    [Fact]
    public void Estimate_ContiguousTimingWithinLineBounds()
    {
        var start = TimeSpan.FromSeconds(10);
        var end = TimeSpan.FromSeconds(14);
        var words = WordTimingEstimator.Estimate("I can't lose when I'm with you", start, end);

        Assert.Equal(7, words.Count);
        Assert.Equal(start, words[0].Start);
        Assert.Equal(end, words[^1].End);

        for (int i = 1; i < words.Count; i++)
        {
            Assert.Equal(words[i - 1].End, words[i].Start);
            Assert.True(words[i].End > words[i].Start);
        }
    }

    [Fact]
    public void Estimate_LongerOrPunctuatedWordGetsMoreTime()
    {
        var words = WordTimingEstimator.Estimate("go, extraordinary", TimeSpan.Zero, TimeSpan.FromSeconds(4));

        Assert.Equal(2, words.Count);
        Assert.True((words[1].End - words[1].Start) > (words[0].End - words[0].Start));
    }

    [Fact]
    public void Estimate_EmptyOrWhitespaceLine_ReturnsEmpty()
    {
        Assert.Empty(WordTimingEstimator.Estimate("   ", TimeSpan.Zero, TimeSpan.FromSeconds(2)));
    }
}

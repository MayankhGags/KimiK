using KimiK.Core.Models;

namespace KimiK.Core.Lyrics;

public static class WordTimingEstimator
{
    public static IReadOnlyList<LyricWord> Estimate(string text, TimeSpan start, TimeSpan end)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Array.Empty<LyricWord>();

        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
            return Array.Empty<LyricWord>();

        var totalDuration = end - start;
        if (totalDuration <= TimeSpan.Zero)
            totalDuration = TimeSpan.FromMilliseconds(Math.Max(600, tokens.Length * 320));

        var weights = new double[tokens.Length];
        double weightSum = 0;

        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            double w = Math.Max(1.0, token.Length * 0.72);
            // Slight pause weight for trailing punctuation
            char last = token[^1];
            if (last is ',' or ';' or ':')
                w += 1.4;
            else if (last is '.' or '!' or '?' or '—')
                w += 2.0;

            weights[i] = w;
            weightSum += w;
        }

        var result = new LyricWord[tokens.Length];
        double cursorMs = start.TotalMilliseconds;
        double totalMs = totalDuration.TotalMilliseconds;

        for (int i = 0; i < tokens.Length; i++)
        {
            var wordStart = TimeSpan.FromMilliseconds(cursorMs);
            TimeSpan wordEnd;
            if (i == tokens.Length - 1)
            {
                wordEnd = start + totalDuration;
            }
            else
            {
                double sliceMs = totalMs * (weights[i] / weightSum);
                cursorMs += sliceMs;
                wordEnd = TimeSpan.FromMilliseconds(cursorMs);
            }

            result[i] = new LyricWord(tokens[i], wordStart, wordEnd);
        }

        return result;
    }

    public static int FindActiveWordIndex(IReadOnlyList<LyricWord> words, TimeSpan position)
    {
        if (words.Count == 0)
            return -1;
        if (position < words[0].Start)
            return -1;

        for (int i = 0; i < words.Count; i++)
        {
            if (position < words[i].End)
                return i;
        }

        return words.Count - 1;
    }
}

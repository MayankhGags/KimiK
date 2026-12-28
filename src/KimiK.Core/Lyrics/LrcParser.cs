using System.Globalization;
using System.Text.RegularExpressions;
using KimiK.Core.Models;

namespace KimiK.Core.Lyrics;

public static partial class LrcParser
{
    [GeneratedRegex(@"\[(\d{1,2}):(\d{2})(?:[\.:](\d{1,3}))?\]")]
    private static partial Regex TimestampRegex();

    [GeneratedRegex(@"<(\d{1,2}):(\d{2})(?:[\.:](\d{1,3}))?>\s*([^<]+)")]
    private static partial Regex InlineWordRegex();

    private const int MaxParsedEntries = 2000;

    public static IReadOnlyList<LyricLine> Parse(string? lrcContent, TimeSpan trackDuration)
    {
        if (string.IsNullOrWhiteSpace(lrcContent))
            return Array.Empty<LyricLine>();

        var entries = new List<(TimeSpan Start, string RawText)>();
        var rawLines = lrcContent.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        foreach (var rawLine in rawLines)
        {
            if (entries.Count >= MaxParsedEntries)
                break;

            var matches = TimestampRegex().Matches(rawLine);
            if (matches.Count == 0)
                continue;

            int textStart = matches[^1].Index + matches[^1].Length;
            string text = rawLine[textStart..].Trim();
            if (string.IsNullOrEmpty(text))
                continue;

            foreach (Match match in matches)
            {
                if (entries.Count >= MaxParsedEntries)
                    break;
                var ts = ParseTimestamp(match);
                entries.Add((ts, text));
            }
        }

        if (entries.Count == 0)
            return Array.Empty<LyricLine>();

        entries.Sort((a, b) => a.Start.CompareTo(b.Start));

        var lines = new List<LyricLine>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            var start = entries[i].Start;
            TimeSpan end;
            if (i < entries.Count - 1)
                end = entries[i + 1].Start;
            else if (trackDuration > start)
                end = trackDuration;
            else
                end = start + TimeSpan.FromSeconds(4);

            if (end <= start)
                end = start + TimeSpan.FromMilliseconds(500);

            var rawText = entries[i].RawText;
            var wordMatches = InlineWordRegex().Matches(rawText);

            if (wordMatches.Count > 0)
            {
                // Enhanced LRC: exact word-level timestamps embedded inline
                var words = new List<LyricWord>(wordMatches.Count);
                var plainParts = new List<string>(wordMatches.Count);
                for (int w = 0; w < wordMatches.Count; w++)
                {
                    var wm = wordMatches[w];
                    var wStart = ParseTimestamp(wm);
                    var wEnd = w < wordMatches.Count - 1 ? ParseTimestamp(wordMatches[w + 1]) : end;
                    if (wEnd <= wStart)
                        wEnd = wStart + TimeSpan.FromMilliseconds(180);

                    var wordText = wm.Groups[4].Value.Trim();
                    if (string.IsNullOrEmpty(wordText))
                        continue;

                    // Split multi-word segments inside a single tag evenly
                    var subTokens = wordText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (subTokens.Length == 1)
                    {
                        words.Add(new LyricWord(subTokens[0], wStart, wEnd));
                        plainParts.Add(subTokens[0]);
                    }
                    else
                    {
                        words.AddRange(WordTimingEstimator.Estimate(wordText, wStart, wEnd));
                        plainParts.Add(wordText);
                    }
                }

                string cleanText = string.Join(' ', plainParts);
                if (!string.IsNullOrWhiteSpace(cleanText))
                    lines.Add(new LyricLine(start, end, cleanText, words));
            }
            else
            {
                // Cap single-line singing duration slightly if there is a long instrumental gap before next line
                double gapSec = (end - start).TotalSeconds;
                var singingEnd = gapSec > 9.0
                    ? start + TimeSpan.FromSeconds(Math.Clamp(rawText.Length * 0.085 + 1.8, 3.0, 7.5))
                    : end;
                var words = WordTimingEstimator.Estimate(rawText, start, singingEnd);
                lines.Add(new LyricLine(start, end, rawText, words));
            }
        }

        return lines;
    }

    private static TimeSpan ParseTimestamp(Match match)
    {
        int minutes = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        int seconds = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        int ms = 0;
        if (match.Groups[3].Success)
        {
            var frac = match.Groups[3].Value;
            ms = frac.Length switch
            {
                0 => 0,
                1 => int.Parse(frac, CultureInfo.InvariantCulture) * 100,
                2 => int.Parse(frac, CultureInfo.InvariantCulture) * 10,
                _ => int.Parse(frac[..3], CultureInfo.InvariantCulture)
            };
        }
        return new TimeSpan(0, 0, minutes, seconds, ms);
    }

    public static int FindActiveLineIndex(IReadOnlyList<LyricLine> lines, TimeSpan position, int offsetMs = 0)
    {
        if (lines.Count == 0)
            return -1;

        var adjusted = position + TimeSpan.FromMilliseconds(offsetMs);
        if (adjusted < lines[0].Start)
            return -1;

        int lo = 0;
        int hi = lines.Count - 1;
        int best = 0;

        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (lines[mid].Start <= adjusted)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return best;
    }
}

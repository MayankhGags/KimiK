using SkiaSharp;

namespace KimiK.App.Rendering;

internal static class TextLayoutHelpers
{
    public static float ComputeDeltaSeconds(ref float lastTime, float nowTime)
    {
        float dt = lastTime <= 0f ? 0.016f : Math.Clamp(nowTime - lastTime, 0.001f, 0.1f);
        lastTime = nowTime;
        return dt;
    }

    public static float EaseOutCubic(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        float inv = 1f - t;
        return 1f - inv * inv * inv;
    }

    public static List<string> WrapText(string text, SKPaint paint, float maxWidth)
    {
        var result = new List<string>();
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return result;

        string current = words[0];
        for (int i = 1; i < words.Length; i++)
        {
            string next = current + " " + words[i];
            if (paint.MeasureText(next) <= maxWidth)
                current = next;
            else
            {
                result.Add(current);
                current = words[i];
            }
        }
        result.Add(current);
        return result;
    }

    /// <summary>Wraps text while avoiding single-word orphans on 2-line blocks.</summary>
    public static List<string> WrapBalanced(string text, SKPaint paint, float maxWidth)
    {
        var greedy = WrapText(text, paint, maxWidth);
        if (greedy.Count != 2)
            return greedy;

        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 3)
            return greedy;

        float bestDiff = float.MaxValue;
        List<string> best = greedy;
        for (int split = 1; split < tokens.Length; split++)
        {
            string l1 = string.Join(' ', tokens, 0, split);
            string l2 = string.Join(' ', tokens, split, tokens.Length - split);
            float w1 = paint.MeasureText(l1);
            float w2 = paint.MeasureText(l2);
            if (w1 <= maxWidth && w2 <= maxWidth)
            {
                float diff = MathF.Abs(w1 - w2);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    best = new List<string> { l1, l2 };
                }
            }
        }
        return best;
    }
}

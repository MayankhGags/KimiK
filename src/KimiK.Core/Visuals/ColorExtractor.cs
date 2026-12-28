using KimiK.Core.Models;

namespace KimiK.Core.Visuals;

public static class ColorExtractor
{
    private sealed class Bucket
    {
        public double Weight;
        public double R;
        public double G;
        public double B;

        public RgbColor ToColor()
        {
            if (Weight <= 0)
                return ColorPalette.DefaultTwilight.Primary;
            return new RgbColor(
                (byte)Math.Clamp(Math.Round(R / Weight), 0, 255),
                (byte)Math.Clamp(Math.Round(G / Weight), 0, 255),
                (byte)Math.Clamp(Math.Round(B / Weight), 0, 255));
        }
    }

    /// <summary>Extracts two vibrant, visually distinct colors from RGBA pixel bytes.</summary>
    public static ColorPalette ExtractTwoColors(byte[] rgbaBytes, int width, int height)
    {
        if (rgbaBytes.Length < 4 || width <= 0 || height <= 0)
            return ColorPalette.DefaultTwilight;

        int totalPixels = width * height;
        int stride = Math.Max(1, totalPixels / 2048); // Fast bounded sampling
        var buckets = new Dictionary<int, Bucket>();

        for (int p = 0; p < totalPixels; p += stride)
        {
            int idx = p * 4;
            if (idx + 3 >= rgbaBytes.Length)
                break;

            byte a = rgbaBytes[idx + 3];
            if (a < 128)
                continue;

            byte r = rgbaBytes[idx];
            byte g = rgbaBytes[idx + 1];
            byte b = rgbaBytes[idx + 2];

            // Compute saturation/luminance to prefer rich mid-to-bright glow colors
            int max = Math.Max(r, Math.Max(g, b));
            int min = Math.Min(r, Math.Min(g, b));
            float sat = max == 0 ? 0f : (max - min) / (float)max;
            float lum = max / 255f;

            // Quantize to 4 bits per channel (16 levels)
            int key = ((r >> 4) << 8) | ((g >> 4) << 4) | (b >> 4);
            double weight = 0.25 + sat * 2.2 + (lum > 0.15f && lum < 0.92f ? 0.6 : 0.0);

            if (!buckets.TryGetValue(key, out var bucket))
            {
                bucket = new Bucket();
                buckets[key] = bucket;
            }

            bucket.Weight += weight;
            bucket.R += r * weight;
            bucket.G += g * weight;
            bucket.B += b * weight;
        }

        if (buckets.Count == 0)
            return ColorPalette.DefaultTwilight;

        var ranked = buckets.Values
            .OrderByDescending(b => b.Weight)
            .Select(b => b.ToColor())
            .ToList();

        var primary = EnsureGlowVisibility(ranked[0]);
        RgbColor? secondary = null;

        for (int i = 1; i < ranked.Count; i++)
        {
            var candidate = EnsureGlowVisibility(ranked[i]);
            if (Distance(primary, candidate) >= 65.0)
            {
                secondary = candidate;
                break;
            }
        }

        secondary ??= ranked.Count > 1
            ? EnsureGlowVisibility(ranked[1])
            : ShiftComplementary(primary);

        if (secondary.Value == primary)
            secondary = ShiftComplementary(primary);

        return new ColorPalette(primary, secondary.Value);
    }

    private static RgbColor EnsureGlowVisibility(RgbColor c)
    {
        float max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255f;
        if (max < 0.28f)
        {
            // Gently lift very dark album art colors so the edge glow still reads cleanly
            float lift = max < 0.03f ? 0.35f : 0.55f / max;
            return new RgbColor(
                (byte)Math.Clamp(Math.Round(c.R * lift + 36), 0, 255),
                (byte)Math.Clamp(Math.Round(c.G * lift + 46), 0, 255),
                (byte)Math.Clamp(Math.Round(c.B * lift + 72), 0, 255));
        }
        return c;
    }

    private static RgbColor ShiftComplementary(RgbColor c) =>
        RgbColor.Lerp(c, ColorPalette.DefaultTwilight.Secondary, 0.55f);

    private static double Distance(RgbColor a, RgbColor b)
    {
        double dr = a.R - b.R;
        double dg = a.G - b.G;
        double db = a.B - b.B;
        return Math.Sqrt(dr * dr + dg * dg + db * db);
    }
}

namespace KimiK.Core.Models;

public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    public static RgbColor FromHex(string hex, RgbColor fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return fallback;

        var span = hex.AsSpan().Trim();
        if (span.StartsWith("#"))
            span = span[1..];

        if (span.Length != 6)
            return fallback;

        if (byte.TryParse(span[..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(span[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(span[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return new RgbColor(r, g, b);
        }

        return fallback;
    }

    public static RgbColor Lerp(RgbColor a, RgbColor b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new RgbColor(
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    public float Luminance => (0.2126f * R + 0.7152f * G + 0.0722f * B) / 255f;
}

public sealed record ColorPalette(RgbColor Primary, RgbColor Secondary)
{
    public static ColorPalette DefaultTwilight { get; } =
        new(new RgbColor(0x7C, 0x9B, 0xFF), new RgbColor(0x38, 0xBD, 0xF8));
}

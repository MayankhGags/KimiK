using KimiK.Core.Models;
using KimiK.Core.Visuals;
using SkiaSharp;

namespace KimiK.App.Services;

public static class ImageDecoder
{
    public static (byte[] Rgba, int Width, int Height) DecodeToRgbaThumbnail(byte[]? imageBytes, int maxDimension = 128)
    {
        if (imageBytes is null || imageBytes.Length == 0)
            return (Array.Empty<byte>(), 0, 0);

        try
        {
            using var bitmap = SKBitmap.Decode(imageBytes);
            if (bitmap is null || bitmap.Width <= 0 || bitmap.Height <= 0)
                return (Array.Empty<byte>(), 0, 0);

            int targetW = bitmap.Width;
            int targetH = bitmap.Height;
            if (Math.Max(targetW, targetH) > maxDimension)
            {
                float scale = maxDimension / (float)Math.Max(targetW, targetH);
                targetW = Math.Max(1, (int)Math.Round(targetW * scale));
                targetH = Math.Max(1, (int)Math.Round(targetH * scale));
            }

            var info = new SKImageInfo(targetW, targetH, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            using var resized = new SKBitmap(info);
            if (!bitmap.ScalePixels(resized, SKFilterQuality.Medium))
                return (Array.Empty<byte>(), 0, 0);

            return (resized.Bytes, resized.Width, resized.Height);
        }
        catch
        {
            return (Array.Empty<byte>(), 0, 0);
        }
    }

    /// <summary>
    /// Detects Chrome/Edge/browser fallback app icons emitted transiently by Windows GSMTC
    /// when YouTube Music switches to the next song before real album art finishes loading.
    /// </summary>
    public static bool IsLikelyBrowserFallbackIcon(byte[]? imageBytes, string? sourceAppId)
    {
        if (imageBytes is null || imageBytes.Length == 0)
            return false;

        bool isBrowser = !string.IsNullOrEmpty(sourceAppId) && (
            sourceAppId.Contains("chrome", StringComparison.OrdinalIgnoreCase) ||
            sourceAppId.Contains("msedge", StringComparison.OrdinalIgnoreCase) ||
            sourceAppId.Contains("brave", StringComparison.OrdinalIgnoreCase) ||
            sourceAppId.Contains("opera", StringComparison.OrdinalIgnoreCase) ||
            sourceAppId.Contains("vivaldi", StringComparison.OrdinalIgnoreCase) ||
            sourceAppId.Contains("firefox", StringComparison.OrdinalIgnoreCase));

        try
        {
            using var bmp = SKBitmap.Decode(imageBytes);
            if (bmp is null || bmp.Width <= 0 || bmp.Height <= 0)
                return false;

            // Real album art is opaque in its corners; circular/rounded browser app icons have transparent corners!
            int w = bmp.Width;
            int h = bmp.Height;
            int transparentCorners = 0;
            if (bmp.GetPixel(1, 1).Alpha < 40) transparentCorners++;
            if (bmp.GetPixel(w - 2, 1).Alpha < 40) transparentCorners++;
            if (bmp.GetPixel(1, h - 2).Alpha < 40) transparentCorners++;
            if (bmp.GetPixel(w - 2, h - 2).Alpha < 40) transparentCorners++;

            if (transparentCorners >= 3)
            {
                // Transparent rounded/circular icon — almost certainly a browser/app icon on GSMTC
                if (isBrowser || Math.Max(w, h) <= 300)
                    return true;
            }

            // Secondary signature check specifically for Chrome's circular logo even on a solid white/black square background
            if (isBrowser && Math.Abs(w - h) <= 4 && Math.Max(w, h) <= 512)
            {
                var info = new SKImageInfo(32, 32, SKColorType.Rgba8888, SKAlphaType.Unpremul);
                using var sm = new SKBitmap(info);
                if (bmp.ScalePixels(sm, SKFilterQuality.Low))
                {
                    // Require uniform clear/white outer corners so colorful square album art never false-positives!
                    int clearOrWhiteCorners = 0;
                    foreach (var (cx, cy) in new[] { (1, 1), (30, 1), (1, 30), (30, 30) })
                    {
                        var cc = sm.GetPixel(cx, cy);
                        if (cc.Alpha < 40 || (cc.Red > 240 && cc.Green > 240 && cc.Blue > 240))
                            clearOrWhiteCorners++;
                    }
                    if (clearOrWhiteCorners < 4)
                        return false;

                    int red = 0, green = 0, yellow = 0, blueCenter = 0;
                    for (int y = 0; y < 32; y++)
                    {
                        for (int x = 0; x < 32; x++)
                        {
                            var c = sm.GetPixel(x, y);
                            if (c.Red > 190 && c.Green < 95 && c.Blue < 85)
                                red++;
                            else if (c.Green > 140 && c.Red < 95 && c.Blue < 115)
                                green++;
                            else if (c.Red > 210 && c.Green > 165 && c.Blue < 70)
                                yellow++;
                            else if (x >= 11 && x <= 20 && y >= 11 && y <= 20 && c.Blue > 190 && c.Red < 100 && c.Green > 100)
                                blueCenter++;
                        }
                    }

                    // Chrome logo: white/clear corners + red/green/yellow outer ring + blue center dot
                    if (red >= 24 && green >= 24 && yellow >= 24 && blueCenter >= 12)
                        return true;
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    public static ColorPalette ExtractPaletteFromEncoded(byte[]? imageBytes)
    {
        var (rgba, w, h) = DecodeToRgbaThumbnail(imageBytes, 96);
        return ColorExtractor.ExtractTwoColors(rgba, w, h);
    }

    public static SKBitmap? DecodeBitmap(byte[]? imageBytes)
    {
        if (imageBytes is null || imageBytes.Length == 0)
            return null;
        try
        {
            return SKBitmap.Decode(imageBytes);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Crops widescreen/letterboxed YouTube Music thumbnails (e.g., 16:9 with uniform sidebars)
    /// into a clean square album cover so both the dock sleeve and spinning label look sharp.
    /// </summary>
    public static byte[] NormalizeSquareCoverArt(byte[] imageBytes)
    {
        try
        {
            using var src = SKBitmap.Decode(imageBytes);
            if (src is null || src.Width <= 0 || src.Height <= 0)
                return imageBytes;

            // Already square (within 5%) — return untouched bytes!
            float ratio = src.Width / (float)src.Height;
            if (ratio >= 0.95f && ratio <= 1.05f)
                return imageBytes;

            int side = Math.Min(src.Width, src.Height);
            int cropX = (src.Width - side) / 2;
            int cropY = (src.Height - side) / 2;
            var subset = new SKRectI(cropX, cropY, cropX + side, cropY + side);

            using var cropped = new SKBitmap(side, side, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var c = new SKCanvas(cropped))
            {
                using var p = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
                c.DrawBitmap(src, subset, new SKRect(0, 0, side, side), p);
            }
            using var img = SKImage.FromBitmap(cropped);
            using var data = img.Encode(SKEncodedImageFormat.Png, 95);
            return data is not null ? data.ToArray() : imageBytes;
        }
        catch
        {
            return imageBytes;
        }
    }
}

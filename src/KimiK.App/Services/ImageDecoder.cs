using SkiaSharp;

namespace KimiK.App.Services;

public static class ImageDecoder
{
    public const int MaxImageDimension = 4096;
    public const long MaxImagePixels = 16_777_216; // 16 MP hard cap (~64 MB RGBA max)

    public readonly record struct ThumbSignature(ulong DHash, byte AvgR, byte AvgG, byte AvgB);

    public static bool IsBrowserApp(string? sourceAppId) =>
        !string.IsNullOrEmpty(sourceAppId) && (
            sourceAppId.Contains("chrome", StringComparison.OrdinalIgnoreCase) ||
            sourceAppId.Contains("msedge", StringComparison.OrdinalIgnoreCase) ||
            sourceAppId.Contains("brave", StringComparison.OrdinalIgnoreCase) ||
            sourceAppId.Contains("opera", StringComparison.OrdinalIgnoreCase) ||
            sourceAppId.Contains("vivaldi", StringComparison.OrdinalIgnoreCase) ||
            sourceAppId.Contains("firefox", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Validates encoded image headers via SKCodec BEFORE allocating pixel memory,
    /// preventing OOM decompression bombs from crafted Media Session thumbnails.
    /// </summary>
    public static SKBitmap? DecodeBoundedBitmap(byte[]? imageBytes, int maxDimension = MaxImageDimension, long maxPixels = MaxImagePixels)
    {
        if (imageBytes is null || imageBytes.Length == 0)
            return null;

        try
        {
            using var stream = new SKMemoryStream(imageBytes);
            using var codec = SKCodec.Create(stream);
            if (codec is null)
                return null;

            var srcInfo = codec.Info;
            if (srcInfo.Width <= 0 || srcInfo.Height <= 0 ||
                srcInfo.Width > maxDimension || srcInfo.Height > maxDimension ||
                (long)srcInfo.Width * srcInfo.Height > maxPixels)
            {
                return null;
            }

            var targetInfo = new SKImageInfo(srcInfo.Width, srcInfo.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            var bitmap = new SKBitmap(targetInfo);
            var result = codec.GetPixels(targetInfo, bitmap.GetPixels());
            if (result is not SKCodecResult.Success and not SKCodecResult.IncompleteInput)
            {
                bitmap.Dispose();
                return null;
            }
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Computes a fast 64-bit difference hash + mean RGB signature to detect stale
    /// previous-song artwork even when a browser re-encodes the same image bytes.
    /// </summary>
    public static ThumbSignature? ComputeThumbSignature(SKBitmap? src)
    {
        if (src is null || src.Width <= 0 || src.Height <= 0)
            return null;

        try
        {
            var info = new SKImageInfo(9, 8, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            using var sm = new SKBitmap(info);
            if (!src.ScalePixels(sm, SKFilterQuality.Low))
                return null;

            ulong hash = 0;
            int bit = 0;
            int sumR = 0, sumG = 0, sumB = 0;
            int count = 0;
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    var a = sm.GetPixel(x, y);
                    var b = sm.GetPixel(x + 1, y);
                    int lumaA = a.Red * 299 + a.Green * 587 + a.Blue * 114;
                    int lumaB = b.Red * 299 + b.Green * 587 + b.Blue * 114;
                    if (lumaA > lumaB)
                        hash |= 1UL << bit;
                    bit++;
                    sumR += a.Red;
                    sumG += a.Green;
                    sumB += a.Blue;
                    count++;
                }
            }

            return new ThumbSignature(hash, (byte)(sumR / count), (byte)(sumG / count), (byte)(sumB / count));
        }
        catch
        {
            return null;
        }
    }

    public static bool AreSignaturesSimilar(ThumbSignature a, ThumbSignature b)
    {
        int hamming = System.Numerics.BitOperations.PopCount(a.DHash ^ b.DHash);
        if (hamming > 2)
            return false;
        return Math.Abs(a.AvgR - b.AvgR) <= 6 &&
               Math.Abs(a.AvgG - b.AvgG) <= 6 &&
               Math.Abs(a.AvgB - b.AvgB) <= 6;
    }

    /// <summary>
    /// Detects Chrome/Edge/browser fallback app icons emitted transiently by Windows GSMTC
    /// when YouTube Music switches to the next song before real album art finishes loading.
    /// </summary>
    public static bool IsLikelyBrowserFallbackIcon(SKBitmap? bmp, string? sourceAppId)
    {
        if (bmp is null || bmp.Width <= 0 || bmp.Height <= 0)
            return false;

        bool isBrowser = IsBrowserApp(sourceAppId);

        try
        {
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

    public static SKBitmap? DecodeBitmap(byte[]? imageBytes) => DecodeBoundedBitmap(imageBytes);

    /// <summary>
    /// Crops widescreen/letterboxed YouTube Music thumbnails (e.g., 16:9 with uniform sidebars)
    /// into a clean square album cover so both the dock sleeve and spinning label look sharp.
    /// </summary>
    public static byte[] NormalizeSquareCoverArt(SKBitmap src, byte[] originalBytes)
    {
        try
        {
            if (src.Width <= 0 || src.Height <= 0)
                return originalBytes;

            // Already square (within 5%) — return untouched bytes!
            float ratio = src.Width / (float)src.Height;
            if (ratio >= 0.95f && ratio <= 1.05f)
                return originalBytes;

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
            return data is not null ? data.ToArray() : originalBytes;
        }
        catch
        {
            return originalBytes;
        }
    }
}

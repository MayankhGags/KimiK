using KimiK.Core.Models;
using KimiK.Core.Visuals;
using Xunit;

namespace KimiK.Tests;

public class ColorExtractorTests
{
    [Fact]
    public void ExtractTwoColors_TwoDistinctHalves_ReturnsBothDominantColors()
    {
        // 8x8 RGBA: left half vivid violet, right half bright cyan
        var pixels = new byte[8 * 8 * 4];
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                int i = (y * 8 + x) * 4;
                if (x < 4)
                {
                    pixels[i] = 150; pixels[i + 1] = 60; pixels[i + 2] = 240; pixels[i + 3] = 255;
                }
                else
                {
                    pixels[i] = 30; pixels[i + 1] = 210; pixels[i + 2] = 240; pixels[i + 3] = 255;
                }
            }
        }

        var palette = ColorExtractor.ExtractTwoColors(pixels, 8, 8);

        Assert.NotEqual(palette.Primary, palette.Secondary);
        bool hasViolet = ColorDistance(palette.Primary, new RgbColor(150, 60, 240)) < 40 ||
                         ColorDistance(palette.Secondary, new RgbColor(150, 60, 240)) < 40;
        bool hasCyan = ColorDistance(palette.Primary, new RgbColor(30, 210, 240)) < 40 ||
                       ColorDistance(palette.Secondary, new RgbColor(30, 210, 240)) < 40;
        Assert.True(hasViolet);
        Assert.True(hasCyan);
    }

    [Fact]
    public void ExtractTwoColors_EmptyOrTransparent_ReturnsDefaultTwilight()
    {
        var empty = ColorExtractor.ExtractTwoColors(Array.Empty<byte>(), 0, 0);
        Assert.Equal(ColorPalette.DefaultTwilight, empty);

        var transparent = new byte[4 * 4 * 4];
        Assert.Equal(ColorPalette.DefaultTwilight, ColorExtractor.ExtractTwoColors(transparent, 4, 4));
    }

    private static double ColorDistance(RgbColor a, RgbColor b) =>
        Math.Sqrt(Math.Pow(a.R - b.R, 2) + Math.Pow(a.G - b.G, 2) + Math.Pow(a.B - b.B, 2));
}

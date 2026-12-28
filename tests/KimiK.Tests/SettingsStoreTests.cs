using KimiK.Core.Models;
using KimiK.Core.Storage;
using Xunit;

namespace KimiK.Tests;

public class SettingsStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "kimik_settings_test_" + Guid.NewGuid().ToString("N"), "settings.json");

    [Fact]
    public void Load_WhenMissing_ReturnsCozyVinylDefaults()
    {
        var store = new SettingsStore(_path);
        var settings = store.Load();

        Assert.False(settings.DesktopWallpaperEnabled);
        Assert.True(settings.PauseWhenDesktopCovered);
        Assert.Equal(VinylScene.Hygge, settings.VinylScene);
        Assert.Equal(VinylFraming.Wide, settings.VinylFraming);
        Assert.Equal(0.45, settings.CozyWarmth);
        Assert.True(settings.FilmGrainEnabled);
        Assert.True(settings.DustMotesEnabled);
        Assert.True(settings.AudioReactiveEnabled);
        Assert.Equal(FrameRateMode.Auto, settings.FrameRateMode);
        Assert.Equal(VinylLyricMode.Wall, settings.GetVinylLyricMode(VinylScene.Hygge));
    }

    [Fact]
    public void SaveAndLoad_RoundTripsAllCozyVinylAndWallpaperSettings()
    {
        var store = new SettingsStore(_path);
        var original = new AppSettings
        {
            DesktopWallpaperEnabled = true,
            PauseWhenDesktopCovered = false,
            SelectedMonitorIds = new List<string> { @"\\.\DISPLAY5" },
            VinylScene = VinylScene.Turntable,
            VinylFraming = VinylFraming.Close,
            CozyWarmth = 0.72,
            FilmGrainEnabled = false,
            DustMotesEnabled = false,
            AudioReactiveEnabled = false,
            LyricOffsetMs = -250,
            FrameRateMode = FrameRateMode.Fps144,
            PauseInFullscreen = false,
            StartWithWindows = true
        };
        original.SetVinylLyricMode(VinylScene.Turntable, VinylLyricMode.Subtitles);
        original.SetVinylLyricMode(VinylScene.Hygge, VinylLyricMode.Vellum);

        store.Save(original);
        var loaded = store.Load();

        Assert.True(loaded.DesktopWallpaperEnabled);
        Assert.False(loaded.PauseWhenDesktopCovered);
        Assert.Equal(new[] { @"\\.\DISPLAY5" }, loaded.SelectedMonitorIds);
        Assert.Equal(VinylScene.Turntable, loaded.VinylScene);
        Assert.Equal(VinylFraming.Close, loaded.VinylFraming);
        Assert.Equal(0.72, loaded.CozyWarmth);
        Assert.False(loaded.FilmGrainEnabled);
        Assert.False(loaded.DustMotesEnabled);
        Assert.False(loaded.AudioReactiveEnabled);
        Assert.Equal(-250, loaded.LyricOffsetMs);
        Assert.Equal(FrameRateMode.Fps144, loaded.FrameRateMode);
        Assert.False(loaded.PauseInFullscreen);
        Assert.True(loaded.StartWithWindows);
        Assert.Equal(VinylLyricMode.Subtitles, loaded.GetVinylLyricMode(VinylScene.Turntable));
        Assert.Equal(VinylLyricMode.Vellum, loaded.GetVinylLyricMode(VinylScene.Hygge));
    }

    [Fact]
    public void Load_OutOfRangeAndInvalidEnums_AreClampedAndReset()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, """
            {
              "cozyWarmth": 99.5,
              "lyricOffsetMs": -50000,
              "vinylScene": 999,
              "vinylFraming": -5,
              "frameRateMode": 42
            }
            """);

        var loaded = new SettingsStore(_path).Load();

        Assert.Equal(1.0, loaded.CozyWarmth);
        Assert.Equal(-2500, loaded.LyricOffsetMs);
        Assert.Equal(VinylScene.Hygge, loaded.VinylScene);
        Assert.Equal(VinylFraming.Wide, loaded.VinylFraming);
        Assert.Equal(FrameRateMode.Auto, loaded.FrameRateMode);
    }

    public void Dispose()
    {
        var dir = Path.GetDirectoryName(_path);
        if (dir != null && Directory.Exists(dir))
            Directory.Delete(dir, true);
    }
}

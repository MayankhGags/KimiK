namespace KimiK.Core.Models;

public enum VinylScene
{
    Hygge,
    AfterHours,
    ListeningRoom,
    Turntable
}

public enum VinylFraming
{
    Wide,
    Mid,
    Close
}

public enum VinylLyricMode
{
    Off,
    Wall,
    Vellum,
    Subtitles
}

public enum FrameRateMode
{
    Auto,
    Fps60,
    Fps144
}

public sealed class AppSettings
{
    // Desktop Wallpaper
    public bool DesktopWallpaperEnabled { get; set; } = false;
    public bool PauseWhenDesktopCovered { get; set; } = true;
    public List<string> SelectedMonitorIds { get; set; } = new();

    // Vinyl Room & Cozy Atmosphere
    public VinylScene VinylScene { get; set; } = VinylScene.Hygge;
    public VinylFraming VinylFraming { get; set; } = VinylFraming.Wide;
    public double CozyWarmth { get; set; } = 0.45;       // 0.0 - 1.0 ambient 2700K candle glow/vignette
    public bool FilmGrainEnabled { get; set; } = true;
    public bool DustMotesEnabled { get; set; } = true;
    public bool AudioReactiveEnabled { get; set; } = true;

    // Diegetic Lyrics
    public int LyricOffsetMs { get; set; } = 0;
    public Dictionary<VinylScene, VinylLyricMode> VinylLyricsByScene { get; set; } = new()
    {
        [VinylScene.Hygge] = VinylLyricMode.Wall,
        [VinylScene.AfterHours] = VinylLyricMode.Wall,
        [VinylScene.ListeningRoom] = VinylLyricMode.Wall,
        [VinylScene.Turntable] = VinylLyricMode.Vellum
    };

    public VinylLyricMode GetVinylLyricMode(VinylScene scene) =>
        VinylLyricsByScene.TryGetValue(scene, out var mode) ? mode : VinylLyricMode.Wall;

    public void SetVinylLyricMode(VinylScene scene, VinylLyricMode mode) =>
        VinylLyricsByScene[scene] = mode;

    // System
    public FrameRateMode FrameRateMode { get; set; } = FrameRateMode.Auto;
    public bool PauseInFullscreen { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;

    public AppSettings Clone() => new()
    {
        DesktopWallpaperEnabled = DesktopWallpaperEnabled,
        PauseWhenDesktopCovered = PauseWhenDesktopCovered,
        SelectedMonitorIds = new List<string>(SelectedMonitorIds),
        VinylScene = VinylScene,
        VinylFraming = VinylFraming,
        CozyWarmth = CozyWarmth,
        FilmGrainEnabled = FilmGrainEnabled,
        DustMotesEnabled = DustMotesEnabled,
        AudioReactiveEnabled = AudioReactiveEnabled,
        LyricOffsetMs = LyricOffsetMs,
        VinylLyricsByScene = new Dictionary<VinylScene, VinylLyricMode>(VinylLyricsByScene),
        FrameRateMode = FrameRateMode,
        PauseInFullscreen = PauseInFullscreen,
        StartWithWindows = StartWithWindows
    };
}

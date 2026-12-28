using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using KimiK.App.Rendering;
using KimiK.App.Services;
using KimiK.App.Tray;
using KimiK.App.Windows;
using KimiK.Core.Lyrics;
using KimiK.Core.Models;
using KimiK.Core.Storage;
using KimiK.Core.Visuals;

namespace KimiK.App;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstance;
    private SettingsStore _settingsStore = null!;
    private AppSettings _settings = null!;
    private MediaSessionService _media = null!;
    private WasapiAudioService _audio = null!;
    private LyricService _lyrics = null!;
    private TrayManager _tray = null!;
    private CoverViewWindow _mainWindow = null!;
    private readonly VinylPlaybackState _playback = new();
    private readonly List<NativeWallpaperHost> _wallpaperWindows = new();
    private IReadOnlyList<MonitorInfo> _activeWallpaperMonitors = Array.Empty<MonitorInfo>();

    private DispatcherTimer _idleWatchTimer = null!;
    private DispatcherTimer _pollTimer = null!;
    private DispatcherTimer _saveDebounceTimer = null!;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _renderLoopAttached;

    private bool _fullscreenPaused;
    private bool _desktopCovered;
    private readonly FramePacer _framePacer = new();
    private int _displayRefreshHz = 60;
    private DateTimeOffset _lastVisibilityCheck = DateTimeOffset.MinValue;
    private DateTimeOffset _lastZOrderCheck = DateTimeOffset.MinValue;
    private DateTimeOffset _lastUiRefresh = DateTimeOffset.MinValue;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash(args.Exception);
            System.Windows.MessageBox.Show(
                $"KimiK hit an unexpected error:\n{args.Exception.Message}\n\nSaved to %LOCALAPPDATA%\\KimiK\\crash.log",
                "KimiK Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                LogCrash(ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogCrash(args.Exception);
            args.SetObserved();
        };

        _singleInstance = new Mutex(true, @"Local\KimiK_SingleInstance_Mutex", out bool isNew);
        if (!isNew)
        {
            Shutdown();
            return;
        }

        _settingsStore = new SettingsStore();
        _settings = _settingsStore.Load();

        _media = new MediaSessionService();
        _audio = new WasapiAudioService();
        _lyrics = new LyricService();

        _media.TrackChanged += OnTrackChanged;
        _media.StatusMessage += msg => LogInfo(msg);
        _lyrics.LyricsChanged += _ => Dispatcher.InvokeAsync(() =>
        {
            PushStaticRenderFrame();
            UpdateUiSnapshot();
        });

        _mainWindow = new CoverViewWindow(_settings, _media);
        _mainWindow.SettingsChanged += OnSettingsChanged;

        _tray = new TrayManager(_settings.DesktopWallpaperEnabled, _settings.VinylScene);
        _tray.OpenRequested += ShowMainWindow;
        _tray.ToggleWallpaperRequested += () =>
        {
            _settings.DesktopWallpaperEnabled = !_settings.DesktopWallpaperEnabled;
            _tray.UpdateState(_settings.DesktopWallpaperEnabled, _settings.VinylScene);
            _mainWindow.SyncStateFromTray(_settings.DesktopWallpaperEnabled, _settings.VinylScene);
            ScheduleSaveSettings();
            RebuildWallpaperWindows();
            PushStaticRenderFrame();
            SyncRenderLoopState();
            UpdateUiSnapshot();
        };
        _tray.SceneSelected += scene =>
        {
            _settings.VinylScene = scene;
            _tray.UpdateState(_settings.DesktopWallpaperEnabled, scene);
            _mainWindow.SyncStateFromTray(_settings.DesktopWallpaperEnabled, scene);
            ScheduleSaveSettings();
            PushStaticRenderFrame();
            SyncRenderLoopState();
        };
        _tray.ExitRequested += ExitApp;

        _saveDebounceTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _saveDebounceTimer.Tick += (_, _) =>
        {
            _saveDebounceTimer.Stop();
            _settingsStore.Save(_settings);
        };

        _idleWatchTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _idleWatchTimer.Tick += OnIdleWatchTick;
        _idleWatchTimer.Start();

        _pollTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1.5)
        };
        _pollTimer.Tick += async (_, _) => await _media.RefreshAsync();
        _pollTimer.Start();

        RebuildWallpaperWindows();
        RefreshDisplayRate();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _mainWindow.Show();
        PushStaticRenderFrame();
        await _media.InitializeAsync();
        PushStaticRenderFrame();
        SyncRenderLoopState();
    }

    private void OnSettingsChanged(AppSettings updated)
    {
        bool wallpaperChanged = updated.DesktopWallpaperEnabled != _settings.DesktopWallpaperEnabled;
        bool monitorsChanged = !updated.SelectedMonitorIds.SequenceEqual(_settings.SelectedMonitorIds, StringComparer.OrdinalIgnoreCase);
        bool fpsModeChanged = updated.FrameRateMode != _settings.FrameRateMode;

        _settings = updated;
        _tray.UpdateState(_settings.DesktopWallpaperEnabled, _settings.VinylScene);
        ScheduleSaveSettings();

        if (wallpaperChanged || (monitorsChanged && _settings.DesktopWallpaperEnabled))
        {
            RebuildWallpaperWindows();
            RefreshDisplayRate();
        }
        else if (fpsModeChanged)
        {
            _framePacer.Reset();
        }

        PushStaticRenderFrame();
        SyncRenderLoopState();
        UpdateUiSnapshot();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(() =>
        {
            RefreshDisplayRate();
            if (!_settings.DesktopWallpaperEnabled)
                return;

            // Only rebuild when monitor IDs, positions, or resolutions ACTUALLY changed
            // (Windows 11 Build 26300 fires spurious DisplaySettingsChanged events on shell redraws,
            // and pure 60<->144 Hz switches only need frame-pacer update, NOT HWND recreation!)
            var next = MonitorService.ResolveSelected(_settings.SelectedMonitorIds);
            if (MonitorService.LayoutsEqual(next, _activeWallpaperMonitors))
                return;

            RebuildWallpaperWindows();
            PushStaticRenderFrame();
            SyncRenderLoopState();
        });
    }

    private void RefreshDisplayRate()
    {
        var monitors = _activeWallpaperMonitors.Count > 0
            ? _activeWallpaperMonitors
            : MonitorService.ResolveSelected(_settings.SelectedMonitorIds);
        int nextHz = MonitorService.GetHighestRefreshRateHz(monitors);
        if (nextHz != _displayRefreshHz)
        {
            _displayRefreshHz = nextHz;
            _framePacer.Reset();
        }
        _mainWindow.UpdateDisplayRefreshRate(_displayRefreshHz);
    }

    private void RebuildWallpaperWindows()
    {
        foreach (var wp in _wallpaperWindows)
            wp.Dispose();
        _wallpaperWindows.Clear();
        _activeWallpaperMonitors = Array.Empty<MonitorInfo>();
        _desktopCovered = false;

        if (!_settings.DesktopWallpaperEnabled)
            return;

        _activeWallpaperMonitors = MonitorService.ResolveSelected(_settings.SelectedMonitorIds);
        foreach (var mon in _activeWallpaperMonitors)
            _wallpaperWindows.Add(new NativeWallpaperHost(mon));
    }

    private void OnTrackChanged(TrackInfo track)
    {
        Dispatcher.InvokeAsync(() =>
        {
            _playback.UpdateTrack(track);
            _lyrics.OnTrackChanged(track);
            PushStaticRenderFrame();
            SyncRenderLoopState();
            UpdateUiSnapshot();
        });
    }

    private void ScheduleSaveSettings()
    {
        _saveDebounceTimer.Stop();
        _saveDebounceTimer.Start();
    }

    private bool MainWindowVisible =>
        _mainWindow.IsVisible && _mainWindow.WindowState != WindowState.Minimized;

    private bool WallpaperNeedsFrames =>
        _wallpaperWindows.Count > 0 && !_desktopCovered;

    private bool AnyTransitioning
    {
        get
        {
            if (_playback.IsCoasting)
                return true;
            if (MainWindowVisible && _mainWindow.IsLyricTransitioning)
                return true;
            if (WallpaperNeedsFrames)
            {
                for (int i = 0; i < _wallpaperWindows.Count; i++)
                {
                    if (_wallpaperWindows[i].IsLyricTransitioning)
                        return true;
                }
            }
            return false;
        }
    }

    private bool ShouldRenderNow()
    {
        if (_fullscreenPaused)
            return false;

        bool hasTarget = MainWindowVisible || WallpaperNeedsFrames;
        if (!hasTarget)
            return false;

        bool playing = _media.CurrentTrack.Status == MediaPlaybackState.Playing;
        return playing || AnyTransitioning;
    }

    private void SyncRenderLoopState()
    {
        bool shouldRun = ShouldRenderNow();
        if (shouldRun && !_renderLoopAttached)
        {
            _playback.ResetClock();
            _framePacer.Reset();
            CompositionTarget.Rendering += OnVsyncFrame;
            _renderLoopAttached = true;
        }
        else if (!shouldRun && _renderLoopAttached)
        {
            CompositionTarget.Rendering -= OnVsyncFrame;
            _renderLoopAttached = false;
            if (_audio.IsRunning)
                _audio.Stop();
            PushStaticRenderFrame();
        }
    }

    private void OnIdleWatchTick(object? sender, EventArgs e)
    {
        var nowUtc = DateTimeOffset.UtcNow;
        if ((nowUtc - _lastVisibilityCheck) >= TimeSpan.FromSeconds(1.2))
        {
            _lastVisibilityCheck = nowUtc;
            _fullscreenPaused = _settings.PauseInFullscreen && FullscreenDetector.IsFullscreenGameOrExclusiveAppRunning();
            _desktopCovered = _wallpaperWindows.Count > 0 &&
                              _settings.PauseWhenDesktopCovered &&
                              FullscreenDetector.AreMonitorsCoveredByMaximizedWindows(_activeWallpaperMonitors);
        }

        // Guard against Explorer restarts or shell z-order shifts every 4s
        if (_wallpaperWindows.Count > 0 && (nowUtc - _lastZOrderCheck) >= TimeSpan.FromSeconds(4.0))
        {
            _lastZOrderCheck = nowUtc;
            foreach (var wp in _wallpaperWindows)
                wp.ReassertZOrderIfNeeded();
        }

        SyncRenderLoopState();
        if (!_renderLoopAttached && MainWindowVisible)
            UpdateUiSnapshot();
    }

    private string ResolveCurrentLyric(TimeSpan pos)
    {
        var lyricState = _lyrics.CurrentLyrics;
        if (lyricState.Status != LyricStatus.Synced || lyricState.Lines.Count == 0)
            return string.Empty;

        int idx = LrcParser.FindActiveLineIndex(lyricState.Lines, pos, _settings.LyricOffsetMs);
        return idx < 0 ? string.Empty : lyricState.Lines[idx].Text;
    }

    private void PushStaticRenderFrame()
    {
        var track = _media.CurrentTrack;
        var pos = track.EstimatePosition(DateTimeOffset.UtcNow);
        string activeLine = ResolveCurrentLyric(pos);
        float trackProg = track.Duration > TimeSpan.Zero
            ? (float)Math.Clamp(pos.TotalSeconds / track.Duration.TotalSeconds, 0.0, 1.0)
            : 0f;

        _playback.StepFrame(0f, trackProg, track.Status == MediaPlaybackState.Playing, activeLine, (float)_clock.Elapsed.TotalSeconds);
        var state = _playback.BuildRenderState(_settings);

        if (MainWindowVisible)
            _mainWindow.RenderFrame(state);

        foreach (var wp in _wallpaperWindows)
            wp.RenderFrame(state);
    }

    private void OnVsyncFrame(object? sender, EventArgs e)
    {
        if (!ShouldRenderNow())
        {
            SyncRenderLoopState();
            return;
        }

        double nowSec = _clock.Elapsed.TotalSeconds;
        int targetFps = FramePacer.ResolveTargetFps(_settings.FrameRateMode, _displayRefreshHz);
        if (!_framePacer.ShouldRender(nowSec, targetFps, _displayRefreshHz))
            return;

        float t = (float)nowSec;

        bool wantAudio = _settings.AudioReactiveEnabled && _media.CurrentTrack.Status == MediaPlaybackState.Playing;
        if (wantAudio)
            _audio.EnsureStarted();
        else if (_audio.IsRunning)
            _audio.Stop();

        var nowUtc = DateTimeOffset.UtcNow;
        var track = _media.CurrentTrack;
        var pos = track.EstimatePosition(nowUtc);
        string activeLine = ResolveCurrentLyric(pos);
        float trackProg = track.Duration > TimeSpan.Zero
            ? (float)Math.Clamp(pos.TotalSeconds / track.Duration.TotalSeconds, 0.0, 1.0)
            : 0f;

        _playback.StepFrame(_audio.LatestFrame.Pulse, trackProg, track.Status == MediaPlaybackState.Playing, activeLine, t);
        var state = _playback.BuildRenderState(_settings);

        if (MainWindowVisible)
            _mainWindow.RenderFrame(state);

        if (WallpaperNeedsFrames)
        {
            foreach (var wp in _wallpaperWindows)
                wp.RenderFrame(state);
        }

        if (MainWindowVisible && (nowUtc - _lastUiRefresh) >= TimeSpan.FromMilliseconds(220))
        {
            _lastUiRefresh = nowUtc;
            UpdateUiSnapshot();
        }
    }

    private void UpdateUiSnapshot()
    {
        var track = _media.CurrentTrack;
        var pos = track.EstimatePosition(DateTimeOffset.UtcNow);
        string status = _fullscreenPaused
            ? "Paused · Full-screen"
            : track.Status switch
            {
                MediaPlaybackState.Playing => _settings.DesktopWallpaperEnabled ? "Playing · Wallpaper" : (_audio.IsRunning ? "Playing · Live" : "Playing"),
                MediaPlaybackState.Paused => _settings.DesktopWallpaperEnabled ? "Paused · Wallpaper" : "Paused",
                _ => _settings.DesktopWallpaperEnabled ? "Wallpaper active" : "Waiting for music"
            };

        _mainWindow.UpdateNowPlaying(track, pos, _lyrics.CurrentLyrics, status);
    }

    private void ShowMainWindow()
    {
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
        PushStaticRenderFrame();
        SyncRenderLoopState();
        UpdateUiSnapshot();
    }

    private void ExitApp()
    {
        if (_renderLoopAttached)
        {
            CompositionTarget.Rendering -= OnVsyncFrame;
            _renderLoopAttached = false;
        }
        _idleWatchTimer.Stop();
        _pollTimer.Stop();
        if (_saveDebounceTimer.IsEnabled)
        {
            _saveDebounceTimer.Stop();
            _settingsStore.Save(_settings);
        }
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        foreach (var wp in _wallpaperWindows)
            wp.Dispose();
        _wallpaperWindows.Clear();
        _mainWindow.AllowRealClose = true;
        _mainWindow.Close();
        _playback.Dispose();
        _audio.Dispose();
        _lyrics.Dispose();
        _media.Dispose();
        _tray.Dispose();
        try { _singleInstance?.ReleaseMutex(); } catch { }
        _singleInstance?.Dispose();
        Shutdown();
    }

    private const long MaxLogBytes = 256 * 1024;

    private static void LogInfo(string message) => WriteLogLine($"[{DateTimeOffset.Now:O}] INFO: {message}\n");

    private static void LogCrash(Exception ex) => WriteLogLine($"[{DateTimeOffset.Now:O}] {ex}\n\n");

    private static void WriteLogLine(string line)
    {
        try
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KimiK");
            System.IO.Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, "crash.log");
            var fi = new System.IO.FileInfo(path);
            if (fi.Exists && fi.Length > MaxLogBytes)
            {
                var prev = path + ".1";
                System.IO.File.Move(path, prev, overwrite: true);
            }
            System.IO.File.AppendAllText(path, line);
        }
        catch { }
    }
}

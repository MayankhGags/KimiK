using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using KimiK.App.Rendering;
using KimiK.App.Services;
using KimiK.Core.Models;
using SkiaSharp;

namespace KimiK.App.Windows;

public partial class CoverViewWindow : Window
{
    private static readonly Geometry PlayGeo = Geometry.Parse("M 1.5 0 L 10.5 5.5 L 1.5 11 Z");
    private static readonly Geometry PauseGeo = Geometry.Parse("M 1 0 L 4 0 L 4 11 L 1 11 Z M 7 0 L 10 0 L 10 11 L 7 11 Z");

    private static readonly SolidColorBrush ActiveSegBg = Freeze(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x2E, 0xD6, 0xA6, 0x67)));
    private static readonly SolidColorBrush ActiveSegBorder = Freeze(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x66, 0xD6, 0xA6, 0x67)));
    private static readonly SolidColorBrush ActiveCardBorder = Freeze(new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xD6, 0xA6, 0x67)));
    private static readonly SolidColorBrush IdleCardBorder = Freeze(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x22, 0xF2, 0xEC, 0xE2)));
    private static readonly SolidColorBrush IvoryFg = Freeze(new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF2, 0xEC, 0xE2)));
    private static readonly SolidColorBrush TaupeFg = Freeze(new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA8, 0x9C, 0x8E)));
    private static readonly SolidColorBrush BrassDot = Freeze(new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xD6, 0xA6, 0x67)));
    private static readonly SolidColorBrush AshDot = Freeze(new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x72, 0x68, 0x5D)));

    private static SolidColorBrush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

    private readonly VinylSceneRenderer _renderer = new();
    private readonly List<SKRectI> _dirtyRects = new(16);
    private WriteableBitmap? _backBitmap;
    private SKSurface? _backSurface;
    private SKImageInfo _backInfo;
    private int _backW;
    private int _backH;
    private bool _forceNextFull = true;
    private int _displayHz = 60;
    private readonly MediaSessionService _media;
    private readonly System.Windows.Threading.DispatcherTimer _hudFadeTimer;
    private readonly List<(System.Windows.Controls.CheckBox Box, string MonitorId)> _monitorChecks = new();
    private AppSettings _settings;
    private VinylRenderState? _state;
    private byte[]? _lastArtRef;
    private bool _loading = true;
    private bool _drawerOpen;
    private bool _hudHovered;
    private bool _transportBusy;
    private bool _lastStartWithWindows;
    private TrackInfo _lastTrack = TrackInfo.Empty;
    private TimeSpan _lastPos = TimeSpan.Zero;

    public bool AllowRealClose { get; set; }
    public bool IsLyricTransitioning => _renderer.IsLyricTransitioning;

    public event Action<AppSettings>? SettingsChanged;

    public CoverViewWindow(AppSettings settings, MediaSessionService media)
    {
        _settings = settings.Clone();
        _media = media;
        InitializeComponent();

        // Ensure window never overflows smaller laptop screens (e.g., 1366x768)
        var wa = SystemParameters.WorkArea;
        Width = Math.Min(1220, Math.Max(MinWidth, Math.Round(wa.Width * 0.88)));
        Height = Math.Min(720, Math.Max(MinHeight, Math.Round(wa.Height * 0.88)));

        StateChanged += (_, _) =>
        {
            // Compensate Windows invisible 7px resize overhang when maximized so corners never clip
            if (Content is System.Windows.Controls.Border outer)
                outer.Padding = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        };

        SeekHost.SizeChanged += (_, _) => UpdateProgressWidth();
        CanvasHost.SizeChanged += (_, _) =>
        {
            EnsureBackBuffer();
            if (_state is not null)
                RenderFrame(_state);
        };
        DpiChanged += (_, _) =>
        {
            EnsureBackBuffer();
            if (_state is not null)
                RenderFrame(_state);
        };

        _hudFadeTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(3.0)
        };
        _hudFadeTimer.Tick += (_, _) =>
        {
            if (_drawerOpen || _hudHovered)
                return;
            _hudFadeTimer.Stop();
            AnimateHudOpacity(0.0, 440);
        };

        Closing += (_, e) =>
        {
            if (!AllowRealClose)
            {
                e.Cancel = true;
                Hide();
            }
        };

        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                ShowHudImmediate();
                ResetHudTimer();
            }
            else
            {
                _hudFadeTimer.Stop();
            }
        };

        PopulateControls();
    }

    private void PopulateControls()
    {
        _loading = true;
        SldOffset.Value = _settings.LyricOffsetMs;
        SldWarmth.Value = _settings.CozyWarmth;
        ChkFilmGrain.IsChecked = _settings.FilmGrainEnabled;
        ChkDustMotes.IsChecked = _settings.DustMotesEnabled;
        ChkAudioReactive.IsChecked = _settings.AudioReactiveEnabled;
        ChkWallpaperEnabled.IsChecked = _settings.DesktopWallpaperEnabled;
        ChkPauseCovered.IsChecked = _settings.PauseWhenDesktopCovered;
        ChkPauseFullscreen.IsChecked = _settings.PauseInFullscreen;
        _lastStartWithWindows = StartupService.IsEnabled();
        ChkStartWithWindows.IsChecked = _lastStartWithWindows;

        PanelMonitors.Children.Clear();
        _monitorChecks.Clear();
        var monitors = MonitorService.GetMonitors();
        var activeIds = _settings.SelectedMonitorIds.Count > 0
            ? new HashSet<string>(_settings.SelectedMonitorIds, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(monitors.Where(m => m.IsPrimary).Select(m => m.Id), StringComparer.OrdinalIgnoreCase);

        var toggleStyle = (Style)FindResource("ToggleSwitch");
        foreach (var mon in monitors)
        {
            var cb = new System.Windows.Controls.CheckBox
            {
                Content = mon.DisplayName,
                IsChecked = activeIds.Contains(mon.Id),
                Style = toggleStyle,
                Margin = new Thickness(0, 4, 0, 2)
            };
            cb.Checked += OnControlChanged;
            cb.Unchecked += OnControlChanged;
            PanelMonitors.Children.Add(cb);
            _monitorChecks.Add((cb, mon.Id));
        }

        UpdateLabels();
        HighlightAll();
        _loading = false;
    }

    public void SyncStateFromTray(bool wallpaperEnabled, VinylScene scene)
    {
        _loading = true;
        _settings.DesktopWallpaperEnabled = wallpaperEnabled;
        _settings.VinylScene = scene;
        ChkWallpaperEnabled.IsChecked = wallpaperEnabled;
        HighlightAll();
        _loading = false;
    }

    public void UpdateDisplayRefreshRate(int displayHz)
    {
        _displayHz = displayHz > 0 ? displayHz : 60;
        if (TxtDisplayHz is not null)
            TxtDisplayHz.Text = $"{_displayHz} Hz display";
    }

    public void RenderFrame(VinylRenderState state)
    {
        _state = state;
        if (!EnsureBackBuffer() || _backBitmap is null || _backSurface is null)
            return;

        bool locked = false;
        try
        {
            _backBitmap.Lock();
            locked = true;

            if (_forceNextFull)
            {
                _forceNextFull = false;
                _renderer.Render(_backSurface.Canvas, _backInfo, state);
                _backSurface.Canvas.Flush();
                _backBitmap.AddDirtyRect(new Int32Rect(0, 0, _backW, _backH));
                return;
            }

            _renderer.RenderDirty(_backSurface.Canvas, _backInfo, state, _dirtyRects);
            if (_dirtyRects.Count == 0)
                return;

            _backSurface.Canvas.Flush();
            for (int i = 0; i < _dirtyRects.Count; i++)
            {
                var r = _dirtyRects[i];
                _backBitmap.AddDirtyRect(new Int32Rect(r.Left, r.Top, r.Width, r.Height));
            }
        }
        finally
        {
            if (locked)
                _backBitmap.Unlock();
        }
    }

    private bool EnsureBackBuffer()
    {
        double aw = CanvasHost.ActualWidth;
        double ah = CanvasHost.ActualHeight;
        if (aw < 80 || ah < 80)
            return false;

        double dpiX = 1.0, dpiY = 1.0;
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget is not null)
        {
            var m = src.CompositionTarget.TransformToDevice;
            dpiX = m.M11 > 0 ? m.M11 : 1.0;
            dpiY = m.M22 > 0 ? m.M22 : 1.0;
        }

        int pw = Math.Max(80, (int)Math.Round(aw * dpiX));
        int ph = Math.Max(80, (int)Math.Round(ah * dpiY));
        if (_backBitmap is not null && _backSurface is not null && _backW == pw && _backH == ph)
            return true;

        _backSurface?.Dispose();
        _backSurface = null;
        _backW = pw;
        _backH = ph;
        _backInfo = new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul);
        _backBitmap = new WriteableBitmap(pw, ph, 96.0 * dpiX, 96.0 * dpiY, PixelFormats.Pbgra32, null);
        _backSurface = SKSurface.Create(_backInfo, _backBitmap.BackBuffer, _backBitmap.BackBufferStride);
        CanvasImage.Source = _backBitmap;
        _forceNextFull = true;
        return _backSurface is not null;
    }

    public void UpdateNowPlaying(TrackInfo track, TimeSpan pos, LyricResult lyrics, string statusText)
    {
        _lastTrack = track;
        _lastPos = pos;
        TxtTopStatus.Text = statusText;
        bool isPlaying = track.Status == MediaPlaybackState.Playing;
        DotStatus.Fill = isPlaying ? BrassDot : AshDot;

        TxtTrackTitle.Text = track.HasTrack ? track.Title : "Nothing playing";
        string dispArtist = track.DisplayArtist;
        TxtTrackArtist.Text = track.HasTrack
            ? (string.IsNullOrWhiteSpace(track.Album) ? dispArtist : $"{dispArtist} — {track.Album}")
            : "Play music on YouTube Music or Spotify";

        PlayPauseIcon.Data = isPlaying ? PauseGeo : PlayGeo;
        PlayPauseIcon.Margin = isPlaying ? new Thickness(0) : new Thickness(2, 0, 0, 0);

        TxtLyricStatus.Text = lyrics.Message;
        TxtLyricStatus.Foreground = lyrics.Status == LyricStatus.Synced ? BrassDot : TaupeFg;

        UpdateProgressWidth();

        TxtPos.Text = FormatTime(pos);
        TxtDur.Text = FormatTime(track.Duration);

        if (!ReferenceEquals(_lastArtRef, track.CoverArtBytes))
        {
            _lastArtRef = track.CoverArtBytes;
            ImgCover.Source = LoadBitmapImage(track.CoverArtBytes);
        }
    }

    private void HighlightAll()
    {
        void MarkSeg(System.Windows.Controls.Button btn, bool sel)
        {
            btn.Background = sel ? ActiveSegBg : System.Windows.Media.Brushes.Transparent;
            btn.BorderBrush = sel ? ActiveSegBorder : System.Windows.Media.Brushes.Transparent;
            btn.Foreground = sel ? IvoryFg : TaupeFg;
        }

        void MarkCard(System.Windows.Controls.Button btn, bool sel) =>
            btn.BorderBrush = sel ? ActiveCardBorder : IdleCardBorder;

        MarkSeg(BtnDockHygge, _settings.VinylScene == VinylScene.Hygge);
        MarkSeg(BtnDockNight, _settings.VinylScene == VinylScene.AfterHours);
        MarkSeg(BtnDockRoom, _settings.VinylScene == VinylScene.ListeningRoom);
        MarkSeg(BtnDockDesk, _settings.VinylScene == VinylScene.Turntable);

        MarkCard(CardSceneHygge, _settings.VinylScene == VinylScene.Hygge);
        MarkCard(CardSceneNight, _settings.VinylScene == VinylScene.AfterHours);
        MarkCard(CardSceneRoom, _settings.VinylScene == VinylScene.ListeningRoom);
        MarkCard(CardSceneDesk, _settings.VinylScene == VinylScene.Turntable);

        MarkSeg(BtnFrameWide, _settings.VinylFraming == VinylFraming.Wide);
        MarkSeg(BtnFrameMid, _settings.VinylFraming == VinylFraming.Mid);
        MarkSeg(BtnFrameClose, _settings.VinylFraming == VinylFraming.Close);

        var lm = _settings.GetVinylLyricMode(_settings.VinylScene);
        MarkSeg(BtnLyricWall, lm == VinylLyricMode.Wall);
        MarkSeg(BtnLyricVellum, lm == VinylLyricMode.Vellum);
        MarkSeg(BtnLyricSubs, lm == VinylLyricMode.Subtitles);
        MarkSeg(BtnLyricOff, lm == VinylLyricMode.Off);

        MarkSeg(BtnFpsAuto, _settings.FrameRateMode == FrameRateMode.Auto);
        MarkSeg(BtnFps60, _settings.FrameRateMode == FrameRateMode.Fps60);
        MarkSeg(BtnFps144, _settings.FrameRateMode == FrameRateMode.Fps144);

        BtnDrawerToggle.Foreground = _drawerOpen ? BrassDot : TaupeFg;
    }

    private void UpdateLabels()
    {
        int off = (int)Math.Round(SldOffset.Value);
        TxtOffsetVal.Text = $"{(off >= 0 ? "+" : "")}{off} ms";
        TxtWarmthVal.Text = $"{Math.Round(SldWarmth.Value * 100)}%";
    }

    private void EmitSettings()
    {
        HighlightAll();
        UpdateLabels();
        SettingsChanged?.Invoke(_settings.Clone());
    }

    private void OnControlChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || SldOffset is null || SldWarmth is null || ChkFilmGrain is null ||
            ChkDustMotes is null || ChkAudioReactive is null || ChkWallpaperEnabled is null ||
            ChkPauseCovered is null || ChkPauseFullscreen is null || ChkStartWithWindows is null)
            return;

        _settings.LyricOffsetMs = (int)Math.Round(SldOffset.Value);
        _settings.CozyWarmth = SldWarmth.Value;
        _settings.FilmGrainEnabled = ChkFilmGrain.IsChecked == true;
        _settings.DustMotesEnabled = ChkDustMotes.IsChecked == true;
        _settings.AudioReactiveEnabled = ChkAudioReactive.IsChecked == true;
        _settings.DesktopWallpaperEnabled = ChkWallpaperEnabled.IsChecked == true;
        _settings.PauseWhenDesktopCovered = ChkPauseCovered.IsChecked == true;
        _settings.PauseInFullscreen = ChkPauseFullscreen.IsChecked == true;
        _settings.SelectedMonitorIds = _monitorChecks
            .Where(x => x.Box.IsChecked == true)
            .Select(x => x.MonitorId)
            .ToList();

        bool startWin = ChkStartWithWindows.IsChecked == true;
        if (startWin != _lastStartWithWindows)
        {
            if (StartupService.SetEnabled(startWin))
            {
                _lastStartWithWindows = startWin;
                _settings.StartWithWindows = startWin;
            }
            else
            {
                _loading = true;
                ChkStartWithWindows.IsChecked = _lastStartWithWindows;
                _loading = false;
                TxtTopStatus.Text = "Could not update startup setting";
            }
        }

        EmitSettings();
    }

    private void OnSceneClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag && Enum.TryParse<VinylScene>(tag, out var scene))
        {
            _settings.VinylScene = scene;
            EmitSettings();
        }
    }

    private void OnFramingClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag && Enum.TryParse<VinylFraming>(tag, out var framing))
        {
            _settings.VinylFraming = framing;
            EmitSettings();
        }
    }

    private void OnVinylLyricClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag && Enum.TryParse<VinylLyricMode>(tag, out var lm))
        {
            _settings.SetVinylLyricMode(_settings.VinylScene, lm);
            EmitSettings();
        }
    }

    private void OnFrameRateClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag && Enum.TryParse<FrameRateMode>(tag, out var mode))
        {
            _settings.FrameRateMode = mode;
            EmitSettings();
        }
    }

    private void OnNudgeOffset(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag && int.TryParse(tag, out int delta))
        {
            int next = delta == 0 ? 0 : Math.Clamp(_settings.LyricOffsetMs + delta, -2500, 2500);
            _settings.LyricOffsetMs = next;
            _loading = true;
            SldOffset.Value = next;
            _loading = false;
            EmitSettings();
        }
    }

    private void OnToggleDrawer(object sender, RoutedEventArgs e) => SetDrawerOpen(!_drawerOpen);

    private void SetDrawerOpen(bool open)
    {
        _drawerOpen = open;
        HighlightAll();

        if (open)
        {
            StudioDrawer.Visibility = Visibility.Visible;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            StudioDrawer.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            DrawerSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
            ShowHudImmediate();
            _hudFadeTimer.Stop();
        }
        else
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fade = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease };
            fade.Completed += (_, _) =>
            {
                if (!_drawerOpen)
                    StudioDrawer.Visibility = Visibility.Collapsed;
            };
            StudioDrawer.BeginAnimation(OpacityProperty, fade);
            DrawerSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(20.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
            ResetHudTimer();
        }
    }

    private void UpdateProgressWidth()
    {
        if (_lastTrack.Duration > TimeSpan.Zero && SeekHost.ActualWidth > 0)
        {
            double frac = Math.Clamp(_lastPos.TotalSeconds / _lastTrack.Duration.TotalSeconds, 0.0, 1.0);
            ProgressFill.Width = SeekHost.ActualWidth * frac;
        }
        else
        {
            ProgressFill.Width = 0;
        }
    }

    private void OnToggleFullscreen(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ToggleFullscreen() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
            ToggleFullscreen();
        else if (_drawerOpen)
            SetDrawerOpen(false);
    }

    private async void OnSeekBarClick(object sender, MouseButtonEventArgs e)
    {
        if (_lastTrack.Duration <= TimeSpan.Zero || SeekHost.ActualWidth <= 0)
            return;

        double frac = Math.Clamp(e.GetPosition(SeekHost).X / SeekHost.ActualWidth, 0.0, 1.0);
        var target = TimeSpan.FromSeconds(_lastTrack.Duration.TotalSeconds * frac);
        _lastPos = target;
        ProgressFill.Width = SeekHost.ActualWidth * frac;
        TxtPos.Text = FormatTime(target);
        await _media.SeekToAsync(target);
    }

    private void OnHudMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _hudHovered = true;
        ShowHudImmediate();
        _hudFadeTimer.Stop();
    }

    private void OnHudMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _hudHovered = false;
        ResetHudTimer();
    }

    private void OnMouseActivity(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (TopChrome.Opacity < 0.99 || BottomDock.Opacity < 0.99)
            AnimateHudOpacity(1.0, 160);
        ResetHudTimer();
    }

    private void ShowHudImmediate()
    {
        TopChrome.BeginAnimation(OpacityProperty, null);
        BottomDock.BeginAnimation(OpacityProperty, null);
        TopChrome.Opacity = 1.0;
        BottomDock.Opacity = 1.0;
    }

    private void ResetHudTimer()
    {
        _hudFadeTimer.Stop();
        if (!_drawerOpen && !_hudHovered)
            _hudFadeTimer.Start();
    }

    private void AnimateHudOpacity(double target, int durationMs)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        TopChrome.BeginAnimation(OpacityProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = ease });
        BottomDock.BeginAnimation(OpacityProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = ease });
    }

    private async void OnKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        // Never hijack standard OS/app shortcuts like Ctrl+C, Ctrl+L, or Alt+key
        if (Keyboard.Modifiers != ModifierKeys.None)
            return;

        // Let focused sliders/buttons handle Space and Arrow keys natively (no double-firing!)
        bool interactiveFocused = e.OriginalSource is System.Windows.Controls.Primitives.RangeBase or
                                  System.Windows.Controls.Primitives.ButtonBase;

        switch (e.Key)
        {
            case Key.Space when !interactiveFocused:
                await RunTransportAsync(_media.TogglePlayPauseAsync);
                break;
            case Key.Left when e.OriginalSource is not System.Windows.Controls.Primitives.RangeBase:
                await RunTransportAsync(() => _media.SeekRelativeAsync(TimeSpan.FromSeconds(-15)));
                break;
            case Key.Right when e.OriginalSource is not System.Windows.Controls.Primitives.RangeBase:
                await RunTransportAsync(() => _media.SeekRelativeAsync(TimeSpan.FromSeconds(15)));
                break;
            case Key.D1:
                _settings.VinylScene = VinylScene.Hygge; EmitSettings(); break;
            case Key.D2:
                _settings.VinylScene = VinylScene.AfterHours; EmitSettings(); break;
            case Key.D3:
                _settings.VinylScene = VinylScene.ListeningRoom; EmitSettings(); break;
            case Key.D4:
                _settings.VinylScene = VinylScene.Turntable; EmitSettings(); break;
            case Key.L:
                var cur = _settings.GetVinylLyricMode(_settings.VinylScene);
                var next = cur switch
                {
                    VinylLyricMode.Wall => VinylLyricMode.Vellum,
                    VinylLyricMode.Vellum => VinylLyricMode.Subtitles,
                    VinylLyricMode.Subtitles => VinylLyricMode.Off,
                    _ => VinylLyricMode.Wall
                };
                _settings.SetVinylLyricMode(_settings.VinylScene, next);
                EmitSettings();
                break;
            case Key.C:
                SetDrawerOpen(!_drawerOpen);
                break;
            case Key.F11:
                ToggleFullscreen();
                break;
            case Key.Escape:
                if (_drawerOpen) SetDrawerOpen(false);
                else if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
                break;
        }
    }

    private async Task RunTransportAsync(Func<Task> action)
    {
        if (_transportBusy)
            return;
        _transportBusy = true;
        try
        {
            await action();
        }
        finally
        {
            _transportBusy = false;
        }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnHideClick(object sender, RoutedEventArgs e) => Hide();
    private async void OnPrev(object sender, RoutedEventArgs e) => await RunTransportAsync(_media.SkipPreviousAsync);
    private async void OnBack15(object sender, RoutedEventArgs e) => await RunTransportAsync(() => _media.SeekRelativeAsync(TimeSpan.FromSeconds(-15)));
    private async void OnPlayPause(object sender, RoutedEventArgs e) => await RunTransportAsync(_media.TogglePlayPauseAsync);
    private async void OnForward15(object sender, RoutedEventArgs e) => await RunTransportAsync(() => _media.SeekRelativeAsync(TimeSpan.FromSeconds(15)));
    private async void OnNext(object sender, RoutedEventArgs e) => await RunTransportAsync(_media.SkipNextAsync);

    private static BitmapImage? LoadBitmapImage(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
            return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.DecodePixelWidth = 96; // 2x HiDPI for the 46x46 dock thumbnail
            img.StreamSource = ms;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch
        {
            return null;
        }
    }

    private static string FormatTime(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    protected override void OnClosed(EventArgs e)
    {
        _hudFadeTimer.Stop();
        _backSurface?.Dispose();
        _backSurface = null;
        _backBitmap = null;
        _renderer.Dispose();
        base.OnClosed(e);
    }
}

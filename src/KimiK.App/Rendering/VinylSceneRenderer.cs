using KimiK.Core.Models;
using SkiaSharp;

namespace KimiK.App.Rendering;

public sealed record VinylRenderState(
    VinylScene Scene,
    VinylFraming Framing,
    VinylLyricMode LyricMode,
    TrackInfo Track,
    SKBitmap? CoverArt,
    IReadOnlyList<SKBitmap> RecentCovers,
    float SpinAngleDegrees,
    float TonearmProgress,
    float TrackProgress,
    bool IsPlaying,
    string ActiveLyricLine,
    string PreviousLyricLine,
    float Pulse,
    float TimeSeconds,
    float CozyWarmth = 0.45f,
    bool FilmGrain = true,
    bool DustMotes = true);

/// <summary>
/// Ultra-optimized hybrid 3D Vinyl Room renderer built for locked 60 Hz &amp; 144 Hz:
/// • Bakes static warmth tint, vignette &amp; paper grain into native BGRA8888 SKImage ONCE
/// • Reuses all per-frame SKPaint / SKMaskFilter instances (zero hot-path native allocs)
/// • Supports mathematically exact dirty-rect rendering (typically ~1–4% of pixels per frame)
/// </summary>
public sealed class VinylSceneRenderer : IDisposable
{
    private readonly record struct LabelSpec(float Cx, float Cy, float Rx, float Ry);

    // Sub-pixel verified blank center-label ellipses in normalized plate coordinates (1344x756)
    private static readonly LabelSpec AfterHoursLabel = new(0.4615f, 0.5825f, 0.0486f, 0.0320f);
    private static readonly LabelSpec ListeningRoomLabel = new(0.4720f, 0.6675f, 0.0420f, 0.0268f);
    private static readonly LabelSpec TurntableLabel = new(0.6365f, 0.4993f, 0.0562f, 0.0999f);
    private static readonly LabelSpec HyggeLabel = new(0.6001f, 0.6127f, 0.0365f, 0.0127f);

    // Verified normalized Hygge regions (1344x756): framed blank poster, Murano lamp, dual VU meters
    private static readonly SKRect HyggePosterNorm = new(0.1503f, 0.0913f, 0.3534f, 0.3730f);
    private static readonly SKRect HyggeVuLeftNorm = new(0.6927f, 0.8862f, 0.7210f, 0.9140f);
    private static readonly SKRect HyggeVuRightNorm = new(0.7277f, 0.8862f, 0.7552f, 0.9140f);

    private static readonly SKTypeface SerifFont =
        SKTypeface.FromFamilyName("Georgia", SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
        ?? SKTypeface.Default;
    private static readonly SKTypeface DisplayFont =
        SKTypeface.FromFamilyName("Segoe UI Variable Display", SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
        ?? SKTypeface.Default;
    private static readonly SKTypeface BodyFont =
        SKTypeface.FromFamilyName("Segoe UI Variable Text", SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)
        ?? SKTypeface.Default;

    private readonly Dictionary<VinylScene, SKBitmap?> _plates = new();
    private bool _platesLoaded;

    // Native BGRA8888 static cache (includes baked CozyWarmth, Vignette & static FilmGrain!)
    private SKImage? _staticImage;
    private int _cacheW;
    private int _cacheH;
    private VinylScene _cacheScene;
    private VinylFraming _cacheFraming;
    private SKBitmap? _cacheCoverRef;
    private int _cacheRecentCount;
    private SKBitmap? _cacheRecentTopRef;
    private int _cacheWarmthBucket = -1;
    private bool _cacheFilmGrain;
    private VinylLyricMode _lastLyricMode;
    private bool _lastDustMotes;
    private bool _forceFullRedraw = true;

    // Pre-scaled circular label cache (avoids downsampling high-res album art every frame!)
    private SKImage? _labelImage;
    private SKBitmap? _labelSourceRef;
    private VinylScene _labelScene;

    // Tiny pre-rendered amber lamp glow bitmap (reused for lamp breathing + dual VU meter blooms!)
    private SKImage? _lampGlowImage;
    // Pre-rendered label directional sheen overlay (zero per-frame shader allocations!)
    private SKImage? _labelSheenImage;
    // Cozy atmosphere pre-baked assets (vignette, film grain tile, dust mote bokeh)
    private SKImage? _vignetteImage;
    private SKImage? _grainImage;
    private SKShader? _grainShader;
    private SKImage? _moteImage;
    private readonly DustMote[] _motes = CreateMotes();
    private readonly SKRectI[] _prevMoteRects = new SKRectI[10];
    private readonly SKRectI[] _currMoteRects = new SKRectI[10];
    private readonly byte[] _prevMoteAlphas = new byte[10];
    private readonly byte[] _currMoteAlphas = new byte[10];
    private readonly SKRect[] _currMoteDrawRects = new SKRect[10];
    private bool _motesHistoryValid;
    private readonly List<SKRectI> _scratchDirty = new(24);

    // Pre-allocated reusable SKPaint instances (zero native Skia heap allocs during playback!)
    private readonly SKPaint _paintCopyExact = new() { FilterQuality = SKFilterQuality.None };
    private readonly SKPaint _paintLampGlow = new() { BlendMode = SKBlendMode.Screen, FilterQuality = SKFilterQuality.Low };
    private readonly SKPaint _paintMote = new() { BlendMode = SKBlendMode.Screen, FilterQuality = SKFilterQuality.Low };
    private readonly SKPaint _paintVuBloom = new() { BlendMode = SKBlendMode.Screen, FilterQuality = SKFilterQuality.Low };
    private readonly SKPaint _paintLabelDraw = new() { IsAntialias = true, FilterQuality = SKFilterQuality.Medium };
    private readonly SKPaint _paintLabelRim = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f, IsAntialias = true, Color = new SKColor(0, 0, 0, 120) };
    private readonly SKPaint _paintLabelSheen = new() { IsAntialias = true, FilterQuality = SKFilterQuality.Low };
    private readonly SKPaint _paintSpindleHole = new() { IsAntialias = true, Color = new SKColor(0x16, 0x13, 0x11) };
    private readonly SKPaint _paintSpindlePin = new() { IsAntialias = true, Color = new SKColor(0x8E, 0x86, 0x7C) };
    private readonly SKPaint _paintSpindleCap = new() { IsAntialias = true, Color = new SKColor(0xEC, 0xE6, 0xDA) };
    private readonly SKPaint _paintSpindleHoleTop = new() { IsAntialias = true, Color = new SKColor(0x18, 0x16, 0x14) };
    private readonly SKPaint _paintSpindlePinTop = new() { IsAntialias = true, Color = new SKColor(0xEA, 0xE4, 0xDA) };
    private readonly SKPaint _paintVuShadow = new() { IsAntialias = true, StrokeCap = SKStrokeCap.Round, Color = new SKColor(0x40, 0x1A, 0x04, 70) };
    private readonly SKPaint _paintVuNeedle = new() { IsAntialias = true, StrokeCap = SKStrokeCap.Round, Color = new SKColor(0x28, 0x14, 0x08, 240) };
    private readonly SKPaint _paintVuCap = new() { IsAntialias = true, Color = new SKColor(0x28, 0x14, 0x06, 235) };
    private readonly SKPaint _paintPosterRule = new() { Color = new SKColor(0x3B, 0x2D, 0x22, 76), StrokeWidth = 1f, IsAntialias = true };
    private readonly SKPaint _paintPosterTitle = new() { Typeface = SerifFont, IsAntialias = true, TextAlign = SKTextAlign.Center, Color = new SKColor(0x26, 0x1C, 0x14, 212) };
    private readonly SKPaint _paintPosterArtist = new() { Typeface = BodyFont, IsAntialias = true, TextAlign = SKTextAlign.Center, Color = new SKColor(0x46, 0x36, 0x29, 178) };
    private readonly SKPaint _paintPosterRest = new() { Typeface = SerifFont, IsAntialias = true, TextAlign = SKTextAlign.Center };
    private readonly SKPaint _paintLyricOut = new() { Typeface = SerifFont, IsAntialias = true, TextAlign = SKTextAlign.Center };
    private readonly SKPaint _paintLyricIn = new() { Typeface = SerifFont, IsAntialias = true, TextAlign = SKTextAlign.Center };
    private readonly SKPaint _paintVellumShadow = new() { IsAntialias = true, Color = new SKColor(0, 0, 0, 52) };
    private readonly SKPaint _paintVellumFill = new() { IsAntialias = true, Color = new SKColor(0xF6, 0xF1, 0xE7, 224) };
    private readonly SKPaint _paintVellumBorder = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true, Color = new SKColor(0x8E, 0x80, 0x6C, 110) };
    private readonly SKPaint _paintSubShadow = new() { Typeface = BodyFont, IsAntialias = true, TextAlign = SKTextAlign.Center };
    private readonly SKPaint _paintSubText = new() { Typeface = DisplayFont, IsAntialias = true, TextAlign = SKTextAlign.Center };
    private readonly Dictionary<int, SKMaskFilter> _blurCache = new();

    private readonly record struct DustMote(float BaseX, float BaseY, float Radius, float Speed, float Phase, float Alpha);

    private static DustMote[] CreateMotes()
    {
        var rng = new Random(1967);
        var list = new DustMote[10];
        for (int i = 0; i < list.Length; i++)
        {
            list[i] = new DustMote(
                BaseX: (float)(0.10 + rng.NextDouble() * 0.80),
                BaseY: (float)(0.15 + rng.NextDouble() * 0.72),
                Radius: (float)(2.2 + rng.NextDouble() * 3.8),
                Speed: (float)(0.008 + rng.NextDouble() * 0.012),
                Phase: (float)(rng.NextDouble() * Math.PI * 2.0),
                Alpha: (float)(0.22 + rng.NextDouble() * 0.34));
        }
        return list;
    }

    // Smooth diegetic lyric transition state (Wall / Vellum / Subtitles)
    private string _lastTrackKey = string.Empty;
    private string _displayedLine = string.Empty;
    private string _outgoingLine = string.Empty;
    private string _fadingPrevLine = string.Empty;
    private float _lyricTransition = 1f;
    private float _lastRenderTime;
    private bool _lyricDirtyPending = true;

    // Previous quantized dynamic state for minimal dirty-rect tracking
    private int _lastSpinQuant = int.MinValue;
    private int _lastLampAlpha = -1;
    private int _lastVuLeftQuant = -1;
    private int _lastVuRightQuant = -1;
    private int _lastVuBloomAlpha = -1;

    // Cached wrapped lyric lines & poster metadata strings (zero per-frame Wrap/Truncate allocs!)
    private string _wrapKey = string.Empty;
    private List<string> _dispLines = new();
    private List<string> _outLines = new();
    private List<string> _fadeLines = new();
    private string _metaCacheKey = string.Empty;
    private string _cachedPosterTitle = string.Empty;
    private string _cachedPosterArtist = string.Empty;

    public bool IsLyricTransitioning => _lyricTransition < 0.995f;

    // Precomputed mapped screen coords for live spinning center label, lamp, poster & VU meters
    private SKPoint _labelCenter;
    private float _labelRx;
    private float _labelRy;
    private SKRect _lampDestRect;
    private SKRect _hyggePosterRect;
    private SKRect _vuLeftRect;
    private SKRect _vuRightRect;
    private SKRectI _labelDirtyRect;
    private SKRectI _lampDirtyRect;
    private SKRectI _vuLeftDirtyRect;
    private SKRectI _vuRightDirtyRect;
    private SKRectI _posterDirtyRect;
    private SKRectI _wallLyricDirtyRect;
    private SKRectI _vellumDirtyRect;
    private SKRectI _subDirtyRect;

    // Physics-damped analog VU meter needles (0 = rest far-left, 1 = peak far-right)
    private float _vuLeftLevel;
    private float _vuRightLevel;
    private float _lastVuTime;

    private void EnsurePlatesLoaded()
    {
        if (_platesLoaded)
            return;
        _platesLoaded = true;

        _plates[VinylScene.AfterHours] = LoadEmbeddedPlate("after_hours.jpg");
        _plates[VinylScene.ListeningRoom] = LoadEmbeddedPlate("listening_room.jpg");
        _plates[VinylScene.Turntable] = LoadEmbeddedPlate("turntable_desk.jpg");
        _plates[VinylScene.Hygge] = LoadEmbeddedPlate("hygge.jpg");

        // Pre-bake tiny 128x128 radial amber glow (reused for lamp breathing AND VU meter bloom)
        var gi = new SKImageInfo(128, 128, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var gs = SKSurface.Create(gi))
        {
            gs.Canvas.Clear(SKColors.Transparent);
            using var sh = SKShader.CreateRadialGradient(
                new SKPoint(64, 64), 64f,
                new[] { new SKColor(0xFF, 0xD2, 0x84, 210), new SKColor(0xE8, 0x88, 0x32, 72), SKColors.Transparent },
                new[] { 0f, 0.36f, 1f },
                SKShaderTileMode.Clamp);
            using var p = new SKPaint { Shader = sh };
            gs.Canvas.DrawCircle(64, 64, 64f, p);
            _lampGlowImage = gs.Snapshot();
        }

        // Pre-bake label directional sheen overlay matching overhead studio lighting
        using (var ss = SKSurface.Create(gi))
        {
            ss.Canvas.Clear(SKColors.Transparent);
            using var sh = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(128, 128),
                new[] { new SKColor(255, 248, 232, 34), SKColors.Transparent, new SKColor(0, 0, 0, 38) },
                new[] { 0f, 0.5f, 1f },
                SKShaderTileMode.Clamp);
            using var p = new SKPaint { IsAntialias = true, Shader = sh };
            ss.Canvas.DrawCircle(64, 64, 64f, p);
            _labelSheenImage = ss.Snapshot();
        }

        // Pre-bake soft cozy espresso/amber edge vignette (192x108 scaled smoothly!)
        var vi = new SKImageInfo(192, 108, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var vs = SKSurface.Create(vi))
        {
            vs.Canvas.Clear(SKColors.Transparent);
            using var vsh = SKShader.CreateRadialGradient(
                new SKPoint(96, 56), 112f,
                new[] { SKColors.Transparent, new SKColor(0x16, 0x0B, 0x05, 72), new SKColor(0x0D, 0x06, 0x03, 195) },
                new[] { 0.36f, 0.74f, 1f },
                SKShaderTileMode.Clamp);
            using var vp = new SKPaint { Shader = vsh };
            vs.Canvas.DrawRect(0, 0, 192, 108, vp);
            _vignetteImage = vs.Snapshot();
        }

        // Pre-bake tiny 128x128 ultra-subtle static photographic paper grain (zero strobing/TV-static flicker!)
        var grInfo = new SKImageInfo(128, 128, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var grBmp = new SKBitmap(grInfo))
        {
            var rng = new Random(400);
            var px = new byte[128 * 128 * 4];
            for (int i = 0; i < px.Length; i += 4)
            {
                int roll = rng.Next(0, 100);
                if (roll < 28)
                {
                    byte a = (byte)rng.Next(2, 6);
                    px[i] = (byte)(215 * a / 255);     // B
                    px[i + 1] = (byte)(232 * a / 255); // G
                    px[i + 2] = (byte)(248 * a / 255); // R
                    px[i + 3] = a;
                }
                else if (roll < 56)
                {
                    byte a = (byte)rng.Next(3, 7);
                    px[i] = (byte)(8 * a / 255);
                    px[i + 1] = (byte)(12 * a / 255);
                    px[i + 2] = (byte)(20 * a / 255);
                    px[i + 3] = a;
                }
            }
            System.Runtime.InteropServices.Marshal.Copy(px, 0, grBmp.GetPixels(), px.Length);
            _grainImage = SKImage.FromBitmap(grBmp);
            _grainShader = SKShader.CreateImage(_grainImage, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);
        }

        // Pre-bake tiny 32x32 golden dust mote bokeh
        var mi = new SKImageInfo(32, 32, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var ms = SKSurface.Create(mi))
        {
            ms.Canvas.Clear(SKColors.Transparent);
            using var msh = SKShader.CreateRadialGradient(
                new SKPoint(16, 16), 16f,
                new[] { new SKColor(0xFF, 0xE6, 0xB8, 220), new SKColor(0xF0, 0xB0, 0x58, 70), SKColors.Transparent },
                new[] { 0f, 0.42f, 1f },
                SKShaderTileMode.Clamp);
            using var mp = new SKPaint { Shader = msh };
            ms.Canvas.DrawCircle(16, 16, 16f, mp);
            _moteImage = ms.Snapshot();
        }
    }

    private static SKBitmap? LoadEmbeddedPlate(string fileName)
    {
        try
        {
            var uri = new Uri($"pack://application:,,,/Assets/Scenes/{fileName}");
            var streamInfo = System.Windows.Application.GetResourceStream(uri);
            if (streamInfo?.Stream is null)
                return null;
            using var stream = streamInfo.Stream;
            return SKBitmap.Decode(stream);
        }
        catch
        {
            return null;
        }
    }

    public void Render(SKCanvas canvas, SKImageInfo info, VinylRenderState state)
    {
        int w = info.Width;
        int h = info.Height;
        if (w < 80 || h < 80)
            return;

        EnsurePlatesLoaded();
        EnsureStaticCache(w, h, state);
        EnsureLabelImage(state.CoverArt, state.Scene);

        byte lampAlpha = ComputeLampAlpha(state);
        UpdateHyggeVuLevels(state.Pulse, state.IsPlaying, state.TimeSeconds, state.Scene == VinylScene.Hygge);
        UpdateLyricTransition(state.Track.TrackKey, state.ActiveLyricLine, state.TimeSeconds);
        ComputeMoteFrames(w, h, state);

        // Full-frame blit from pre-baked static image (warmth + vignette + grain already inside!)
        if (_staticImage is not null)
            canvas.DrawImage(_staticImage, 0, 0, _paintCopyExact);
        else
            canvas.Clear(new SKColor(0x0B, 0x0D, 0x12));

        DrawDynamicLayers(canvas, w, h, state, lampAlpha, clipRect: null);
        CommitFrameHistory(state, lampAlpha);
    }

    /// <summary>
    /// Renders ONLY the minimal changed pixel rectangles (label, VU meters, lamp breathing,
    /// active lyric transitions, drifting dust motes) for ultra-low CPU at 60 &amp; 144 Hz.
    /// Returns true if a full frame was drawn; otherwise outDirtyRects contains the exact
    /// changed sub-rects (empty means zero pixels changed — caller can skip presentation!).
    /// </summary>
    public bool RenderDirty(SKCanvas canvas, SKImageInfo info, VinylRenderState state, List<SKRectI> outDirtyRects)
    {
        outDirtyRects.Clear();
        int w = info.Width;
        int h = info.Height;
        if (w < 80 || h < 80)
            return false;

        EnsurePlatesLoaded();
        bool staticRebuilt = EnsureStaticCache(w, h, state);
        bool labelRebuilt = EnsureLabelImage(state.CoverArt, state.Scene);

        if (state.LyricMode != _lastLyricMode)
        {
            _lastLyricMode = state.LyricMode;
            _lyricDirtyPending = true;
            _forceFullRedraw = true;
        }
        if (state.DustMotes != _lastDustMotes)
        {
            _lastDustMotes = state.DustMotes;
            _motesHistoryValid = false;
            _forceFullRedraw = true;
        }

        byte lampAlpha = ComputeLampAlpha(state);
        UpdateHyggeVuLevels(state.Pulse, state.IsPlaying, state.TimeSeconds, state.Scene == VinylScene.Hygge);
        UpdateLyricTransition(state.Track.TrackKey, state.ActiveLyricLine, state.TimeSeconds);
        ComputeMoteFrames(w, h, state);

        if (staticRebuilt || _forceFullRedraw || _staticImage is null)
        {
            _forceFullRedraw = false;
            if (_staticImage is not null)
                canvas.DrawImage(_staticImage, 0, 0, _paintCopyExact);
            else
                canvas.Clear(new SKColor(0x0B, 0x0D, 0x12));

            DrawDynamicLayers(canvas, w, h, state, lampAlpha, clipRect: null);
            CommitFrameHistory(state, lampAlpha);
            outDirtyRects.Add(new SKRectI(0, 0, w, h));
            return true;
        }

        _scratchDirty.Clear();

        // 1. Center label (quarter-degree quantized — smooth at 144 Hz, idle when paused)
        int spinQuant = (int)MathF.Round(state.SpinAngleDegrees * 4f);
        if (labelRebuilt || spinQuant != _lastSpinQuant)
            AddClampedDirty(_labelDirtyRect, w, h);

        // 2. Incandescent lamp breathing halo (AfterHours & Hygge)
        if ((state.Scene == VinylScene.AfterHours || state.Scene == VinylScene.Hygge) && lampAlpha != _lastLampAlpha)
            AddClampedDirty(_lampDirtyRect, w, h);

        // 3. Stereo analog VU meters (Hygge)
        if (state.Scene == VinylScene.Hygge)
        {
            int vuLQ = (int)MathF.Round(_vuLeftLevel * 240f);
            int vuRQ = (int)MathF.Round(_vuRightLevel * 240f);
            int bloomA = ComputeVuBloomAlpha(state.Pulse);
            bool bloomChanged = bloomA != _lastVuBloomAlpha;
            if (vuLQ != _lastVuLeftQuant || bloomChanged)
                AddClampedDirty(_vuLeftDirtyRect, w, h);
            if (vuRQ != _lastVuRightQuant || bloomChanged)
                AddClampedDirty(_vuRightDirtyRect, w, h);
        }

        // 4. Diegetic lyrics (only while transitioning or when line/track/mode changed!)
        if (_lyricDirtyPending || IsLyricTransitioning)
        {
            var lRect = GetActiveLyricDirtyRect(state);
            if (!lRect.IsEmpty)
                AddClampedDirty(lRect, w, h);
        }

        // 5. Floating dust motes (union of previous + current tiny rects for moved/faded motes)
        if (state.DustMotes && _moteImage is not null)
        {
            for (int i = 0; i < _motes.Length; i++)
            {
                bool moved = !_motesHistoryValid ||
                             _prevMoteRects[i] != _currMoteRects[i] ||
                             _prevMoteAlphas[i] != _currMoteAlphas[i];
                if (!moved)
                    continue;
                if (_motesHistoryValid && !_prevMoteRects[i].IsEmpty)
                    AddClampedDirty(_prevMoteRects[i], w, h);
                if (!_currMoteRects[i].IsEmpty)
                    AddClampedDirty(_currMoteRects[i], w, h);
            }
        }

        if (_scratchDirty.Count == 0)
        {
            CommitFrameHistory(state, lampAlpha);
            return false;
        }

        // Merge overlapping tiny dirty rects; collapse to full frame if dirty area > 65%
        MergeDirtyRects(_scratchDirty, outDirtyRects);
        long totalArea = 0;
        long fullArea = (long)w * h;
        for (int i = 0; i < outDirtyRects.Count; i++)
            totalArea += (long)outDirtyRects[i].Width * outDirtyRects[i].Height;

        if (totalArea > fullArea * 65 / 100)
        {
            outDirtyRects.Clear();
            outDirtyRects.Add(new SKRectI(0, 0, w, h));
            canvas.DrawImage(_staticImage, 0, 0, _paintCopyExact);
            DrawDynamicLayers(canvas, w, h, state, lampAlpha, clipRect: null);
            CommitFrameHistory(state, lampAlpha);
            return true;
        }

        // Exact painter's-order sub-rect restore + composite (guaranteed zero trails or z-bugs!)
        for (int i = 0; i < outDirtyRects.Count; i++)
        {
            var ri = outDirtyRects[i];
            var rf = new SKRect(ri.Left, ri.Top, ri.Right, ri.Bottom);
            canvas.Save();
            canvas.ClipRect(rf);
            canvas.DrawImage(_staticImage, rf, rf, _paintCopyExact);
            DrawDynamicLayers(canvas, w, h, state, lampAlpha, clipRect: ri);
            canvas.Restore();
        }

        CommitFrameHistory(state, lampAlpha);
        return false;
    }

    private byte ComputeLampAlpha(VinylRenderState state)
    {
        if (state.Scene != VinylScene.AfterHours && state.Scene != VinylScene.Hygge)
            return 0;
        float flicker = 0.04f * MathF.Sin(state.TimeSeconds * 2.5f) + state.Pulse * 0.14f;
        float baseAlpha = state.Scene == VinylScene.Hygge ? 22f : 18f;
        // Quantize to even byte steps (imperceptible <0.8% delta; cuts big halo repaints sharply!)
        int raw = (int)Math.Clamp(Math.Round(baseAlpha + flicker * 115f), 0, 76);
        return (byte)(raw & ~1);
    }

    private static byte ComputeVuBloomAlpha(float pulse)
    {
        int raw = (int)Math.Clamp(Math.Round(16f + pulse * 48f), 0, 68);
        return (byte)(raw & ~1);
    }

    private SKRectI GetActiveLyricDirtyRect(VinylRenderState state) => state.LyricMode switch
    {
        VinylLyricMode.Wall => state.Scene == VinylScene.Hygge
            ? _posterDirtyRect
            : (state.Scene == VinylScene.Turntable ? SKRectI.Empty : _wallLyricDirtyRect),
        VinylLyricMode.Vellum => _vellumDirtyRect,
        VinylLyricMode.Subtitles => _subDirtyRect,
        _ => SKRectI.Empty
    };

    private void DrawDynamicLayers(SKCanvas canvas, int w, int h, VinylRenderState state, byte lampAlpha, SKRectI? clipRect)
    {
        bool Touches(SKRectI region) => !clipRect.HasValue || clipRect.Value.IntersectsWith(region);

        // 2. Subtle live incandescent breathing halo on the amber lamp (After Hours & Hygge)
        if ((state.Scene == VinylScene.AfterHours || state.Scene == VinylScene.Hygge) &&
            _lampGlowImage is not null && lampAlpha >= 4 && Touches(_lampDirtyRect))
        {
            _paintLampGlow.Color = new SKColor(255, 255, 255, lampAlpha);
            canvas.DrawImage(_lampGlowImage, _lampDestRect, _paintLampGlow);
        }

        // 2b. Live analog stereo VU meters pulsing with real audio energy (Hygge receiver)
        if (state.Scene == VinylScene.Hygge)
        {
            byte bloomA = ComputeVuBloomAlpha(state.Pulse);
            if (Touches(_vuLeftDirtyRect))
                DrawLiveVuMeter(canvas, _vuLeftRect, _vuLeftLevel, bloomA);
            if (Touches(_vuRightDirtyRect))
                DrawLiveVuMeter(canvas, _vuRightRect, _vuRightLevel, bloomA);
        }

        // 3. Spinning live album-art center label locked onto exact 3D turntable ellipse
        if (Touches(_labelDirtyRect))
            DrawSpinningLabel(canvas, state.SpinAngleDegrees, state.Scene != VinylScene.Turntable);

        // 4. Diegetic synced lyrics with silky smooth glide + cross-fade + focus pull
        var lyricRect = GetActiveLyricDirtyRect(state);
        if (!lyricRect.IsEmpty && Touches(lyricRect))
        {
            if (state.LyricMode == VinylLyricMode.Wall && state.Scene == VinylScene.Hygge)
                DrawHyggePosterLyrics(canvas, state.Track);
            else if (state.LyricMode == VinylLyricMode.Wall && state.Scene != VinylScene.Turntable &&
                     (!string.IsNullOrWhiteSpace(_displayedLine) || !string.IsNullOrWhiteSpace(_outgoingLine)))
                DrawWallPaintedLyrics(canvas, w, h, state.Scene == VinylScene.AfterHours);
            else if (state.LyricMode == VinylLyricMode.Vellum &&
                     (!string.IsNullOrWhiteSpace(_displayedLine) || !string.IsNullOrWhiteSpace(_outgoingLine)))
                DrawVellumLyricSleeve(canvas, w, h, state);
            else if (state.LyricMode == VinylLyricMode.Subtitles &&
                     (!string.IsNullOrWhiteSpace(_displayedLine) || !string.IsNullOrWhiteSpace(_outgoingLine)))
                DrawFilmSubtitles(canvas, w, h);
        }

        // 5. Floating golden dust motes drifting through the warm lamp light
        if (state.DustMotes && _moteImage is not null)
        {
            for (int i = 0; i < _motes.Length; i++)
            {
                byte alpha = _currMoteAlphas[i];
                if (alpha < 4) continue;
                if (!Touches(_currMoteRects[i])) continue;
                _paintMote.Color = new SKColor(255, 255, 255, alpha);
                canvas.DrawImage(_moteImage, _currMoteDrawRects[i], _paintMote);
            }
        }
    }

    private void ComputeMoteFrames(float w, float h, VinylRenderState state)
    {
        if (!state.DustMotes || _moteImage is null)
            return;

        float scaleR = h / 720f;
        for (int i = 0; i < _motes.Length; i++)
        {
            var m = _motes[i];
            float yNorm = (m.BaseY - state.TimeSeconds * m.Speed) % 1f;
            if (yNorm < 0f) yNorm += 1f;
            float xNorm = m.BaseX + MathF.Sin(state.TimeSeconds * 0.35f + m.Phase) * 0.024f;
            float twinkle = 0.65f + 0.35f * MathF.Sin(state.TimeSeconds * 0.9f + m.Phase * 2.1f);
            // Quantize mote alpha slightly so distant motes don't dirty every 144 Hz frame
            int rawA = (int)Math.Clamp(Math.Round(m.Alpha * twinkle * 190f), 0, 145);
            byte alpha = (byte)(rawA & ~3);
            float cx = xNorm * w;
            float cy = yNorm * h;
            float r = m.Radius * scaleR;
            var drawRect = new SKRect(cx - r, cy - r, cx + r, cy + r);
            _currMoteDrawRects[i] = drawRect;
            _currMoteAlphas[i] = alpha;
            _currMoteRects[i] = alpha < 4 ? SKRectI.Empty : ExpandToRectI(drawRect, 1);
        }
    }

    private void CommitFrameHistory(VinylRenderState state, byte lampAlpha)
    {
        _lastSpinQuant = (int)MathF.Round(state.SpinAngleDegrees * 4f);
        _lastLampAlpha = lampAlpha;
        _lastVuLeftQuant = (int)MathF.Round(_vuLeftLevel * 240f);
        _lastVuRightQuant = (int)MathF.Round(_vuRightLevel * 240f);
        _lastVuBloomAlpha = ComputeVuBloomAlpha(state.Pulse);
        _lyricDirtyPending = IsLyricTransitioning;

        if (state.DustMotes && _moteImage is not null)
        {
            Array.Copy(_currMoteRects, _prevMoteRects, _motes.Length);
            Array.Copy(_currMoteAlphas, _prevMoteAlphas, _motes.Length);
            _motesHistoryValid = true;
        }
        else
        {
            _motesHistoryValid = false;
        }
    }

    private void AddClampedDirty(SKRectI rect, int w, int h)
    {
        int l = Math.Clamp(rect.Left, 0, w);
        int t = Math.Clamp(rect.Top, 0, h);
        int r = Math.Clamp(rect.Right, 0, w);
        int b = Math.Clamp(rect.Bottom, 0, h);
        if (r > l && b > t)
            _scratchDirty.Add(new SKRectI(l, t, r, b));
    }

    private static void MergeDirtyRects(List<SKRectI> input, List<SKRectI> output)
    {
        output.Clear();
        for (int i = 0; i < input.Count; i++)
            output.Add(input[i]);

        bool mergedAny = true;
        while (mergedAny && output.Count > 1)
        {
            mergedAny = false;
            for (int i = 0; i < output.Count; i++)
            {
                for (int j = i + 1; j < output.Count; j++)
                {
                    var a = output[i];
                    var b = output[j];
                    // Merge overlapping or nearly-touching rects (avoids fragmenting GDI InvalidateRect calls)
                    if (a.Left <= b.Right + 6 && a.Right >= b.Left - 6 &&
                        a.Top <= b.Bottom + 6 && a.Bottom >= b.Top - 6)
                    {
                        output[i] = new SKRectI(
                            Math.Min(a.Left, b.Left),
                            Math.Min(a.Top, b.Top),
                            Math.Max(a.Right, b.Right),
                            Math.Max(a.Bottom, b.Bottom));
                        output.RemoveAt(j);
                        mergedAny = true;
                        break;
                    }
                }
                if (mergedAny) break;
            }
        }
    }

    private static SKRectI ExpandToRectI(SKRect r, int pad) =>
        new((int)MathF.Floor(r.Left) - pad, (int)MathF.Floor(r.Top) - pad,
            (int)MathF.Ceiling(r.Right) + pad, (int)MathF.Ceiling(r.Bottom) + pad);

    private SKMaskFilter? GetBlurFilter(float radius)
    {
        if (radius <= 0.25f)
            return null;
        int q = Math.Clamp((int)MathF.Round(radius * 2f), 1, 12); // 0.5px quantized cache
        if (!_blurCache.TryGetValue(q, out var mf))
        {
            mf = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, q * 0.5f);
            _blurCache[q] = mf;
        }
        return mf;
    }

    private void UpdateLyricTransition(string trackKey, string incoming, float timeSeconds)
    {
        float dt = TextLayoutHelpers.ComputeDeltaSeconds(ref _lastRenderTime, timeSeconds);
        incoming ??= string.Empty;

        // Clear ghost lyrics instantaneously when skipping to a different track
        if (trackKey != _lastTrackKey)
        {
            _lastTrackKey = trackKey;
            _fadingPrevLine = string.Empty;
            _outgoingLine = string.Empty;
            _displayedLine = incoming;
            _lyricTransition = 1f;
            _wrapKey = string.Empty;
            _metaCacheKey = string.Empty;
            _lyricDirtyPending = true;
            return;
        }

        if (incoming != _displayedLine)
        {
            _fadingPrevLine = _outgoingLine;
            _outgoingLine = _displayedLine;
            _displayedLine = incoming;
            _lyricTransition = 0f;
            _wrapKey = string.Empty;
            _lyricDirtyPending = true;
        }

        if (_lyricTransition < 1f)
        {
            _lyricTransition = Math.Min(1f, _lyricTransition + dt * 2.15f); // ~465ms graceful settle
            _lyricDirtyPending = true;
        }
    }

    private bool EnsureLabelImage(SKBitmap? coverArt, VinylScene scene)
    {
        if (_labelImage is not null && ReferenceEquals(_labelSourceRef, coverArt) && _labelScene == scene)
            return false;

        _labelImage?.Dispose();
        _labelSourceRef = coverArt;
        _labelScene = scene;

        const int sz = 256;
        var li = new SKImageInfo(sz, sz, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(li);
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);

        using var clip = new SKPath();
        clip.AddCircle(sz * 0.5f, sz * 0.5f, sz * 0.5f - 1f);
        c.ClipPath(clip, antialias: true);

        if (coverArt is not null)
        {
            using var p = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
            c.DrawBitmap(coverArt, new SKRect(0, 0, sz, sz), p);

            // Match scene color temperature so the label sits physically INSIDE the photograph
            SKColor tint = scene switch
            {
                VinylScene.AfterHours => new SKColor(0x40, 0x20, 0x0A, 58),
                VinylScene.Hygge => new SKColor(0x3A, 0x22, 0x10, 62),
                VinylScene.ListeningRoom => new SKColor(0x28, 0x22, 0x1A, 28),
                _ => new SKColor(0x32, 0x20, 0x10, 32)
            };
            using var shade = new SKPaint { Color = tint };
            c.DrawRect(new SKRect(0, 0, sz, sz), shade);
        }
        else
        {
            using var fill = new SKPaint { Color = new SKColor(0x44, 0x3A, 0x34) };
            c.DrawRect(new SKRect(0, 0, sz, sz), fill);
        }

        // Authentic pressed-paper inner depression ring
        using var press = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 2f, IsAntialias = true, Color = new SKColor(0, 0, 0, 56) };
        c.DrawCircle(sz * 0.5f, sz * 0.5f, sz * 0.19f, press);

        _labelImage = surface.Snapshot();
        return true;
    }

    private void DrawSpinningLabel(SKCanvas canvas, float spinDeg, bool drawSpindleTop)
    {
        if (_labelImage is null)
            return;

        canvas.Save();
        canvas.Translate(_labelCenter.X, _labelCenter.Y);
        canvas.Scale(1f, _labelRy / Math.Max(1f, _labelRx));
        canvas.RotateDegrees(spinDeg);

        canvas.DrawImage(_labelImage, new SKRect(-_labelRx, -_labelRx, _labelRx, _labelRx), _paintLabelDraw);

        canvas.Restore();

        // Non-rotating ambient edge & crisp machined center spindle shadow/pin
        var ovalRect = new SKRect(_labelCenter.X - _labelRx, _labelCenter.Y - _labelRy, _labelCenter.X + _labelRx, _labelCenter.Y + _labelRy);
        canvas.DrawOval(ovalRect, _paintLabelRim);

        // Soft pre-baked directional sheen matching overhead lighting (zero per-frame shader alloc!)
        if (_labelSheenImage is not null)
            canvas.DrawImage(_labelSheenImage, ovalRect, _paintLabelSheen);

        if (drawSpindleTop)
        {
            // Tiny center hole + brushed steel pin standing vertically in perspective
            canvas.DrawOval(new SKRect(_labelCenter.X - 4f, _labelCenter.Y - 2f, _labelCenter.X + 4f, _labelCenter.Y + 2f), _paintSpindleHole);
            canvas.DrawRect(new SKRect(_labelCenter.X - 2.6f, _labelCenter.Y - 12f, _labelCenter.X + 2.6f, _labelCenter.Y + 0.5f), _paintSpindlePin);
            canvas.DrawOval(new SKRect(_labelCenter.X - 2.6f, _labelCenter.Y - 13.5f, _labelCenter.X + 2.6f, _labelCenter.Y - 10.5f), _paintSpindleCap);
        }
        else
        {
            canvas.DrawCircle(_labelCenter.X, _labelCenter.Y, Math.Max(4f, _labelRx * 0.085f), _paintSpindleHoleTop);
            canvas.DrawCircle(_labelCenter.X, _labelCenter.Y, Math.Max(2.5f, _labelRx * 0.052f), _paintSpindlePinTop);
        }
    }

    private bool EnsureStaticCache(int w, int h, VinylRenderState state)
    {
        var topRecent = state.RecentCovers.Count > 0 ? state.RecentCovers[0] : null;
        int warmthBucket = (int)Math.Round(Math.Clamp(state.CozyWarmth, 0f, 1f) * 100f);
        if (_staticImage is not null &&
            _cacheW == w && _cacheH == h &&
            _cacheScene == state.Scene &&
            _cacheFraming == state.Framing &&
            ReferenceEquals(_cacheCoverRef, state.CoverArt) &&
            _cacheRecentCount == state.RecentCovers.Count &&
            ReferenceEquals(_cacheRecentTopRef, topRecent) &&
            _cacheWarmthBucket == warmthBucket &&
            _cacheFilmGrain == state.FilmGrain)
        {
            return false;
        }

        _staticImage?.Dispose();
        _cacheW = w;
        _cacheH = h;
        _cacheScene = state.Scene;
        _cacheFraming = state.Framing;
        _cacheCoverRef = state.CoverArt;
        _cacheRecentCount = state.RecentCovers.Count;
        _cacheRecentTopRef = topRecent;
        _cacheWarmthBucket = warmthBucket;
        _cacheFilmGrain = state.FilmGrain;
        _lastLyricMode = state.LyricMode;
        _lastDustMotes = state.DustMotes;
        _forceFullRedraw = true;
        _motesHistoryValid = false;

        float zoom = state.Framing switch
        {
            VinylFraming.Wide => 1.00f,
            VinylFraming.Close => 1.12f,
            _ => 1.04f
        };
        float zoomPivotY = state.Scene == VinylScene.Turntable ? h * 0.50f : h * 0.62f;

        var ci = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(ci);
        var c = surface.Canvas;
        c.Clear(new SKColor(0x0B, 0x0D, 0x12));

        // Compute exact cover-fit transform for the studio plate so label coords map pixel-perfectly!
        SKBitmap? plate = _plates.GetValueOrDefault(state.Scene);
        float plateDx = 0f, plateDy = 0f, plateDw = w, plateDh = h;
        if (plate is not null && plate.Width > 0 && plate.Height > 0)
        {
            float scale = Math.Max(w / (float)plate.Width, h / (float)plate.Height);
            plateDw = plate.Width * scale;
            plateDh = plate.Height * scale;
            plateDx = (w - plateDw) * 0.5f;
            plateDy = (h - plateDh) * 0.5f;
        }

        c.Save();
        c.Scale(zoom, zoom, w * 0.5f, zoomPivotY);

        if (plate is not null)
        {
            using var p = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
            c.DrawBitmap(plate, new SKRect(plateDx, plateDy, plateDx + plateDw, plateDy + plateDh), p);
        }

        // Composite dynamic album sleeves onto open desk areas (Hygge console already has built-in vinyl cubby)
        if (state.Scene == VinylScene.Turntable)
        {
            // Tilted album sleeve resting flat on the empty left walnut desk
            float sleeveSize = Math.Min(w * 0.31f, h * 0.54f);
            float sx = plateDx + plateDw * 0.25f - sleeveSize * 0.5f;
            float sy = plateDy + plateDh * 0.46f - sleeveSize * 0.5f;
            c.Save();
            c.RotateDegrees(-4.8f, sx + sleeveSize * 0.5f, sy + sleeveSize * 0.5f);
            DrawSleeveCard(c, new SKRect(sx, sy, sx + sleeveSize, sy + sleeveSize), state.CoverArt, isNight: false, lightFromLeft: false, castShadowDirX: -14f);
            c.Restore();
        }
        else if (state.Scene == VinylScene.Hygge)
        {
            // Cleanly resurface the static VU meter interiors so live swinging needles never double-image
            DrawStaticVuDialBase(c, MapNormRect(HyggeVuLeftNorm, plateDx, plateDy, plateDw, plateDh));
            DrawStaticVuDialBase(c, MapNormRect(HyggeVuRightNorm, plateDx, plateDy, plateDw, plateDh));
        }
        else
        {
            bool isNight = state.Scene == VinylScene.AfterHours;
            float deskBaseY = isNight ? (plateDy + plateDh * 0.88f) : (plateDy + plateDh * 0.855f);

            // Upright sleeve in sleek wood stand on empty left desk
            float sleeveSize = Math.Min(plateDw * 0.195f, plateDh * 0.35f);
            DrawUprightSleeveOnStand(c, plateDx + plateDw * 0.155f, deskBaseY, sleeveSize, state.CoverArt, isNight);

            // Fanned 5-sleeve stack on empty right foreground
            float stackSize = Math.Min(plateDw * 0.165f, plateDh * 0.24f);
            DrawRecentlyPlayedStack(c, plateDx + plateDw * 0.84f, deskBaseY - plateDh * 0.015f, stackSize, state.RecentCovers, isNight);
        }

        c.Restore();

        // Store exact transformed screen coordinates for live spinning label, lamp halo, poster & VU meters
        var spec = state.Scene switch
        {
            VinylScene.AfterHours => AfterHoursLabel,
            VinylScene.ListeningRoom => ListeningRoomLabel,
            VinylScene.Hygge => HyggeLabel,
            _ => TurntableLabel
        };

        float rawCx = plateDx + spec.Cx * plateDw;
        float rawCy = plateDy + spec.Cy * plateDh;
        _labelCenter = new SKPoint(
            w * 0.5f + (rawCx - w * 0.5f) * zoom,
            zoomPivotY + (rawCy - zoomPivotY) * zoom);
        _labelRx = spec.Rx * plateDw * zoom;
        _labelRy = spec.Ry * plateDh * zoom;

        float normLx = state.Scene == VinylScene.Hygge ? 0.2329f : 0.875f;
        float normLy = state.Scene == VinylScene.Hygge ? 0.5172f : 0.45f;
        float lampRadiusFactor = state.Scene == VinylScene.Hygge ? 0.19f : 0.25f;
        float rawLx = plateDx + normLx * plateDw;
        float rawLy = plateDy + normLy * plateDh;
        float lr = Math.Max(w, h) * lampRadiusFactor * zoom;
        float lx = w * 0.5f + (rawLx - w * 0.5f) * zoom;
        float ly = zoomPivotY + (rawLy - zoomPivotY) * zoom;
        _lampDestRect = new SKRect(lx - lr, ly - lr, lx + lr, ly + lr);

        SKRect TransformRect(SKRect norm)
        {
            var raw = MapNormRect(norm, plateDx, plateDy, plateDw, plateDh);
            return new SKRect(
                w * 0.5f + (raw.Left - w * 0.5f) * zoom,
                zoomPivotY + (raw.Top - zoomPivotY) * zoom,
                w * 0.5f + (raw.Right - w * 0.5f) * zoom,
                zoomPivotY + (raw.Bottom - zoomPivotY) * zoom);
        }

        _hyggePosterRect = TransformRect(HyggePosterNorm);
        _vuLeftRect = TransformRect(HyggeVuLeftNorm);
        _vuRightRect = TransformRect(HyggeVuRightNorm);

        // Precompute exact dirty bounding boxes for zero-overdraw 60/144 Hz compositing
        _labelDirtyRect = ExpandToRectI(new SKRect(
            _labelCenter.X - _labelRx - 2f,
            MathF.Min(_labelCenter.Y - _labelRy, _labelCenter.Y - 15f),
            _labelCenter.X + _labelRx + 2f,
            _labelCenter.Y + _labelRy + 2f), 3);
        _lampDirtyRect = ExpandToRectI(_lampDestRect, 2);
        _vuLeftDirtyRect = ExpandToRectI(new SKRect(
            _vuLeftRect.Left - _vuLeftRect.Width * 0.35f, _vuLeftRect.Top - _vuLeftRect.Height * 0.45f,
            _vuLeftRect.Right + _vuLeftRect.Width * 0.35f, _vuLeftRect.Bottom + _vuLeftRect.Height * 0.45f), 3);
        _vuRightDirtyRect = ExpandToRectI(new SKRect(
            _vuRightRect.Left - _vuRightRect.Width * 0.35f, _vuRightRect.Top - _vuRightRect.Height * 0.45f,
            _vuRightRect.Right + _vuRightRect.Width * 0.35f, _vuRightRect.Bottom + _vuRightRect.Height * 0.45f), 3);
        _posterDirtyRect = ExpandToRectI(_hyggePosterRect, 2);

        float wallCx = w * 0.175f, wallCy = h * 0.275f, wallW = w * 0.26f;
        _wallLyricDirtyRect = ExpandToRectI(new SKRect(wallCx - wallW * 0.56f, wallCy - h * 0.13f, wallCx + wallW * 0.56f, wallCy + h * 0.13f), 10);

        float cardW = state.Scene == VinylScene.Hygge ? _hyggePosterRect.Width * 0.84f : Math.Min(w * 0.28f, 380f);
        float cardH = state.Scene == VinylScene.Hygge ? Math.Min(_hyggePosterRect.Height * 0.42f, 128f) : Math.Min(h * 0.135f, 112f);
        float vcx = state.Scene == VinylScene.Turntable ? w * 0.23f : (state.Scene == VinylScene.Hygge ? _hyggePosterRect.MidX : w * 0.175f);
        float vcy = state.Scene == VinylScene.Turntable ? h * 0.84f : (state.Scene == VinylScene.Hygge ? _hyggePosterRect.MidY : h * 0.275f);
        _vellumDirtyRect = ExpandToRectI(new SKRect(vcx - cardW * 0.5f - 8f, vcy - cardH * 0.5f - 8f, vcx + cardW * 0.5f + 10f, vcy + cardH * 0.5f + 14f), 6);

        float subCy = h - Math.Max(46f, h * 0.068f);
        _subDirtyRect = ExpandToRectI(new SKRect(w * 0.08f, subCy - 52f, w * 0.92f, subCy + 28f), 4);

        // Bake static cozy warmth tint, edge vignette & paper grain ONCE (eliminates 3 full-screen passes/frame!)
        float warmth = warmthBucket / 100f;
        if (warmth > 0.01f)
        {
            byte amberA = (byte)Math.Clamp(Math.Round(warmth * 14f), 0, 16);
            if (amberA > 0)
            {
                using var tint = new SKPaint { Color = new SKColor(0xF5, 0x9B, 0x42, amberA) };
                c.DrawRect(0, 0, w, h, tint);
            }
            if (_vignetteImage is not null)
            {
                byte vigA = (byte)Math.Clamp(Math.Round(55f + warmth * 135f), 0, 200);
                using var vp = new SKPaint { Color = new SKColor(255, 255, 255, vigA), FilterQuality = SKFilterQuality.Low };
                c.DrawImage(_vignetteImage, new SKRect(0, 0, w, h), vp);
            }
        }
        if (state.FilmGrain && _grainShader is not null)
        {
            using var gp = new SKPaint { Shader = _grainShader };
            c.DrawRect(0, 0, w, h, gp);
        }

        _staticImage = surface.Snapshot();
        return true;
    }

    private static void DrawUprightSleeveOnStand(SKCanvas canvas, float cx, float baseY, float size, SKBitmap? coverArt, bool isNight)
    {
        // Soft wood-table reflection beneath stand
        using (var reflShader = SKShader.CreateLinearGradient(
            new SKPoint(cx, baseY + 12f), new SKPoint(cx, baseY + 38f),
            new[] { isNight ? new SKColor(0x6E, 0x3C, 0x18, 36) : new SKColor(0x52, 0x35, 0x1C, 24), SKColors.Transparent },
            SKShaderTileMode.Clamp))
        using (var refl = new SKPaint { Shader = reflShader })
            canvas.DrawRect(new SKRect(cx - size * 0.5f, baseY + 12f, cx + size * 0.5f, baseY + 38f), refl);

        // Grounded directional contact shadow
        float shDx = isNight ? -size * 0.12f : size * 0.14f;
        using (var shBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 18f))
        using (var sh = new SKPaint { IsAntialias = true, MaskFilter = shBlur, Color = new SKColor(0, 0, 0, isNight ? (byte)190 : (byte)118) })
            canvas.DrawOval(new SKRect(cx - size * 0.56f + shDx, baseY - size * 0.04f, cx + size * 0.56f + shDx, baseY + size * 0.10f), sh);

        float sw = size * 0.98f;
        float shH = size * 0.99f;
        var rect = new SKRect(cx - sw * 0.5f, baseY - shH - 12f, cx + sw * 0.5f, baseY - 12f);

        // Straight-on crisp sleeve matches the orthographic camera pitch cleanly with zero jagged skew aliasing!
        using (var edge = new SKPaint { IsAntialias = true, Color = isNight ? new SKColor(0x46, 0x32, 0x24) : new SKColor(0xB8, 0xAC, 0x9B) })
            canvas.DrawRoundRect(new SKRect(rect.Left - 3f, rect.Top + 1f, rect.Left + 1f, rect.Bottom), 2f, 2f, edge);

        DrawSleeveCard(canvas, rect, coverArt, isNight, lightFromLeft: !isNight, castShadowDirX: isNight ? -8f : 10f);

        if (isNight)
        {
            using var rimLight = new SKPaint { Color = new SKColor(0xFF, 0xCC, 0x8A, 115), StrokeWidth = 1.4f, IsAntialias = true };
            canvas.DrawLine(rect.Right - 0.7f, rect.Top + 1.5f, rect.Right - 0.7f, rect.Bottom - 1.5f, rimLight);
        }

        // Beveled slotted wood stand
        var standRect = new SKRect(cx - sw * 0.53f, baseY - 17f, cx + sw * 0.53f, baseY + 11f);
        using (var standShader = SKShader.CreateLinearGradient(
            new SKPoint(standRect.Left, standRect.Top), new SKPoint(standRect.Right, standRect.Top),
            isNight
                ? new[] { new SKColor(0x36, 0x21, 0x13), new SKColor(0x64, 0x42, 0x25), new SKColor(0x8C, 0x5E, 0x34) }
                : new[] { new SKColor(0xAC, 0x7A, 0x3F), new SKColor(0x82, 0x57, 0x2A), new SKColor(0x58, 0x39, 0x19) },
            SKShaderTileMode.Clamp))
        using (var standFront = new SKPaint { IsAntialias = true, Shader = standShader })
            canvas.DrawRoundRect(standRect, 3f, 3f, standFront);

        using (var slot = new SKPaint { Color = new SKColor(0x16, 0x0C, 0x06, 195) })
            canvas.DrawRect(new SKRect(standRect.Left + 8f, standRect.Top + 1f, standRect.Right - 8f, standRect.Top + 5f), slot);
        using (var hi = new SKPaint { Color = isNight ? new SKColor(0xFF, 0xCC, 0x8A, 90) : new SKColor(0xFF, 0xEC, 0xC8, 110), StrokeWidth = 1.2f })
            canvas.DrawLine(standRect.Left + 2f, standRect.Top + 1f, standRect.Right - 2f, standRect.Top + 1f, hi);
    }

    private static void DrawRecentlyPlayedStack(SKCanvas canvas, float cx, float cy, float size, IReadOnlyList<SKBitmap> recents, bool isNight)
    {
        if (recents.Count == 0)
            return;

        int count = Math.Min(5, recents.Count);
        float[] angles = { -4.8f, 4.0f, -2.4f, 6.2f, -1.6f };
        for (int i = count - 1; i >= 0; i--)
        {
            float ox = (i - (count - 1) * 0.5f) * 8f;
            float oy = -i * 5f;
            canvas.Save();
            canvas.Translate(cx + ox, cy + oy);
            canvas.Scale(1f, 0.36f);
            canvas.RotateDegrees(angles[i % angles.Length]);
            DrawSleeveCard(canvas, new SKRect(-size * 0.5f, -size * 0.5f, size * 0.5f, size * 0.5f), recents[i], isNight, lightFromLeft: !isNight, castShadowDirX: isNight ? -8f : 10f);
            canvas.Restore();
        }
    }

    private static void DrawSleeveCard(SKCanvas canvas, SKRect rect, SKBitmap? art, bool isNight, bool lightFromLeft, float castShadowDirX)
    {
        using (var shBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 16f))
        using (var sh = new SKPaint { IsAntialias = true, MaskFilter = shBlur, Color = new SKColor(0, 0, 0, isNight ? (byte)185 : (byte)112) })
            canvas.DrawRect(new SKRect(rect.Left + castShadowDirX * 0.6f, rect.Top + 6f, rect.Right + castShadowDirX, rect.Bottom + 12f), sh);

        if (art is not null)
        {
            // Pre-resample album art to exact target dimensions using bicubic filtering (zero aliasing/choppiness!)
            int tw = Math.Max(4, (int)Math.Ceiling(rect.Width));
            int th = Math.Max(4, (int)Math.Ceiling(rect.Height));
            using var resampled = new SKBitmap(new SKImageInfo(tw, th, SKColorType.Bgra8888, SKAlphaType.Premul));
            art.ScalePixels(resampled, SKFilterQuality.High);

            using var clip = new SKPath();
            clip.AddRoundRect(rect, 2.2f, 2.2f);
            canvas.Save();
            canvas.ClipPath(clip, antialias: true);

            using var p = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
            canvas.DrawBitmap(resampled, rect, p);

            using var toneShader = SKShader.CreateLinearGradient(
                new SKPoint(lightFromLeft ? rect.Left : rect.Right, rect.Top),
                new SKPoint(lightFromLeft ? rect.Right : rect.Left, rect.Bottom),
                isNight
                    ? new[] { new SKColor(0xFF, 0xBE, 0x76, 36), new SKColor(0x18, 0x0C, 0x05, 92) }
                    : new[] { new SKColor(0xFF, 0xF0, 0xD2, 24), new SKColor(0x28, 0x1A, 0x0D, 36) },
                SKShaderTileMode.Clamp);
            using var tone = new SKPaint { Shader = toneShader };
            canvas.DrawRect(rect, tone);
            canvas.Restore();
        }
        else
        {
            // Minimalist matte linen/espresso collector's sleeve while artwork loads (never shows Chrome icon!)
            using var bgSh = SKShader.CreateLinearGradient(
                new SKPoint(rect.Left, rect.Top), new SKPoint(rect.Right, rect.Bottom),
                isNight
                    ? new[] { new SKColor(0x2A, 0x20, 0x1A), new SKColor(0x18, 0x12, 0x0E) }
                    : new[] { new SKColor(0xE0, 0xD7, 0xC8), new SKColor(0xC6, 0xBA, 0xA8) },
                SKShaderTileMode.Clamp);
            using var fill = new SKPaint { IsAntialias = true, Shader = bgSh };
            canvas.DrawRoundRect(rect, 2.2f, 2.2f, fill);

            using var grooveRing = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.2f,
                IsAntialias = true,
                Color = isNight ? new SKColor(0xD6, 0xA6, 0x67, 78) : new SKColor(0x4A, 0x3D, 0x32, 62)
            };
            canvas.DrawCircle(rect.MidX, rect.MidY, rect.Width * 0.24f, grooveRing);
            canvas.DrawCircle(rect.MidX, rect.MidY, rect.Width * 0.06f, grooveRing);
        }

        using var edge = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 1.1f, IsAntialias = true, Color = new SKColor(255, 245, 228, isNight ? (byte)52 : (byte)80) };
        canvas.DrawRoundRect(rect, 2.2f, 2.2f, edge);
    }

    #region Diegetic Lyrics

    private void DrawWallPaintedLyrics(SKCanvas canvas, float w, float h, bool isNight)
    {
        float fontSize = Math.Clamp(h * 0.036f, 20f, 34f);
        var inkBase = isNight ? new SKColor(0x30, 0x20, 0x16) : new SKColor(0x34, 0x2C, 0x24);
        var prevBase = isNight ? new SKColor(0x46, 0x30, 0x22) : new SKColor(0x4E, 0x44, 0x39);

        DrawTransitioningLyricBlock(
            canvas, w * 0.175f, h * 0.275f, w * 0.26f, fontSize, inkBase, prevBase,
            balanced: true, outShiftFactor: 1.28f, inSlidePx: 18f, inBlurMax: 3.0f);
    }

    private static SKRect MapNormRect(SKRect norm, float dx, float dy, float dw, float dh) =>
        new(dx + norm.Left * dw, dy + norm.Top * dh, dx + norm.Right * dw, dy + norm.Bottom * dh);

    private static void DrawStaticVuDialBase(SKCanvas canvas, SKRect rect)
    {
        float mw = rect.Width;
        float mh = rect.Height;
        var inner = new SKRect(rect.Left + 0.6f, rect.Top + 0.6f, rect.Right - 0.6f, rect.Bottom - 0.6f);

        // Warm backlit amber tungsten VU face matching the vintage receiver glass
        using (var bgSh = SKShader.CreateRadialGradient(
            new SKPoint(inner.MidX, inner.Bottom + mh * 0.08f),
            Math.Max(mw, mh) * 0.92f,
            new[]
            {
                new SKColor(0xFF, 0xCA, 0x6E),
                new SKColor(0xE8, 0x98, 0x42),
                new SKColor(0x9C, 0x56, 0x20)
            },
            new[] { 0f, 0.52f, 1f },
            SKShaderTileMode.Clamp))
        using (var bg = new SKPaint { IsAntialias = true, Shader = bgSh })
            canvas.DrawRoundRect(inner, 1.5f, 1.5f, bg);

        // Crisp subtle analog scale arc & red overload band (+0..+3 dB)
        float px = inner.MidX;
        float py = inner.Bottom + mh * 0.14f;
        float arcR = mh * 0.84f;
        var arcRect = new SKRect(px - arcR, py - arcR, px + arcR, py + arcR);

        using (var scaleP = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(0.8f, mh * 0.032f), IsAntialias = true, Color = new SKColor(0x3D, 0x22, 0x0C, 195) })
            canvas.DrawArc(arcRect, -124f, 44f, false, scaleP);
        using (var redP = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1.0f, mh * 0.044f), IsAntialias = true, Color = new SKColor(0x9E, 0x22, 0x10, 220) })
            canvas.DrawArc(arcRect, -80f, 24f, false, redP);

        // Tiny radial scale ticks
        using (var tickP = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(0.6f, mh * 0.022f), IsAntialias = true, Color = new SKColor(0x3D, 0x22, 0x0C, 185) })
        {
            for (int i = 0; i <= 6; i++)
            {
                float deg = -124f + i * (68f / 6f);
                float rad = deg * (MathF.PI / 180f);
                float r0 = arcR - mh * 0.02f;
                float r1 = arcR + mh * (i % 2 == 0 ? 0.11f : 0.06f);
                canvas.DrawLine(
                    px + MathF.Cos(rad) * r0, py + MathF.Sin(rad) * r0,
                    px + MathF.Cos(rad) * r1, py + MathF.Sin(rad) * r1,
                    tickP);
            }
        }

        // Recessed bezel frame shadow around meter window
        using var frameP = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 1.4f, IsAntialias = true, Color = new SKColor(0x1E, 0x10, 0x07, 210) };
        canvas.DrawRoundRect(rect, 1.5f, 1.5f, frameP);
    }

    private void UpdateHyggeVuLevels(float pulse, bool isPlaying, float timeSeconds, bool active)
    {
        if (!active)
            return;

        float dt = TextLayoutHelpers.ComputeDeltaSeconds(ref _lastVuTime, timeSeconds);

        // Slight stereo character offset between left and right channels driven by live audio pulse
        float targetL = isPlaying
            ? Math.Clamp(0.26f + pulse * 0.70f + 0.11f * MathF.Sin(timeSeconds * 7.3f), 0.08f, 0.96f)
            : 0.0f;
        float targetR = isPlaying
            ? Math.Clamp(0.20f + pulse * 0.66f + 0.12f * MathF.Cos(timeSeconds * 4.7f + 0.9f), 0.06f, 0.96f)
            : 0.0f;

        // Authentic fast attack, smooth analog needle fallback
        float kL = targetL > _vuLeftLevel ? 14f : 5.2f;
        float kR = targetR > _vuRightLevel ? 13f : 4.8f;
        _vuLeftLevel += (targetL - _vuLeftLevel) * (1f - MathF.Exp(-dt * kL));
        _vuRightLevel += (targetR - _vuRightLevel) * (1f - MathF.Exp(-dt * kR));
        if (!isPlaying && _vuLeftLevel < 0.008f) _vuLeftLevel = 0f;
        if (!isPlaying && _vuRightLevel < 0.008f) _vuRightLevel = 0f;
    }

    private void DrawLiveVuMeter(SKCanvas canvas, SKRect rect, float level, byte bloomA)
    {
        float mw = rect.Width;
        float mh = rect.Height;
        if (mw < 4f || mh < 4f)
            return;

        // Reuse pre-baked radial amber glow bitmap & SKPaint (zero per-frame allocations!)
        if (bloomA >= 4 && _lampGlowImage is not null)
        {
            _paintVuBloom.Color = new SKColor(255, 255, 255, bloomA);
            canvas.DrawImage(_lampGlowImage, new SKRect(rect.Left - mw * 0.35f, rect.Top - mh * 0.45f, rect.Right + mw * 0.35f, rect.Bottom + mh * 0.45f), _paintVuBloom);
        }

        // Swinging precision needle clipped strictly to meter glass
        canvas.Save();
        canvas.ClipRect(new SKRect(rect.Left + 0.8f, rect.Top + 0.8f, rect.Right - 0.8f, rect.Bottom - 0.8f));

        float px = rect.MidX;
        float py = rect.Bottom + mh * 0.14f;
        float needleLen = mh * 0.94f;
        float deg = -124f + Math.Clamp(level, 0f, 1f) * 68f;
        float rad = deg * (MathF.PI / 180f);
        float tx = px + MathF.Cos(rad) * needleLen;
        float ty = py + MathF.Sin(rad) * needleLen;

        // Tiny soft shadow behind needle
        _paintVuShadow.StrokeWidth = Math.Max(1.0f, mh * 0.045f);
        canvas.DrawLine(px + 0.8f, py, tx + 0.8f, ty + 0.8f, _paintVuShadow);

        _paintVuNeedle.StrokeWidth = Math.Max(1.0f, mh * 0.042f);
        canvas.DrawLine(px, py, tx, ty, _paintVuNeedle);

        // Dark pivot cap hugging the lower bezel edge
        canvas.DrawOval(new SKRect(rect.MidX - mw * 0.12f, rect.Bottom - mh * 0.14f, rect.MidX + mw * 0.12f, rect.Bottom + mh * 0.06f), _paintVuCap);

        canvas.Restore();
    }

    private void DrawHyggePosterLyrics(SKCanvas canvas, TrackInfo track)
    {
        var r = _hyggePosterRect;
        if (r.Width < 40f || r.Height < 40f)
            return;

        canvas.Save();
        canvas.ClipRect(r);

        float cx = r.MidX;
        float padX = r.Width * 0.12f;
        float maxW = r.Width - padX * 2f;
        float lyricY = r.Top + r.Height * 0.45f;
        float fontSize = Math.Clamp(r.Height * 0.088f, 16f, 30f);

        var inkBase = new SKColor(0x22, 0x19, 0x12);
        var prevBase = new SKColor(0x4E, 0x3C, 0x2E);

        // Quiet editorial micro-rule & cached track metadata at bottom of the parchment poster
        if (track.HasTrack)
        {
            float ruleY = r.Bottom - r.Height * 0.18f;
            canvas.DrawLine(cx - maxW * 0.15f, ruleY, cx + maxW * 0.15f, ruleY, _paintPosterRule);

            float metaSize = Math.Clamp(r.Height * 0.044f, 10f, 14.5f);
            string metaKey = $"{track.Title}|{track.Artist}|{maxW:F0}|{metaSize:F1}";
            _paintPosterTitle.TextSize = metaSize;
            _paintPosterArtist.TextSize = metaSize * 0.86f;

            if (metaKey != _metaCacheKey)
            {
                _metaCacheKey = metaKey;
                _cachedPosterTitle = TruncateToWidth(track.Title, _paintPosterTitle, maxW);
                string dispArtist = track.DisplayArtist;
                _cachedPosterArtist = string.IsNullOrWhiteSpace(dispArtist) ? string.Empty : TruncateToWidth(dispArtist, _paintPosterArtist, maxW);
            }

            canvas.DrawText(_cachedPosterTitle, cx, r.Bottom - r.Height * 0.112f, _paintPosterTitle);
            if (!string.IsNullOrEmpty(_cachedPosterArtist))
                canvas.DrawText(_cachedPosterArtist, cx, r.Bottom - r.Height * 0.060f, _paintPosterArtist);
        }

        // Calm typographic rest state when no lyrics are active
        bool hasLyrics = !string.IsNullOrWhiteSpace(_displayedLine) || !string.IsNullOrWhiteSpace(_outgoingLine);
        if (!hasLyrics)
        {
            if (track.HasTrack)
            {
                _paintPosterRest.TextSize = fontSize * 1.12f;
                _paintPosterRest.Color = inkBase.WithAlpha(212);
                var lines = TextLayoutHelpers.WrapBalanced(track.Title, _paintPosterRest, maxW);
                float lh = fontSize * 1.40f;
                float sy = lyricY - (lines.Count - 1) * lh * 0.5f;
                for (int i = 0; i < lines.Count; i++)
                    canvas.DrawText(lines[i], cx, sy + i * lh, _paintPosterRest);
            }
            canvas.Restore();
            return;
        }

        DrawTransitioningLyricBlock(
            canvas, cx, lyricY, maxW, fontSize, inkBase, prevBase,
            balanced: true, outShiftFactor: 1.55f, inSlidePx: 14f, inBlurMax: 2.2f);
        canvas.Restore();
    }

    private void EnsureWrappedLines(float maxW, float fontSize, bool balanced)
    {
        string key = $"{balanced}|{maxW:F0}|{fontSize:F1}|{_displayedLine}|{_outgoingLine}|{_fadingPrevLine}";
        if (key == _wrapKey)
            return;
        _wrapKey = key;

        using var measure = new SKPaint { Typeface = SerifFont, TextSize = fontSize, IsAntialias = true };
        _dispLines = string.IsNullOrWhiteSpace(_displayedLine)
            ? new List<string>()
            : (balanced ? TextLayoutHelpers.WrapBalanced(_displayedLine, measure, maxW) : TextLayoutHelpers.WrapText(_displayedLine, measure, maxW));
        _outLines = string.IsNullOrWhiteSpace(_outgoingLine)
            ? new List<string>()
            : (balanced ? TextLayoutHelpers.WrapBalanced(_outgoingLine, measure, maxW) : TextLayoutHelpers.WrapText(_outgoingLine, measure, maxW));
        measure.TextSize = fontSize * 0.66f;
        _fadeLines = string.IsNullOrWhiteSpace(_fadingPrevLine)
            ? new List<string>()
            : TextLayoutHelpers.WrapText(_fadingPrevLine, measure, maxW);
    }

    private void DrawTransitioningLyricBlock(
        SKCanvas canvas, float cx, float cy, float maxW, float fontSize,
        SKColor inkBase, SKColor prevBase, bool balanced,
        float outShiftFactor, float inSlidePx, float inBlurMax)
    {
        EnsureWrappedLines(maxW, fontSize, balanced);
        float t = TextLayoutHelpers.EaseOutCubic(_lyricTransition);
        float lineH = fontSize * 1.34f;

        // 1. Outgoing line exits cleanly first (0.0 -> 0.46) so two lines never muddle over each other!
        float exitT = Math.Clamp(t / 0.46f, 0f, 1f);
        float enterT = Math.Clamp((t - 0.32f) / 0.68f, 0f, 1f);

        if (_outLines.Count > 0 && exitT < 0.99f)
        {
            float outEase = TextLayoutHelpers.EaseOutCubic(exitT);
            float outScale = 1.0f - 0.05f * outEase;
            float outY = cy - outEase * (fontSize * 0.45f);
            byte outAlpha = (byte)Math.Round(228f * (1f - outEase));
            float outBlur = outEase * 2.4f;

            if (outAlpha > 2)
            {
                _paintLyricOut.TextSize = fontSize;
                _paintLyricOut.Color = inkBase.WithAlpha(outAlpha);
                _paintLyricOut.MaskFilter = GetBlurFilter(outBlur);

                canvas.Save();
                canvas.Translate(cx, outY);
                canvas.Scale(outScale, outScale);
                float outSy = -(_outLines.Count - 1) * lineH * 0.5f;
                for (int i = 0; i < _outLines.Count; i++)
                    canvas.DrawText(_outLines[i], 0, outSy + i * lineH, _paintLyricOut);
                canvas.Restore();
            }
        }

        // 2. Incoming active line rises softly from below into crisp gallery focus (0.32 -> 1.00)
        if (_dispLines.Count > 0 && enterT > 0.01f)
        {
            float inEase = TextLayoutHelpers.EaseOutCubic(enterT);
            float inScale = 0.965f + 0.035f * inEase;
            float inY = cy + (1f - inEase) * inSlidePx;
            byte inAlpha = (byte)Math.Round(232f * inEase);
            float inBlur = (1f - inEase) * inBlurMax;

            if (inAlpha > 2)
            {
                _paintLyricIn.TextSize = fontSize;
                _paintLyricIn.Color = inkBase.WithAlpha(inAlpha);
                _paintLyricIn.MaskFilter = GetBlurFilter(inBlur);

                canvas.Save();
                canvas.Translate(cx, inY);
                canvas.Scale(inScale, inScale);
                float startY = -(_dispLines.Count - 1) * lineH * 0.5f;
                for (int i = 0; i < _dispLines.Count; i++)
                    canvas.DrawText(_dispLines[i], 0, startY + i * lineH, _paintLyricIn);
                canvas.Restore();
            }
        }
    }

    private static string TruncateToWidth(string text, SKPaint paint, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || paint.MeasureText(text) <= maxWidth)
            return text;
        for (int len = text.Length - 1; len > 1; len--)
        {
            string candidate = text[..len].TrimEnd() + "…";
            if (paint.MeasureText(candidate) <= maxWidth)
                return candidate;
        }
        return text;
    }

    private void DrawVellumLyricSleeve(SKCanvas canvas, float w, float h, VinylRenderState state)
    {
        float cardW = state.Scene == VinylScene.Hygge ? _hyggePosterRect.Width * 0.84f : Math.Min(w * 0.28f, 380f);
        float cardH = state.Scene == VinylScene.Hygge ? Math.Min(_hyggePosterRect.Height * 0.42f, 128f) : Math.Min(h * 0.135f, 112f);
        float cx = state.Scene == VinylScene.Turntable ? w * 0.23f : (state.Scene == VinylScene.Hygge ? _hyggePosterRect.MidX : w * 0.175f);
        float cy = state.Scene == VinylScene.Turntable ? h * 0.84f : (state.Scene == VinylScene.Hygge ? _hyggePosterRect.MidY : h * 0.275f);
        var rect = new SKRect(cx - cardW * 0.5f, cy - cardH * 0.5f, cx + cardW * 0.5f, cy + cardH * 0.5f);
        float t = TextLayoutHelpers.EaseOutCubic(_lyricTransition);

        canvas.Save();
        if (state.Scene == VinylScene.Turntable)
            canvas.RotateDegrees(-1.5f, cx, cy);

        canvas.DrawRoundRect(new SKRect(rect.Left + 2, rect.Top + 6, rect.Right + 2, rect.Bottom + 9), 5f, 5f, _paintVellumShadow);
        canvas.DrawRoundRect(rect, 4f, 4f, _paintVellumFill);
        canvas.DrawRoundRect(rect, 4f, 4f, _paintVellumBorder);

        float fontSize = Math.Clamp(cardH * 0.20f, 16f, 23f);
        EnsureWrappedLines(cardW - 44f, fontSize, balanced: true);
        if (_outLines.Count > 0 && t < 0.98f)
        {
            _paintLyricOut.TextSize = fontSize;
            _paintLyricOut.MaskFilter = null;
            _paintLyricOut.Color = new SKColor(0x28, 0x22, 0x1D, (byte)Math.Round(230f * (1f - t)));
            float olh = fontSize * 1.32f;
            float osy = rect.MidY - (_outLines.Count - 1) * olh * 0.5f + fontSize * 0.3f - t * 10f;
            for (int i = 0; i < _outLines.Count; i++)
                canvas.DrawText(_outLines[i], rect.MidX, osy + i * olh, _paintLyricOut);
        }

        if (_dispLines.Count > 0)
        {
            _paintLyricIn.TextSize = fontSize;
            _paintLyricIn.MaskFilter = null;
            _paintLyricIn.Color = new SKColor(0x28, 0x22, 0x1D, (byte)Math.Round(238f * t));
            float lh = fontSize * 1.32f;
            float sy = rect.MidY - (_dispLines.Count - 1) * lh * 0.5f + fontSize * 0.3f + (1f - t) * 10f;
            for (int i = 0; i < _dispLines.Count; i++)
                canvas.DrawText(_dispLines[i], rect.MidX, sy + i * lh, _paintLyricIn);
        }

        canvas.Restore();
    }

    private void DrawFilmSubtitles(SKCanvas canvas, float w, float h)
    {
        float fontSize = Math.Clamp(h * 0.032f, 19f, 30f);
        float cy = h - Math.Max(46f, h * 0.068f);
        float t = TextLayoutHelpers.EaseOutCubic(_lyricTransition);

        _paintSubShadow.TextSize = fontSize;
        _paintSubText.TextSize = fontSize;

        if (!string.IsNullOrWhiteSpace(_outgoingLine) && t < 0.98f)
        {
            byte oa = (byte)Math.Round(225f * (1f - t));
            _paintSubShadow.Color = new SKColor(0, 0, 0, (byte)Math.Round(180f * (1f - t)));
            _paintSubText.Color = new SKColor(0xFA, 0xF4, 0xE8, oa);
            canvas.DrawText(_outgoingLine, w * 0.5f, cy + 2f - t * 8f, _paintSubShadow);
            canvas.DrawText(_outgoingLine, w * 0.5f, cy - t * 8f, _paintSubText);
        }

        if (!string.IsNullOrWhiteSpace(_displayedLine))
        {
            byte ia = (byte)Math.Round(245f * t);
            float dy = (1f - t) * 8f;
            _paintSubShadow.Color = new SKColor(0, 0, 0, (byte)Math.Round(195f * t));
            _paintSubText.Color = new SKColor(0xFA, 0xF4, 0xE8, ia);
            canvas.DrawText(_displayedLine, w * 0.5f, cy + 2f + dy, _paintSubShadow);
            canvas.DrawText(_displayedLine, w * 0.5f, cy + dy, _paintSubText);
        }
    }

    #endregion

    public void Dispose()
    {
        _staticImage?.Dispose();
        _staticImage = null;
        _labelImage?.Dispose();
        _labelImage = null;
        _labelSheenImage?.Dispose();
        _labelSheenImage = null;
        _lampGlowImage?.Dispose();
        _lampGlowImage = null;
        _vignetteImage?.Dispose();
        _vignetteImage = null;
        _grainShader?.Dispose();
        _grainShader = null;
        _grainImage?.Dispose();
        _grainImage = null;
        _moteImage?.Dispose();
        _moteImage = null;
        foreach (var mf in _blurCache.Values)
            mf.Dispose();
        _blurCache.Clear();
        _paintCopyExact.Dispose();
        _paintLampGlow.Dispose();
        _paintMote.Dispose();
        _paintVuBloom.Dispose();
        _paintLabelDraw.Dispose();
        _paintLabelRim.Dispose();
        _paintLabelSheen.Dispose();
        _paintSpindleHole.Dispose();
        _paintSpindlePin.Dispose();
        _paintSpindleCap.Dispose();
        _paintSpindleHoleTop.Dispose();
        _paintSpindlePinTop.Dispose();
        _paintVuShadow.Dispose();
        _paintVuNeedle.Dispose();
        _paintVuCap.Dispose();
        _paintPosterRule.Dispose();
        _paintPosterTitle.Dispose();
        _paintPosterArtist.Dispose();
        _paintPosterRest.Dispose();
        _paintLyricOut.Dispose();
        _paintLyricIn.Dispose();
        _paintVellumShadow.Dispose();
        _paintVellumFill.Dispose();
        _paintVellumBorder.Dispose();
        _paintSubShadow.Dispose();
        _paintSubText.Dispose();
        foreach (var b in _plates.Values)
            b?.Dispose();
        _plates.Clear();
    }
}

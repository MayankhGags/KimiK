using System.Runtime.InteropServices;
using KimiK.App.Interop;
using KimiK.App.Rendering;
using KimiK.App.Services;
using SkiaSharp;

namespace KimiK.App.Windows;

/// <summary>
/// Tear-free pure Win32 live desktop wallpaper surface backed by a persistent CreateDIBSection
/// shared zero-copy with a native BGRA8888 SKSurface. Presents atomically via WM_PAINT + BitBlt
/// (zero SetDIBitsToDevice tearing, zero WPF WS_EX_LAYERED stripping on Windows 11 Build 26300+).
/// </summary>
public sealed class NativeWallpaperHost : IDisposable
{
    private readonly MonitorInfo _monitor;
    private readonly VinylSceneRenderer _renderer = new();
    private readonly SKSurface? _surface;
    private readonly SKImageInfo _imageInfo;
    private readonly IntPtr _memDc;
    private readonly IntPtr _dibBitmap;
    private readonly IntPtr _oldBitmap;
    private readonly Win32.WndProcDelegate _wndProc;
    private readonly List<SKRectI> _dirtyRects = new(16);
    private readonly List<Win32.RECT> _pendingPaintRects = new(16);
    private Win32.RECT _pendingPaintUnion;
    private bool _internalPaintActive;

    private IntPtr _hwnd;
    private IntPtr _hostHwnd;
    private IntPtr _insertAfterHwnd;
    private bool _attached;
    private bool _hasRenderedOnce;
    private bool _disposed;

    private static readonly object ClassLock = new();
    private static bool _classRegistered;
    private static readonly string WindowClassName = "KimiK_LiveWallpaper_Host";

    public bool IsAttached => _attached && _hwnd != IntPtr.Zero && _hostHwnd != IntPtr.Zero && Win32.IsWindow(_hostHwnd);
    public bool IsLyricTransitioning => _renderer.IsLyricTransitioning;

    public NativeWallpaperHost(MonitorInfo monitor)
    {
        _monitor = monitor;
        _imageInfo = new SKImageInfo(monitor.Width, monitor.Height, SKColorType.Bgra8888, SKAlphaType.Premul);

        var bmi = new Win32.BITMAPINFO
        {
            bmiHeader = new Win32.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Win32.BITMAPINFOHEADER>(),
                biWidth = monitor.Width,
                biHeight = -monitor.Height, // top-down DIB matches SkiaSharp row layout
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0 // BI_RGB
            }
        };

        // Allocate a persistent kernel DIBSection mapped directly to SkiaSharp's canvas (zero-copy BitBlt!)
        IntPtr screenDc = Win32.GetDC(IntPtr.Zero);
        IntPtr dibBits = IntPtr.Zero;
        try
        {
            _memDc = Win32.CreateCompatibleDC(screenDc);
            if (_memDc != IntPtr.Zero)
            {
                _dibBitmap = Win32.CreateDIBSection(screenDc, ref bmi, 0 /* DIB_RGB_COLORS */, out dibBits, IntPtr.Zero, 0);
                if (_dibBitmap != IntPtr.Zero && dibBits != IntPtr.Zero)
                {
                    _oldBitmap = Win32.SelectObject(_memDc, _dibBitmap);
                    _surface = SKSurface.Create(_imageInfo, dibBits, monitor.Width * 4);
                }
            }
        }
        finally
        {
            if (screenDc != IntPtr.Zero)
                Win32.ReleaseDC(IntPtr.Zero, screenDc);
        }

        _wndProc = WindowProc;
        if (_surface is null)
        {
            CleanupGdi();
            return;
        }

        // Start cleanly in espresso tone so the first WM_PAINT never flashes black/garbage
        _surface.Canvas.Clear(new SKColor(0x12, 0x0E, 0x0B));
        _surface.Canvas.Flush();

        CreateAndAttach();
    }

    private static void EnsureWindowClass()
    {
        lock (ClassLock)
        {
            if (_classRegistered)
                return;

            var wc = new Win32.WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<Win32.WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(SharedDefWndProc),
                hInstance = Win32.GetModuleHandle(null),
                lpszClassName = WindowClassName
            };
            Win32.RegisterClassEx(ref wc);
            _classRegistered = true;
        }
    }

    private static readonly Win32.WndProcDelegate SharedDefWndProc = (h, m, w, l) =>
    {
        if (m == 0x0014 /* WM_ERASEBKGND */)
            return new IntPtr(1);
        return Win32.DefWindowProc(h, m, w, l);
    };

    private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == 0x0014 /* WM_ERASEBKGND */)
            return new IntPtr(1);

        if (msg == 0x000F /* WM_PAINT */)
        {
            IntPtr dc = Win32.BeginPaint(hWnd, out var ps);
            if (dc != IntPtr.Zero && !_disposed && _memDc != IntPtr.Zero)
            {
                if (_internalPaintActive && _pendingPaintRects.Count > 0 &&
                    ps.rcPaint.Left >= _pendingPaintUnion.Left &&
                    ps.rcPaint.Top >= _pendingPaintUnion.Top &&
                    ps.rcPaint.Right <= _pendingPaintUnion.Right &&
                    ps.rcPaint.Bottom <= _pendingPaintUnion.Bottom)
                {
                    // Copy ONLY the exact dirty patches (typically ~1–4% of screen at 144 Hz!)
                    for (int i = 0; i < _pendingPaintRects.Count; i++)
                    {
                        var r = _pendingPaintRects[i];
                        Win32.BitBlt(dc, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, _memDc, r.Left, r.Top, Win32.SRCCOPY);
                    }
                }
                else
                {
                    // Shell-initiated expose repaint: copy strictly rcPaint
                    int pw = ps.rcPaint.Right - ps.rcPaint.Left;
                    int ph = ps.rcPaint.Bottom - ps.rcPaint.Top;
                    if (pw > 0 && ph > 0)
                        Win32.BitBlt(dc, ps.rcPaint.Left, ps.rcPaint.Top, pw, ph, _memDc, ps.rcPaint.Left, ps.rcPaint.Top, Win32.SRCCOPY);
                }
            }
            Win32.EndPaint(hWnd, ref ps);
            return IntPtr.Zero;
        }

        return Win32.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void CreateAndAttach()
    {
        EnsureWindowClass();
        var (host, insertAfter) = Win32.FindDesktopWallpaperHost();
        if (host == IntPtr.Zero)
            return;

        _hostHwnd = host;
        _insertAfterHwnd = insertAfter;

        var pt = new Win32.POINT { X = _monitor.X, Y = _monitor.Y };
        Win32.ScreenToClient(host, ref pt);

        // WS_CHILD + WS_EX_LAYERED ensures DWM composites strictly behind SHELLDLL_DefView on Build 26300+
        uint style = unchecked((uint)(Win32.WS_CHILD | Win32.WS_VISIBLE | Win32.WS_CLIPSIBLINGS | Win32.WS_DISABLED));
        uint exStyle = unchecked((uint)(Win32.WS_EX_LAYERED | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW));

        _hwnd = Win32.CreateWindowEx(
            exStyle,
            WindowClassName,
            "KimiK Desktop Wallpaper",
            style,
            pt.X, pt.Y, _monitor.Width, _monitor.Height,
            host, IntPtr.Zero, Win32.GetModuleHandle(null), IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
            return;

        Win32.SetWindowLongPtr(_hwnd, Win32.GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(_wndProc));
        Win32.SetLayeredWindowAttributes(_hwnd, 0, 255, Win32.LWA_ALPHA);

        // Ensure classic WorkerW clips children when running on Windows 10
        if (insertAfter == IntPtr.Zero)
        {
            int hs = Win32.GetWindowLong(host, Win32.GWL_STYLE);
            if ((hs & Win32.WS_CLIPCHILDREN) == 0)
                Win32.SetWindowLong(host, Win32.GWL_STYLE, hs | Win32.WS_CLIPCHILDREN);
        }

        uint swpFlags = Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW | Win32.SWP_FRAMECHANGED |
                        (insertAfter == IntPtr.Zero ? Win32.SWP_NOZORDER : 0);
        Win32.SetWindowPos(_hwnd, insertAfter, pt.X, pt.Y, _monitor.Width, _monitor.Height, swpFlags);
        _attached = true;
    }

    public void ReassertZOrderIfNeeded()
    {
        if (_disposed || _surface is null)
            return;

        if (!_attached || _hwnd == IntPtr.Zero || !Win32.IsWindow(_hwnd) || !Win32.IsWindow(_hostHwnd))
        {
            CleanupHwnd();
            CreateAndAttach();
            if (_hasRenderedOnce && _attached)
            {
                Win32.InvalidateRect(_hwnd, IntPtr.Zero, false);
                Win32.UpdateWindow(_hwnd);
            }
            return;
        }

        if ((Win32.GetWindowLong(_hwnd, Win32.GWL_EXSTYLE) & Win32.WS_EX_LAYERED) == 0)
        {
            int ex = Win32.GetWindowLong(_hwnd, Win32.GWL_EXSTYLE) | Win32.WS_EX_LAYERED;
            Win32.SetWindowLong(_hwnd, Win32.GWL_EXSTYLE, ex);
            Win32.SetLayeredWindowAttributes(_hwnd, 0, 255, Win32.LWA_ALPHA);
        }

        // Only calls SetWindowPos if z-order or bounds actually drifted (zero periodic flicker!)
        Win32.ReassertDesktopZOrder(_hwnd, _insertAfterHwnd, _monitor.X, _monitor.Y, _monitor.Width, _monitor.Height, _hostHwnd);
    }

    public void RenderFrame(VinylRenderState state)
    {
        if (_disposed || !_attached || _hwnd == IntPtr.Zero || _surface is null)
            return;

        bool fullRedraw = _renderer.RenderDirty(_surface.Canvas, _imageInfo, state, _dirtyRects);
        if (_dirtyRects.Count == 0)
            return; // Zero pixels changed — skip Flush, InvalidateRect, and BitBlt!

        _surface.Canvas.Flush();
        _hasRenderedOnce = true;

        if (fullRedraw)
        {
            _internalPaintActive = false;
            _pendingPaintRects.Clear();
            Win32.InvalidateRect(_hwnd, IntPtr.Zero, false);
            Win32.UpdateWindow(_hwnd);
            return;
        }

        _pendingPaintRects.Clear();
        int uL = int.MaxValue, uT = int.MaxValue, uR = int.MinValue, uB = int.MinValue;
        for (int i = 0; i < _dirtyRects.Count; i++)
        {
            var d = _dirtyRects[i];
            var rc = new Win32.RECT { Left = d.Left, Top = d.Top, Right = d.Right, Bottom = d.Bottom };
            _pendingPaintRects.Add(rc);
            if (rc.Left < uL) uL = rc.Left;
            if (rc.Top < uT) uT = rc.Top;
            if (rc.Right > uR) uR = rc.Right;
            if (rc.Bottom > uB) uB = rc.Bottom;
            Win32.InvalidateRect(_hwnd, ref rc, false);
        }

        _pendingPaintUnion = new Win32.RECT { Left = uL, Top = uT, Right = uR, Bottom = uB };
        _internalPaintActive = true;
        try
        {
            Win32.UpdateWindow(_hwnd);
        }
        finally
        {
            _internalPaintActive = false;
            _pendingPaintRects.Clear();
        }
    }

    private void CleanupHwnd()
    {
        _attached = false;
        var hwnd = _hwnd;
        _hwnd = IntPtr.Zero;
        if (hwnd != IntPtr.Zero && Win32.IsWindow(hwnd))
            Win32.DestroyWindow(hwnd);
        if (_hostHwnd != IntPtr.Zero && Win32.IsWindow(_hostHwnd))
            Win32.RedrawWindow(_hostHwnd, IntPtr.Zero, IntPtr.Zero, Win32.RDW_INVALIDATE | Win32.RDW_ERASE | Win32.RDW_ALLCHILDREN | Win32.RDW_UPDATENOW);
    }

    private void CleanupGdi()
    {
        _surface?.Dispose();
        if (_memDc != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero)
                Win32.SelectObject(_memDc, _oldBitmap);
            Win32.DeleteDC(_memDc);
        }
        if (_dibBitmap != IntPtr.Zero)
            Win32.DeleteObject(_dibBitmap);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        CleanupHwnd();
        CleanupGdi();
        _renderer.Dispose();
    }
}

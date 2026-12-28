using System.Runtime.InteropServices;
using System.Text;

namespace KimiK.App.Interop;

public static class Win32
{
    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;
    public const int GWLP_WNDPROC = -4;

    public const int WS_CHILD = 0x40000000;
    public const int WS_VISIBLE = 0x10000000;
    public const int WS_DISABLED = 0x08000000;
    public const int WS_CLIPSIBLINGS = 0x04000000;
    public const int WS_CLIPCHILDREN = 0x02000000;
    public const int WS_POPUP = unchecked((int)0x80000000);
    public const int WS_CAPTION = 0x00C00000;
    public const int WS_THICKFRAME = 0x00040000;

    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_APPWINDOW = 0x00040000;
    public const uint LWA_ALPHA = 0x02;

    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SMTO_NORMAL = 0x0000;
    public const uint WM_SPAWN_WORKER = 0x052C;

    public const uint RDW_INVALIDATE = 0x0001;
    public const uint RDW_ERASE = 0x0004;
    public const uint RDW_ALLCHILDREN = 0x0080;
    public const uint RDW_UPDATENOW = 0x0100;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    public enum QUERY_USER_NOTIFICATION_STATE
    {
        QUNS_NOT_PRESENT = 1,
        QUNS_BUSY = 2,
        QUNS_RUNNING_D3D_FULL_SCREEN = 3,
        QUNS_PRESENTATION_MODE = 4,
        QUNS_ACCEPTS_NOTIFICATIONS = 5,
        QUNS_QUIET_TIME = 6,
        QUNS_APP = 7
    }

    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    public delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public bool fErase;
        public RECT rcPaint;
        public bool fRestore;
        public bool fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[]? rgbReserved;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateWindowEx(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr DefWindowProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll")]
    public static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);

    public const uint GW_HWNDNEXT = 2;
    public const uint SRCCOPY = 0x00CC0020;
    public const int ENUM_CURRENT_SETTINGS = -1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumDisplaySettings(string? lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, [MarshalAs(UnmanagedType.Bool)] bool bErase);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool InvalidateRect(IntPtr hWnd, ref RECT lpRect, [MarshalAs(UnmanagedType.Bool)] bool bErase);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UpdateWindow(IntPtr hWnd);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr SelectObject(IntPtr hdc, IntPtr hObject);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateDIBSection(
        IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BitBlt(
        IntPtr hdcDest, int xDest, int yDest, int w, int h,
        IntPtr hdcSrc, int xSrc, int ySrc, uint rop);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

    [DllImport("shell32.dll")]
    public static extern int SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE pquns);

    /// <summary>
    /// Locates the desktop wallpaper host window behind desktop icons:
    /// • Windows 11 24H2 / 25H2 / Build 26300+ (raised desktop): parents directly under Progman
    ///   (which owns WS_CLIPCHILDREN + WS_EX_NOREDIRECTIONBITMAP) and z-orders RIGHT BEHIND
    ///   SHELLDLL_DefView and IN FRONT of Progman's child WorkerW.
    /// • Windows 10 / 11 21H2–23H2 (classic WorkerW): parents to the visible sibling WorkerW
    ///   immediately after the WorkerW owning SHELLDLL_DefView.
    /// </summary>
    public static (IntPtr HostHwnd, IntPtr InsertAfterHwnd) FindDesktopWallpaperHost()
    {
        IntPtr progman = FindWindow("Progman", null);
        if (progman == IntPtr.Zero)
            return (IntPtr.Zero, IntPtr.Zero);

        // Request the WorkerW split behind desktop icons (harmless on both Win10 and Win11 24H2+/26300+)
        SendMessageTimeout(progman, WM_SPAWN_WORKER, new IntPtr(0xD), new IntPtr(1), SMTO_NORMAL, 1000, out _);

        // Path 1: Windows 11 24H2 / 25H2 / Build 26300+ raised desktop (SHELLDLL_DefView directly inside Progman)
        IntPtr progmanDefView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (progmanDefView != IntPtr.Zero)
        {
            // Parent directly under Progman (has WS_CLIPCHILDREN!) strictly behind SHELLDLL_DefView.
            // (Progman's child WorkerW lacks WS_CLIPCHILDREN, so parenting under it breaks compositing!)
            return (progman, progmanDefView);
        }

        // Path 2: Classic Windows 10 / 11 21H2–23H2 (sibling visible WorkerW after non-Progman WorkerW owning SHELLDLL_DefView)
        IntPtr foundWorkerW = FindClassicSiblingWorkerW(progman);
        if (foundWorkerW != IntPtr.Zero)
            return (foundWorkerW, IntPtr.Zero);

        // Older Windows 10 fallback trigger
        SendMessageTimeout(progman, WM_SPAWN_WORKER, IntPtr.Zero, IntPtr.Zero, SMTO_NORMAL, 1000, out _);
        foundWorkerW = FindClassicSiblingWorkerW(progman);
        if (foundWorkerW != IntPtr.Zero)
            return (foundWorkerW, IntPtr.Zero);

        return (IntPtr.Zero, IntPtr.Zero);
    }

    private static IntPtr FindClassicSiblingWorkerW(IntPtr progman)
    {
        IntPtr foundWorkerW = IntPtr.Zero;
        EnumWindows((topHwnd, _) =>
        {
            if (topHwnd == progman)
                return true;

            IntPtr defView = FindWindowEx(topHwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView != IntPtr.Zero)
            {
                IntPtr sibling = FindWindowEx(IntPtr.Zero, topHwnd, "WorkerW", null);
                if (sibling != IntPtr.Zero && IsWindowVisible(sibling))
                    foundWorkerW = sibling;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return foundWorkerW;
    }

    public static bool AttachBehindDesktopIcons(IntPtr hwnd, IntPtr hostHwnd, IntPtr insertAfterHwnd, int screenX, int screenY, int width, int height)
    {
        if (hwnd == IntPtr.Zero || hostHwnd == IntPtr.Zero)
            return false;

        // Strip popup/frame styles and add WS_DISABLED so clicks/keys/right-click pass cleanly to desktop icons
        int style = GetWindowLong(hwnd, GWL_STYLE);
        style &= ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME);
        style |= WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS | WS_DISABLED;
        SetWindowLong(hwnd, GWL_STYLE, style);

        // Windows 11 24H2/25H2/Build 26300+: Progman has WS_EX_NOREDIRECTIONBITMAP, so DWM ONLY composites
        // child windows that have WS_EX_LAYERED + SetLayeredWindowAttributes(..., 255, LWA_ALPHA)!
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        exStyle &= ~WS_EX_APPWINDOW;
        exStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED;
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
        SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);

        // Ensure classic WorkerW clips children if we fell back to Win10 mode
        if (insertAfterHwnd == IntPtr.Zero)
        {
            int hostStyle = GetWindowLong(hostHwnd, GWL_STYLE);
            if ((hostStyle & WS_CLIPCHILDREN) == 0)
                SetWindowLong(hostHwnd, GWL_STYLE, hostStyle | WS_CLIPCHILDREN);
        }

        SetParent(hwnd, hostHwnd);

        // Convert physical screen coordinates (including negative multi-monitor coordinates) into host client space
        var pt = new POINT { X = screenX, Y = screenY };
        ScreenToClient(hostHwnd, ref pt);

        uint flags = SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_FRAMECHANGED | (insertAfterHwnd == IntPtr.Zero ? SWP_NOZORDER : 0);
        SetWindowPos(hwnd, insertAfterHwnd, pt.X, pt.Y, width, height, flags);
        return true;
    }

    public static void ReassertDesktopZOrder(IntPtr hwnd, IntPtr insertAfterHwnd, int screenX, int screenY, int width, int height, IntPtr hostHwnd)
    {
        if (hwnd == IntPtr.Zero || hostHwnd == IntPtr.Zero || insertAfterHwnd == IntPtr.Zero)
            return;
        if (!IsWindow(hwnd) || !IsWindow(hostHwnd) || !IsWindow(insertAfterHwnd))
            return;

        // Only touch SetWindowPos when z-order or bounds ACTUALLY drifted (prevents DWM desktop icon flicker!)
        bool zOrderOk = GetWindow(insertAfterHwnd, GW_HWNDNEXT) == hwnd;
        bool boundsOk = false;
        if (GetWindowRect(hwnd, out var wr))
            boundsOk = wr.Left == screenX && wr.Top == screenY && (wr.Right - wr.Left) == width && (wr.Bottom - wr.Top) == height;

        if (zOrderOk && boundsOk)
            return;

        var pt = new POINT { X = screenX, Y = screenY };
        ScreenToClient(hostHwnd, ref pt);
        SetWindowPos(hwnd, insertAfterHwnd, pt.X, pt.Y, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    public static void DetachFromDesktop(IntPtr hwnd, IntPtr hostHwnd)
    {
        if (hwnd != IntPtr.Zero && IsWindow(hwnd))
            SetParent(hwnd, IntPtr.Zero);

        if (hostHwnd != IntPtr.Zero && IsWindow(hostHwnd))
            RedrawWindow(hostHwnd, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW);
    }
}

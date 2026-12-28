using System.Text;
using System.Windows.Forms;
using KimiK.App.Interop;

namespace KimiK.App.Services;

public sealed record MonitorInfo(string Id, string DisplayName, bool IsPrimary, int X, int Y, int Width, int Height, int RefreshRateHz)
{
    public bool SameGeometryAs(MonitorInfo other) =>
        string.Equals(Id, other.Id, StringComparison.OrdinalIgnoreCase) &&
        X == other.X && Y == other.Y &&
        Width == other.Width && Height == other.Height;
}

public static class MonitorService
{
    public static int GetRefreshRateHz(string? deviceName)
    {
        try
        {
            var dm = new Win32.DEVMODE
            {
                dmSize = (ushort)System.Runtime.InteropServices.Marshal.SizeOf<Win32.DEVMODE>()
            };
            if (Win32.EnumDisplaySettings(deviceName, Win32.ENUM_CURRENT_SETTINGS, ref dm) && dm.dmDisplayFrequency > 1)
                return (int)dm.dmDisplayFrequency;
        }
        catch { }
        return 60;
    }

    public static int GetHighestRefreshRateHz(IReadOnlyList<MonitorInfo> monitors)
    {
        int best = 60;
        if (monitors.Count == 0)
            return GetRefreshRateHz(null);
        for (int i = 0; i < monitors.Count; i++)
        {
            if (monitors[i].RefreshRateHz > best)
                best = monitors[i].RefreshRateHz;
        }
        return best;
    }

    public static bool LayoutsEqual(IReadOnlyList<MonitorInfo> a, IReadOnlyList<MonitorInfo> b)
    {
        if (a.Count != b.Count)
            return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (!a[i].SameGeometryAs(b[i]))
                return false;
        }
        return true;
    }

    public static IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var screens = Screen.AllScreens;
        var list = new List<MonitorInfo>(screens.Length);

        for (int i = 0; i < screens.Length; i++)
        {
            var s = screens[i];
            var b = s.Bounds;
            int hz = GetRefreshRateHz(s.DeviceName);
            string label = s.Primary
                ? $"Display {i + 1} (Primary · {hz} Hz)"
                : $"Display {i + 1} ({hz} Hz)";

            list.Add(new MonitorInfo(
                Id: s.DeviceName,
                DisplayName: label,
                IsPrimary: s.Primary,
                X: b.X,
                Y: b.Y,
                Width: b.Width,
                Height: b.Height,
                RefreshRateHz: hz));
        }

        return list;
    }

    public static IReadOnlyList<MonitorInfo> ResolveSelected(IReadOnlyList<string> selectedIds)
    {
        var all = GetMonitors();
        if (all.Count == 0)
            return all;

        if (selectedIds.Count == 0)
            return all.Where(m => m.IsPrimary).Take(1).ToList();

        var matches = all.Where(m => selectedIds.Contains(m.Id, StringComparer.OrdinalIgnoreCase)).ToList();
        return matches.Count > 0 ? matches : all.Where(m => m.IsPrimary).Take(1).ToList();
    }
}

public static class FullscreenDetector
{
    private static readonly uint CurrentProcessId = (uint)Environment.ProcessId;

    public static bool IsFullscreenGameOrExclusiveAppRunning()
    {
        try
        {
            if (Win32.SHQueryUserNotificationState(out var state) == 0)
            {
                if (state is Win32.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
                    or Win32.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE)
                {
                    return true;
                }
            }

            var hwnd = Win32.GetForegroundWindow();
            if (hwnd == IntPtr.Zero || !Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd))
                return false;

            Win32.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == CurrentProcessId)
                return false;

            if (!Win32.GetWindowRect(hwnd, out var rect))
                return false;

            var sb = Screen.FromHandle(hwnd).Bounds;
            bool coversMonitor = rect.Left <= sb.Left + 2 &&
                                 rect.Top <= sb.Top + 2 &&
                                 rect.Right >= sb.Right - 2 &&
                                 rect.Bottom >= sb.Bottom - 2;
            if (!coversMonitor)
                return false;

            return !IsShellProcessOrDesktopClass(hwnd, pid);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Returns true when maximized non-shell windows completely cover every active wallpaper monitor
    /// (drops CPU/GPU to ~0% while you're working in Chrome, VS Code, etc.).
    /// </summary>
    public static bool AreMonitorsCoveredByMaximizedWindows(IReadOnlyList<MonitorInfo> wallpaperMonitors)
    {
        if (wallpaperMonitors.Count == 0)
            return false;

        try
        {
            bool[] covered = new bool[wallpaperMonitors.Count];
            int remaining = wallpaperMonitors.Count;

            Win32.EnumWindows((hwnd, _) =>
            {
                if (remaining <= 0)
                    return false;

                if (!Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd) || !Win32.IsZoomed(hwnd))
                    return true;

                Win32.GetWindowThreadProcessId(hwnd, out uint pid);
                if (IsShellProcessOrDesktopClass(hwnd, pid))
                    return true;

                if (!Win32.GetWindowRect(hwnd, out var r))
                    return true;

                for (int i = 0; i < wallpaperMonitors.Count; i++)
                {
                    if (covered[i]) continue;
                    var m = wallpaperMonitors[i];
                    if (r.Left <= m.X + 8 && r.Top <= m.Y + 8 &&
                        r.Right >= m.X + m.Width - 8 && r.Bottom >= m.Y + m.Height - 8)
                    {
                        covered[i] = true;
                        remaining--;
                    }
                }
                return remaining > 0;
            }, IntPtr.Zero);

            return remaining == 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsShellProcessOrDesktopClass(IntPtr hwnd, uint pid)
    {
        var classBuf = new StringBuilder(128);
        int len = Win32.GetClassName(hwnd, classBuf, classBuf.Capacity);
        if (len > 0)
        {
            string cls = classBuf.ToString();
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                return true;
        }

        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
            string name = proc.ProcessName;
            return name.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("SearchHost", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("LockApp", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false; // Window process exited mid-enumeration
        }
    }
}

using KimiK.Core.Models;

namespace KimiK.Core.Visuals;

/// <summary>
/// Judder-free deadline frame pacer for 60 Hz and 144 Hz displays.
/// Avoids uneven frame dropping when capping below monitor refresh (e.g., 60 FPS on 144 Hz).
/// </summary>
public sealed class FramePacer
{
    private double _nextDueSec;
    private bool _initialized;
    private int _lastTargetFps;

    public static int ResolveTargetFps(FrameRateMode mode, int displayHz) => mode switch
    {
        FrameRateMode.Fps60 => 60,
        FrameRateMode.Fps144 => 144,
        _ => displayHz > 0 ? Math.Clamp(displayHz, 30, 240) : 60
    };

    public void Reset()
    {
        _initialized = false;
        _nextDueSec = 0;
    }

    public bool ShouldRender(double nowSec, int targetFps, int displayHz)
    {
        if (targetFps <= 0)
            targetFps = 60;

        if (!_initialized || targetFps != _lastTargetFps)
        {
            _initialized = true;
            _lastTargetFps = targetFps;
            _nextDueSec = nowSec;
        }

        // When target matches or exceeds monitor refresh, ride every vsync tick cleanly
        // so minor callback jitter never drops a frame at 60 Hz or 144 Hz.
        if (displayHz > 0 && targetFps >= displayHz)
        {
            _nextDueSec = nowSec;
            return true;
        }

        double interval = 1.0 / targetFps;
        // Tolerance of 30% of one monitor tick absorbs DWM timestamp jitter when pacing e.g. 60 FPS on 144 Hz
        double tolerance = displayHz > 0 ? (0.30 / displayHz) : 0.002;
        if (nowSec + tolerance < _nextDueSec)
            return false;

        _nextDueSec += interval;
        // Prevent catch-up bursts after sleep, fullscreen pause, or heavy stalls
        if (_nextDueSec < nowSec - interval)
            _nextDueSec = nowSec + interval;

        return true;
    }
}

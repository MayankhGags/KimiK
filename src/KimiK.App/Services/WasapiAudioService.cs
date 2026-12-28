using KimiK.Core.Visuals;
using NAudio.Wave;

namespace KimiK.App.Services;

/// <summary>
/// Captures system OUTPUT audio via WASAPI loopback only (never accesses microphone).
/// Gracefully handles missing/unplugged output devices and falls back to zero energy.
/// </summary>
public sealed class WasapiAudioService : IDisposable
{
    private WasapiLoopbackCapture? _capture;
    private BeatDetector _detector = new(48000);
    private float[] _monoBuffer = new float[2048];
    private readonly object _lock = new();
    private volatile bool _running;
    private DateTimeOffset _lastRetryUtc = DateTimeOffset.MinValue;
    private AudioFrame _latestFrame;

    public AudioFrame LatestFrame
    {
        get
        {
            lock (_lock)
                return _latestFrame;
        }
    }

    public bool IsRunning => _running;

    public void EnsureStarted()
    {
        if (_running)
            return;

        if ((DateTimeOffset.UtcNow - _lastRetryUtc) < TimeSpan.FromSeconds(3))
            return;

        WasapiLoopbackCapture? capture = null;
        try
        {
            Stop();
            capture = new WasapiLoopbackCapture();
            lock (_lock)
                _detector = new BeatDetector(capture.WaveFormat.SampleRate);
            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += OnRecordingStopped;
            capture.StartRecording();
            _capture = capture;
            _running = true;
        }
        catch
        {
            if (capture is not null)
            {
                capture.DataAvailable -= OnDataAvailable;
                capture.RecordingStopped -= OnRecordingStopped;
                try { capture.Dispose(); } catch { }
            }
            _running = false;
            _lastRetryUtc = DateTimeOffset.UtcNow;
            lock (_lock)
                _latestFrame = new AudioFrame(0f, 0f, false, 0f);
        }
    }

    public void Stop()
    {
        _running = false;
        var cap = Interlocked.Exchange(ref _capture, null);
        if (cap is not null)
        {
            cap.DataAvailable -= OnDataAvailable;
            cap.RecordingStopped -= OnRecordingStopped;
            try { cap.StopRecording(); } catch { }
            try { cap.Dispose(); } catch { }
        }
        lock (_lock)
        {
            _detector.Reset();
            _latestFrame = new AudioFrame(0f, 0f, false, 0f);
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        _running = false;
        lock (_lock)
            _latestFrame = new AudioFrame(0f, 0f, false, 0f);
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (sender is not WasapiLoopbackCapture cap || e.BytesRecorded <= 0)
            return;

        var fmt = cap.WaveFormat;
        int channels = Math.Max(1, fmt.Channels);
        int bytesPerSample = Math.Max(2, fmt.BitsPerSample / 8);
        int frameBytes = channels * bytesPerSample;
        int frameCount = e.BytesRecorded / frameBytes;
        if (frameCount <= 0)
            return;

        if (_monoBuffer.Length < frameCount)
            _monoBuffer = new float[frameCount];

        bool isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat ||
                       (fmt.Encoding == WaveFormatEncoding.Extensible && bytesPerSample == 4);

        for (int i = 0; i < frameCount; i++)
        {
            float sum = 0f;
            int frameOffset = i * frameBytes;
            for (int ch = 0; ch < channels; ch++)
            {
                int off = frameOffset + ch * bytesPerSample;
                float sample;
                if (isFloat && bytesPerSample == 4)
                {
                    sample = BitConverter.ToSingle(e.Buffer, off);
                }
                else if (bytesPerSample == 3)
                {
                    int val = e.Buffer[off] | (e.Buffer[off + 1] << 8) | ((sbyte)e.Buffer[off + 2] << 16);
                    sample = val / 8388608f;
                }
                else if (bytesPerSample == 2)
                {
                    sample = BitConverter.ToInt16(e.Buffer, off) / 32768f;
                }
                else
                {
                    sample = 0f;
                }
                sum += sample;
            }
            _monoBuffer[i] = sum / channels;
        }

        lock (_lock)
        {
            if (!_running)
                return;
            _latestFrame = _detector.ProcessSamples(_monoBuffer.AsSpan(0, frameCount));
        }
    }

    public void Dispose() => Stop();
}

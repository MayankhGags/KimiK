namespace KimiK.Core.Visuals;

public readonly record struct AudioFrame(float BassEnergy, float OverallEnergy, bool IsBeat, float Pulse);

/// <summary>
/// Lightweight bass-energy & beat detector designed for WASAPI loopback PCM floats.
/// Runs a low-cost biquad low-pass filter (~160 Hz) instead of heavy full-band FFT allocations.
/// </summary>
public sealed class BeatDetector
{
    private readonly int _sampleRate;
    private readonly float _alphaLp;
    private float _lpState;
    private float _energyHistory;
    private float _pulse;
    private float _cooldownSeconds;

    public BeatDetector(int sampleRate = 48000)
    {
        _sampleRate = Math.Max(8000, sampleRate);
        // One-pole low-pass cutoff ~160 Hz for bass/kick tracking
        double rc = 1.0 / (2.0 * Math.PI * 160.0);
        double dt = 1.0 / _sampleRate;
        _alphaLp = (float)(dt / (rc + dt));
    }

    public AudioFrame ProcessSamples(ReadOnlySpan<float> monoSamples)
    {
        if (monoSamples.Length == 0)
            return new AudioFrame(0f, 0f, false, 0f);

        float frameSec = Math.Clamp(monoSamples.Length / (float)_sampleRate, 0.002f, 0.25f);
        double sumSqAll = 0;
        double sumSqBass = 0;
        float lp = _lpState;

        for (int i = 0; i < monoSamples.Length; i++)
        {
            float s = monoSamples[i];
            sumSqAll += s * s;

            lp += _alphaLp * (s - lp);
            sumSqBass += lp * lp;
        }
        _lpState = lp;

        float overallRms = MathF.Sqrt((float)(sumSqAll / monoSamples.Length));
        float bassRms = MathF.Sqrt((float)(sumSqBass / monoSamples.Length));

        // Normalize into comfortable 0..1 range
        float overall = Math.Clamp(overallRms * 3.0f, 0f, 1f);
        float bass = Math.Clamp(bassRms * 4.2f, 0f, 1f);

        bool isBeat = false;
        _cooldownSeconds = MathF.Max(0f, _cooldownSeconds - frameSec);

        if (bass > 0.14f && bass > _energyHistory * 1.38f + 0.05f && _cooldownSeconds <= 0f)
        {
            isBeat = true;
            _pulse = 1.0f;
            _cooldownSeconds = 0.085f; // ~85ms beat refractory window regardless of buffer size
        }
        else
        {
            // Time-based exponential decay (consistent on 10ms speakers or 40ms Bluetooth buffers)
            float decay = MathF.Exp(-frameSec * 8.2f);
            _pulse = MathF.Max(bass * 0.72f, _pulse * decay);
        }

        float histAlpha = 1f - MathF.Exp(-frameSec * 7.2f);
        _energyHistory += (bass - _energyHistory) * histAlpha;
        return new AudioFrame(bass, overall, isBeat, Math.Clamp(_pulse, 0f, 1f));
    }

    public void Reset()
    {
        _lpState = 0f;
        _energyHistory = 0f;
        _pulse = 0f;
        _cooldownSeconds = 0f;
    }
}

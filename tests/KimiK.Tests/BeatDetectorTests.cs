using KimiK.Core.Visuals;
using Xunit;

namespace KimiK.Tests;

public class BeatDetectorTests
{
    [Fact]
    public void ProcessSamples_SilenceProducesZeroEnergyAndNoBeat()
    {
        var detector = new BeatDetector(sampleRate: 48000);
        var silence = new float[1024];

        var frame = detector.ProcessSamples(silence);

        Assert.Equal(0f, frame.BassEnergy);
        Assert.Equal(0f, frame.OverallEnergy);
        Assert.False(frame.IsBeat);
    }

    [Fact]
    public void ProcessSamples_StrongLowFrequencyKickTriggersBeatAndRaisesEnergy()
    {
        var detector = new BeatDetector(sampleRate: 48000);
        var quiet = new float[1024];
        for (int n = 0; n < 8; n++)
            detector.ProcessSamples(quiet);

        // 80 Hz sine wave kick burst
        var kick = new float[1024];
        for (int i = 0; i < kick.Length; i++)
            kick[i] = 0.85f * MathF.Sin(2f * MathF.PI * 80f * i / 48000f);

        var frame = detector.ProcessSamples(kick);

        Assert.True(frame.BassEnergy > 0.3f);
        Assert.True(frame.IsBeat);
    }

    [Fact]
    public void ProcessSamples_CooldownIsTimeBasedAcrossBufferSizes()
    {
        var detLargeBuf = new BeatDetector(sampleRate: 48000);
        var quiet = new float[2048];
        for (int n = 0; n < 4; n++)
            detLargeBuf.ProcessSamples(quiet);

        // Strong 80 Hz burst lasting ~42.6ms (2048 samples @ 48kHz)
        var kick = new float[2048];
        for (int i = 0; i < kick.Length; i++)
            kick[i] = 0.9f * MathF.Sin(2f * MathF.PI * 80f * i / 48000f);

        Assert.True(detLargeBuf.ProcessSamples(kick).IsBeat);
        // Immediate second burst within ~85ms refractory window should not double-trigger
        Assert.False(detLargeBuf.ProcessSamples(kick).IsBeat);
    }
}

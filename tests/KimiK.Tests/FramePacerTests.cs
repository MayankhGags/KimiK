using KimiK.Core.Models;
using KimiK.Core.Visuals;
using Xunit;

namespace KimiK.Tests;

public class FramePacerTests
{
    [Theory]
    [InlineData(FrameRateMode.Auto, 60, 60)]
    [InlineData(FrameRateMode.Auto, 144, 144)]
    [InlineData(FrameRateMode.Auto, 0, 60)]
    [InlineData(FrameRateMode.Fps60, 144, 60)]
    [InlineData(FrameRateMode.Fps144, 60, 144)]
    public void ResolveTargetFps_MatchesExpectedRate(FrameRateMode mode, int displayHz, int expected)
    {
        Assert.Equal(expected, FramePacer.ResolveTargetFps(mode, displayHz));
    }

    [Fact]
    public void ShouldRender_At144HzDisplayWith144Target_RendersEveryTick()
    {
        var pacer = new FramePacer();
        double dt = 1.0 / 144.0;
        int rendered = 0;
        for (int i = 0; i < 144; i++)
        {
            if (pacer.ShouldRender(i * dt, 144, 144))
                rendered++;
        }
        Assert.Equal(144, rendered);
    }

    [Fact]
    public void ShouldRender_At60TargetOn144HzDisplay_PacesNear60FpsWithoutBursts()
    {
        var pacer = new FramePacer();
        double dt = 1.0 / 144.0;
        int rendered = 0;
        for (int i = 0; i < 144; i++)
        {
            if (pacer.ShouldRender(i * dt, 60, 144))
                rendered++;
        }
        Assert.InRange(rendered, 59, 61);
    }

    [Fact]
    public void ShouldRender_AfterLongPause_DoesNotBurstCatchUpFrames()
    {
        var pacer = new FramePacer();
        Assert.True(pacer.ShouldRender(0.0, 60, 144));
        // Simulate 2 second stall (e.g. fullscreen game)
        Assert.True(pacer.ShouldRender(2.0, 60, 144));
        // Next tick 1/144s later must wait instead of bursting old missed deadlines
        Assert.False(pacer.ShouldRender(2.0 + (1.0 / 144.0), 60, 144));
    }
}

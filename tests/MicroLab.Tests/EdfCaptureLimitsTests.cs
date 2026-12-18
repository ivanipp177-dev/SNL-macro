using MicroLab.Core;
using MicroLab.Imaging;

namespace MicroLab.Tests;

public class EdfCaptureLimitsTests
{
    [Fact]
    public void HighResolutionStopsAtConfigured24Frames()
    {
        long frameBytes = 32L * 1024 * 1024;
        Assert.Equal(24, CountAccepted(frameBytes, 24));
        Assert.Contains("24", EdfCaptureLimits.Admit(24 * frameBytes, frameBytes, 24, 24).StopReason);
    }

    [Fact]
    public void LowResolutionStopsAtConfigured36Frames()
    {
        long frameBytes = 8L * 1024 * 1024;
        Assert.Equal(36, CountAccepted(frameBytes, 36));
        Assert.False(EdfCaptureLimits.Admit(36 * frameBytes, frameBytes, 36, 36).Accept);
    }

    [Fact]
    public void HugeFrameStillStopsAtOneGibibyte()
    {
        long frameBytes = EdfCaptureLimits.HardLimitBytes;
        Assert.False(EdfCaptureLimits.Admit(1, frameBytes, 0, 24).Accept);
    }

    [Fact]
    public void LargestCameraResolutionIsHighAndOthersAreLow()
    {
        Resolution[] available = [new(0, 1920, 1080), new(1, 3840, 2160), new(2, 2592, 1944)];
        Assert.True(EdfCaptureProfile.IsHighResolution(3840, 2160, available));
        Assert.False(EdfCaptureProfile.IsHighResolution(1920, 1080, available));
        Assert.False(EdfCaptureProfile.IsHighResolution(2592, 1944, available));
        Assert.Equal(24, EdfCaptureProfile.ClampFrames(40, highResolution: true));
        Assert.Equal(36, EdfCaptureProfile.ClampFrames(40, highResolution: false));
        Assert.Equal(2, EdfCaptureProfile.ClampFrames(1, highResolution: false));
    }

    [Fact]
    public void IntervalSnapsTo50Milliseconds()
    {
        Assert.Equal(200, EdfCaptureProfile.SnapInterval(200));
        Assert.Equal(300, EdfCaptureProfile.SnapInterval(280));
        Assert.Equal(250, EdfCaptureProfile.SnapInterval(225));
        Assert.Equal(50, EdfCaptureProfile.SnapInterval(10));
        Assert.Equal(2000, EdfCaptureProfile.SnapInterval(5000));
        Assert.Equal(50, EdfCaptureProfile.IntervalChoices()[0]);
        Assert.Equal(2000, EdfCaptureProfile.IntervalChoices()[^1]);
        Assert.Equal(36, EdfCaptureProfile.FrameChoices(false)[^1]);
        Assert.Equal(24, EdfCaptureProfile.FrameChoices(true)[^1]);
    }

    private static int CountAccepted(long frameBytes, int maxFrames)
    {
        long buffered = 0;
        int held = 0;
        while (held < 256 && EdfCaptureLimits.Admit(buffered, frameBytes, held, maxFrames).Accept)
        {
            buffered += frameBytes;
            held++;
        }
        return held;
    }
}

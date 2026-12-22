using MicroLab.Core;
using MicroLab.Imaging;

namespace MicroLab.Imaging.Tests;

public sealed class HdrExposureFusionTests
{
    [Fact]
    public void Merge_PrefersShortExposureForHighlightsAndCompressesClipping()
    {
        var frames = new[]
        {
            Gray(10_000, 128),
            Gray(40_000, 255),
        };

        HdrFusionResult result = HdrExposureFusion.Merge(frames);

        Assert.Equal(1, result.Width);
        Assert.Equal(1, result.Height);
        Assert.Equal(PixelFormat.Gray8, result.Format);
        Assert.InRange(result.Pixels[0], (byte)80, (byte)240);
        Assert.All(result.GainLevels, gain => Assert.Equal(275, gain));
    }

    [Fact]
    public void Merge_WithOnlyShortAndBaseExposureDoesNotAggressivelyLiftShadows()
    {
        var frames = new[]
        {
            Gray(10_000, 3),
            Gray(40_000, 10),
        };

        HdrFusionResult result = HdrExposureFusion.Merge(frames);

        Assert.InRange(result.Pixels[0], (byte)0, (byte)20);
        Assert.Equal(new uint[] { 10_000, 40_000 }, result.ExposureTimesUs);
    }

    private static HdrExposureFrame Gray(uint exposureUs, byte value) =>
        new(1, 1, PixelFormat.Gray8, 1, 275, exposureUs, [value]);
}

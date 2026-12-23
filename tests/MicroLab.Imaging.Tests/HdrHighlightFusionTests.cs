using MicroLab.Core;
using MicroLab.Imaging;

namespace MicroLab.Imaging.Tests;

public sealed class HdrHighlightFusionTests
{
    [Fact]
    public void Merge_UsesBasePlusDoubleShortExposureInMidtones()
    {
        var shortFrame = Gray(10_000, 60);
        var baseFrame = Gray(40_000, 120);

        HdrFusionResult result = HdrHighlightFusion.Merge(baseFrame, shortFrame);

        Assert.Equal((byte)96, result.Pixels[0]);
        Assert.InRange(result.Pixels[0], (byte)0, (byte)255);
    }

    [Fact]
    public void Merge_ReducesGainToNinetyPercentInHighlights()
    {
        var shortFrame = Gray(10_000, 200);
        var baseFrame = Gray(40_000, 200);

        HdrFusionResult result = HdrHighlightFusion.Merge(baseFrame, shortFrame);

        Assert.InRange(result.Pixels[0], (byte)216, (byte)221);
    }

    [Fact]
    public void Merge_FullWhitePairClampsAtEightBitLimitAfterNinetyPercentKReduction()
    {
        var shortFrame = Gray(10_000, 255);
        var baseFrame = Gray(40_000, 255);

        HdrFusionResult result = HdrHighlightFusion.Merge(baseFrame, shortFrame);

        Assert.Equal((byte)255, result.Pixels[0]);
    }

    private static HdrExposureFrame Gray(uint exposureUs, byte value) =>
        new(1, 1, PixelFormat.Gray8, 1, 100, exposureUs, [value]);
}

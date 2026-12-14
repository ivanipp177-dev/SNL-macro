using MicroLab.Calibration;

namespace MicroLab.Calibration.Tests;

public sealed class MicrometerCalibrationAnalyzerTests
{
    [Fact]
    public void Analyze_DetectsSyntheticUniformScaleAndParallelTicks()
    {
        const int width = 512;
        const int height = 256;
        byte[] gray = Enumerable.Repeat((byte)245, width * height).ToArray();
        const int firstX = 96;
        const int spacing = 20;
        const int tickTop = 84;
        const int tickHeight = 88;
        const int tickWidth = 3;
        const int tickCount = 9;

        for (int tick = 0; tick < tickCount; tick++)
        {
            int x0 = firstX + tick * spacing;
            for (int y = tickTop; y < tickTop + tickHeight; y++)
            for (int x = x0; x < x0 + tickWidth; x++)
                gray[y * width + x] = 8;
        }

        MicrometerCalibrationResult result = MicrometerCalibrationAnalyzer.Analyze(gray, width, height);

        Assert.Equal(tickCount, result.DetectedMarks);
        Assert.Equal(8, result.MinimumIntervals);
        Assert.InRange(result.DistanceBetweenExtremeMarksPixels, 159.0, 161.0);
        Assert.InRange(result.MarkPitchPixels, 19.0, 21.0);
        Assert.InRange(result.MicrometersPerPixel, 0.49, 0.51);
        Assert.InRange(Math.Abs(result.ScaleAngleDegrees), 0.0, 1.0);
    }

    [Fact]
    public void Analyze_UsesOneMillimeterPerRulerDivisionWhenRequested()
    {
        const int width = 512;
        const int height = 256;
        byte[] gray = Enumerable.Repeat((byte)245, width * height).ToArray();
        for (int tick = 0; tick < 9; tick++)
        {
            int x0 = 96 + tick * 20;
            for (int y = 84; y < 172; y++)
            for (int x = x0; x < x0 + 3; x++)
                gray[y * width + x] = 8;
        }

        MicrometerCalibrationResult result = MicrometerCalibrationAnalyzer.Analyze(gray, width, height, 1000.0);

        Assert.InRange(result.MicrometersPerPixel, 49.0, 51.0);
    }

    [Fact]
    public void Analyze_RequiresPackedGray8PixelArray()
    {
        Assert.Throws<ArgumentException>(() =>
            MicrometerCalibrationAnalyzer.Analyze(new byte[100], 64, 64));
    }
}

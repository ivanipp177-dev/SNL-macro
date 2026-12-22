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
    public void Analyze_ChoosesRepeatedTickOrientationOverFewLongBorderLines()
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
        foreach (int y0 in new[] { 16, 36, 216, 236 })
        for (int y = y0; y < y0 + 2; y++)
        for (int x = 0; x < width; x++)
            gray[y * width + x] = 8;

        MicrometerCalibrationResult result = MicrometerCalibrationAnalyzer.Analyze(gray, width, height);

        Assert.Equal(8, result.MinimumIntervals);
        Assert.InRange(result.MarkPitchPixels, 19.0, 21.0);
        Assert.InRange(Math.Abs(result.ScaleAngleDegrees), 0.0, 1.0);
    }

    [Fact]
    public void Analyze_PrioritizesThickRulerTicksOverLowContrastGrindingLines()
    {
        const int width = 512;
        const int height = 256;
        byte[] gray = Enumerable.Repeat((byte)245, width * height).ToArray();

        // Fine, low-contrast longitudinal surface marks run horizontally across the frame.
        for (int y = 20; y < height; y += 8)
        for (int x = 0; x < width; x++)
            gray[y * width + x] = 225;

        // Thick transverse ruler ticks are vertical and define a 20 px pitch.
        for (int tick = 0; tick < 9; tick++)
        {
            int x0 = 96 + tick * 20;
            for (int y = 84; y < 172; y++)
            for (int x = x0; x < x0 + 3; x++)
                gray[y * width + x] = 8;
        }

        MicrometerCalibrationResult result = MicrometerCalibrationAnalyzer.Analyze(gray, width, height);

        Assert.Equal(8, result.MinimumIntervals);
        Assert.InRange(result.MarkPitchPixels, 19.0, 21.0);
        Assert.InRange(Math.Abs(result.ScaleAngleDegrees), 0.0, 1.0);
    }

    [Fact]
    public void Analyze_UsesMedianOfMultipleScansToRejectLocalTickEdgeDefect()
    {
        const int width = 512;
        const int height = 256;
        byte[] gray = Enumerable.Repeat((byte)245, width * height).ToArray();
        for (int tick = 0; tick < 9; tick++)
        {
            int x0 = 96 + tick * 20;
            for (int y = 68; y < 188; y++)
            for (int x = x0; x < x0 + 3; x++)
                gray[y * width + x] = 8;
        }
        // A localized one-sided chip widens just one short segment of the first tick.
        for (int y = 112; y < 132; y++)
        for (int x = 99; x < 107; x++)
            gray[y * width + x] = 8;

        MicrometerCalibrationResult result = MicrometerCalibrationAnalyzer.Analyze(gray, width, height);

        Assert.Equal(8, result.MinimumIntervals);
        Assert.InRange(result.MarkPitchPixels, 19.5, 20.5);
        Assert.InRange(result.MicrometersPerPixel, 0.49, 0.51);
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
    public void Analyze_CountsAdjacentGapsIndividuallyInsteadOfRoundingTotalDistance()
    {
        const int width = 2048;
        const int height = 256;
        byte[] gray = Enumerable.Repeat((byte)245, width * height).ToArray();
        int[] positions = [100, 290, 480, 670, 860, 1050, 1260, 1470, 1730];
        foreach (int x0 in positions)
        for (int y = 84; y < 172; y++)
        for (int x = x0; x < x0 + 3; x++)
            gray[y * width + x] = 8;

        MicrometerCalibrationResult result = MicrometerCalibrationAnalyzer.Analyze(gray, width, height, 1000.0);

        Assert.Equal(9, result.DetectedMarks);
        Assert.Equal(8, result.MinimumIntervals);
        Assert.InRange(result.MicrometersPerPixel, 4.90, 4.92);
    }

    [Fact]
    public void Analyze_CountsOneMissingMarkAsDoubleInterval()
    {
        const int width = 2048;
        const int height = 256;
        byte[] gray = Enumerable.Repeat((byte)245, width * height).ToArray();
        // The missing mark between x=500 and x=900 creates one 2x gap.
        int[] positions = [100, 300, 500, 900, 1100, 1300, 1500, 1700];
        foreach (int x0 in positions)
        for (int y = 84; y < 172; y++)
        for (int x = x0; x < x0 + 3; x++)
            gray[y * width + x] = 8;

        MicrometerCalibrationResult result = MicrometerCalibrationAnalyzer.Analyze(gray, width, height);

        Assert.Equal(8, result.DetectedMarks);
        Assert.Equal(8, result.MinimumIntervals);
        Assert.InRange(result.MarkPitchPixels, 199.0, 201.0);
    }

    [Fact]
    public void Analyze_RequiresPackedGray8PixelArray()
    {
        Assert.Throws<ArgumentException>(() =>
            MicrometerCalibrationAnalyzer.Analyze(new byte[100], 64, 64));
    }
}

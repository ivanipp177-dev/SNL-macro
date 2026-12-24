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
    public void Analyze_RejectsExtraParallelStrokeOutsideTickRow()
    {
        const int width = 512;
        const int height = 256;
        byte[] gray = Enumerable.Repeat((byte)245, width * height).ToArray();
        for (int tick = 0; tick < 9; tick++)
        {
            int x0 = 96 + tick * 20;
            for (int y = 84; y < 172; y++)
            for (int x = x0; x < x0 + 3; x++) gray[y * width + x] = 8;
        }
        // A stray mark with the same orientation, but outside the ruler's tick row.
        for (int y = 8; y < 72; y++)
        for (int x = 276; x < 279; x++) gray[y * width + x] = 8;

        MicrometerCalibrationResult result = MicrometerCalibrationAnalyzer.Analyze(gray, width, height);

        Assert.Equal(8, result.MinimumIntervals);
        Assert.InRange(result.MarkPitchPixels, 19.0, 21.0);
        Assert.InRange(result.MicrometersPerPixel, 0.49, 0.51);
    }

    [Fact]
    public void Analyze_PrioritizesThickRulerTicksOverLowContrastGrindingLines()
    {
        const int width = 512;
        const int height = 256;
        byte[] gray = Enumerable.Repeat((byte)245, width * height).ToArray();

        // Low-contrast longitudinal surface marks run horizontally across the frame.
        // Bright clipping should turn them into background before tick detection.
        for (int y = 20; y < height; y += 8)
        for (int x = 0; x < width; x++)
            gray[y * width + x] = 180;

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
    public void Analyze_DoesNotSplitRegularTickGapsIntoTextureSizedSubdivisions()
    {
        const int width = 1024;
        const int height = 256;
        byte[] gray = Enumerable.Repeat((byte)245, width * height).ToArray();
        // Seven genuine ticks. A spurious extra line halfway through one interval must not
        // change the physical pitch or inflate the interval count.
        int[] positions = [100, 200, 300, 400, 500, 600, 650, 700];
        foreach (int x0 in positions)
        for (int y = 84; y < 172; y++)
        for (int x = x0; x < x0 + 3; x++)
            gray[y * width + x] = 8;

        MicrometerCalibrationResult result = MicrometerCalibrationAnalyzer.Analyze(gray, width, height);

        Assert.Equal(7, result.DetectedMarks);
        Assert.Equal(6, result.MinimumIntervals);
        Assert.InRange(result.MarkPitchPixels, 99.0, 101.0);
        Assert.InRange(result.MicrometersPerPixel, 0.099, 0.101);
    }

    [Fact]
    public void Analyze_RetainsLongAndShortTicksWithSharedBaseline()
    {
        const int width = 512;
        const int height = 256;
        byte[] gray = Enumerable.Repeat((byte)245, width * height).ToArray();
        const int tickCount = 9;
        for (int tick = 0; tick < tickCount; tick++)
        {
            int x0 = 96 + tick * 20;
            int top = tick % 3 == 0 ? 42 : 102;
            for (int y = top; y < 190; y++)
            for (int x = x0; x < x0 + 3; x++)
                gray[y * width + x] = 8;
        }

        MicrometerCalibrationResult result = MicrometerCalibrationAnalyzer.Analyze(gray, width, height);

        Assert.Equal(tickCount, result.DetectedMarks);
        Assert.Equal(tickCount - 1, result.MinimumIntervals);
        Assert.InRange(result.MarkPitchPixels, 19.0, 21.0);
    }

    [Fact]
    public void Analyze_ScalesBlurSearchForHigherResolutionWithSameFieldOfView()
    {
        const int width = 2048;
        const int height = 1024;
        byte[] gray = Enumerable.Repeat((byte)245, width * height).ToArray();
        // Four-times larger rendition of a regular ruler image, with thin surface grooves.
        for (int y = 16; y < height; y += 32)
        for (int x = 0; x < width; x++)
            gray[y * width + x] = 225;
        for (int tick = 0; tick < 9; tick++)
        {
            int x0 = 384 + tick * 80;
            for (int y = 336; y < 688; y++)
            for (int x = x0; x < x0 + 12; x++)
                gray[y * width + x] = 8;
        }

        MicrometerCalibrationResult result = MicrometerCalibrationAnalyzer.Analyze(gray, width, height);

        Assert.Equal(9, result.DetectedMarks);
        Assert.Equal(8, result.MinimumIntervals);
        Assert.InRange(result.MarkPitchPixels, 79.0, 81.0);
    }

    [Fact]
    public void Analyze_RejectsThinParallelTextureBetweenThickTicks()
    {
        const int width = 1024;
        const int height = 512;
        byte[] gray = Enumerable.Repeat((byte)245, width * height).ToArray();
        for (int tick = 0; tick < 9; tick++)
        {
            int x0 = 192 + tick * 80;
            for (int y = 168; y < 344; y++)
            for (int x = x0; x < x0 + 10; x++)
                gray[y * width + x] = 8;
        }
        // Fine, narrow scratches run parallel to the ruler ticks between the real marks.
        for (int scratch = 0; scratch < 8; scratch++)
        {
            int x = 232 + scratch * 80;
            for (int y = 180; y < 332; y++)
                gray[y * width + x] = 80;
        }

        MicrometerCalibrationResult result = MicrometerCalibrationAnalyzer.Analyze(gray, width, height);

        Assert.Equal(9, result.DetectedMarks);
        Assert.Equal(8, result.MinimumIntervals);
        Assert.InRange(result.MarkPitchPixels, 79.0, 81.0);
    }

    [Fact]
    public void Analyze_UsesStrokeCentersWhenExtremeMarksHaveDifferentWidths()
    {
        const int width = 768;
        const int height = 256;
        byte[] gray = Enumerable.Repeat((byte)245, width * height).ToArray();
        int[] widths = [6, 10, 14, 8, 12, 6, 14, 10, 8];
        for (int tick = 0; tick < widths.Length; tick++)
        {
            int centerX = 120 + tick * 40;
            int strokeWidth = widths[tick];
            int startX = centerX - strokeWidth / 2;
            for (int y = 84; y < 172; y++)
            for (int x = startX; x < startX + strokeWidth; x++)
                gray[y * width + x] = x < centerX ? (byte)20 : (byte)45;
        }

        MicrometerCalibrationResult result = MicrometerCalibrationAnalyzer.Analyze(gray, width, height);

        Assert.Equal(widths.Length, result.DetectedMarks);
        Assert.Equal(widths.Length - 1, result.MinimumIntervals);
        Assert.InRange(result.DistanceBetweenExtremeMarksPixels, 319.0, 321.0);
        Assert.InRange(result.MicrometersPerPixel, 0.249, 0.251);
    }

    [Fact]
    public void Analyze_RequiresPackedGray8PixelArray()
    {
        Assert.Throws<ArgumentException>(() =>
            MicrometerCalibrationAnalyzer.Analyze(new byte[100], 64, 64));
    }
}

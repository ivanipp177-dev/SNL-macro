using MicroLab.Core;
using MicroLab.Imaging;

namespace MicroLab.Imaging.Tests;

public sealed class EdfFocusStackerTests
{
    [Fact]
    public void SingleFrameStackIsPixelIdenticalAndLeavesSourceBufferUntouched()
    {
        const int width = 128;
        const int height = 96;
        byte[] source = new byte[width * height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
            source[y * width + x] = (byte)(((x / 4 + y / 4) % 2 == 0) ? 230 : 24);
        byte[] original = source.ToArray();
        var frame = new EdfCaptureFrame(width, height, PixelFormat.Gray8, width,
            7, DateTimeOffset.UtcNow, 1, 1.0, source);

        EdfPreprocessingReport alignment = EdfStackPreprocessor.Analyze([frame]);
        EdfStackedImage result = EdfFocusStacker.Stack([frame], alignment);

        Assert.Equal(original, source);
        Assert.Equal(source, result.Pixels);
        Assert.Equal(0, alignment.Frames[0].AlignmentShiftX);
        Assert.Equal(0, alignment.Frames[0].AlignmentShiftY);
        Assert.Equal(0, result.ReferenceFrameIndex);
    }

    [Theory]
    [InlineData(EdfAlignmentAlgorithm.DirectReference)]
    [InlineData(EdfAlignmentAlgorithm.NeighborFallback)]
    [InlineData(EdfAlignmentAlgorithm.MonotonicNeighbor)]
    public void AnalyzeReportsTheSelectedAlignmentAlgorithm(EdfAlignmentAlgorithm algorithm)
    {
        const int width = 96;
        const int height = 72;
        byte[] pixels = new byte[width * height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
            pixels[y * width + x] = (byte)((x * 17 + y * 31 + (x * y) % 97) & 0xff);
        var frame = new EdfCaptureFrame(width, height, PixelFormat.Gray8, width,
            1, DateTimeOffset.UtcNow, 1, 1.0, pixels);

        EdfPreprocessingReport report = EdfStackPreprocessor.Analyze([frame], algorithm);

        Assert.Equal(algorithm, report.Algorithm);
    }

    [Fact]
    public void StackCompensatesKnownTranslationAndKeepsOriginalFrames()
    {
        const int width = 256;
        const int height = 192;
        const int movedRight = 12;
        const int movedUp = 8;
        var random = new Random(17);
        byte[] referencePixels = new byte[width * height];
        for (int cellY = 0; cellY < height / 4; cellY++)
        for (int cellX = 0; cellX < width / 4; cellX++)
        {
            byte value = (byte)random.Next(20, 236);
            for (int y = cellY * 4; y < cellY * 4 + 4; y++)
            for (int x = cellX * 4; x < cellX * 4 + 4; x++)
                referencePixels[y * width + x] = value;
        }

        byte[] movedPixels = Enumerable.Repeat((byte)128, width * height).ToArray();
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int movedX = x + movedRight;
            int movedY = y - movedUp;
            if ((uint)movedX < width && (uint)movedY < height)
                movedPixels[movedY * width + movedX] = referencePixels[y * width + x];
        }

        byte[] originalReference = referencePixels.ToArray();
        byte[] originalMoved = movedPixels.ToArray();
        EdfCaptureFrame[] frames =
        [
            new(width, height, PixelFormat.Gray8, width, 10, DateTimeOffset.UtcNow, 2, 1.0, referencePixels),
            new(width, height, PixelFormat.Gray8, width, 11, DateTimeOffset.UtcNow.AddMilliseconds(200), 2, 1.0, movedPixels),
        ];

        EdfPreprocessingReport alignment = EdfStackPreprocessor.Analyze(frames);
        int movingIndex = alignment.ReferenceFrameIndex == 0 ? 1 : 0;
        int expectedX = movingIndex == 1 ? -movedRight : movedRight;
        int expectedY = movingIndex == 1 ? movedUp : -movedUp;
        Assert.Equal(expectedX, alignment.Frames[movingIndex].AlignmentShiftX);
        Assert.Equal(expectedY, alignment.Frames[movingIndex].AlignmentShiftY);
        Assert.True(alignment.Frames[movingIndex].AlignmentCorrelation > 0.95);

        EdfStackedImage stacked = EdfFocusStacker.Stack(frames, alignment);

        Assert.Equal(originalReference, referencePixels);
        Assert.Equal(originalMoved, movedPixels);
        byte[] expectedStackView = frames[alignment.ReferenceFrameIndex].Pixels;
        for (int y = 32; y < height - 32; y++)
        for (int x = 32; x < width - 32; x++)
            Assert.Equal(expectedStackView[y * width + x], stacked.Pixels[y * stacked.Stride + x]);
    }
}

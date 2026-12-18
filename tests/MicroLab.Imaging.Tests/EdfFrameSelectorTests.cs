using MicroLab.Core;
using MicroLab.Imaging;

namespace MicroLab.Imaging.Tests;

public sealed class EdfFrameSelectorTests
{
    [Fact]
    public void IdenticalFramesKeepOnlyTheFirstAndDoNotTouchSource()
    {
        byte[] pixels = Pattern(160, 120, bandRow: 40);
        byte[] original = pixels.ToArray();
        EdfCaptureFrame[] frames =
        [
            Frame(pixels, 1),
            Frame(pixels.ToArray(), 2),
            Frame(pixels.ToArray(), 3),
        ];

        EdfFrameSelection selection = EdfFrameSelector.Select(frames);

        Assert.Equal(3, selection.CapturedCount);
        Assert.Equal(2, selection.ExcludedCount);
        Assert.Single(selection.Frames);
        Assert.Same(frames[0], selection.Frames[0]);
        Assert.Equal(original, pixels);
    }

    [Fact]
    public void SmallHandShiftStillCountsAsTheSameFrame()
    {
        byte[] reference = Pattern(160, 120, bandRow: 40);
        byte[] shifted = Shift(reference, 160, 120, 8, 0);
        EdfCaptureFrame[] frames = [Frame(reference, 1), Frame(shifted, 2)];

        EdfFrameSelection selection = EdfFrameSelector.Select(frames);

        Assert.Equal(1, selection.ExcludedCount);
        Assert.Single(selection.Frames);
    }

    [Fact]
    public void DifferentBlurGradientIsKeptEvenWithoutASharpRegion()
    {
        byte[] near = SoftGradient(160, 120, brighterAtTop: true);
        byte[] far = SoftGradient(160, 120, brighterAtTop: false);
        EdfCaptureFrame[] frames = [Frame(near, 1), Frame(far, 2)];

        EdfFrameSelection selection = EdfFrameSelector.Select(frames);

        Assert.Equal(0, selection.ExcludedCount);
        Assert.Equal(2, selection.Frames.Count);
    }

    [Fact]
    public void ReturnSweepDropsTheRepeatedPlane()
    {
        byte[] first = Pattern(160, 120, bandRow: 20);
        byte[] second = Pattern(160, 120, bandRow: 70);
        EdfCaptureFrame[] frames =
        [
            Frame(first, 1),
            Frame(second, 2),
            Frame(first.ToArray(), 3),
        ];

        EdfFrameSelection selection = EdfFrameSelector.Select(frames);

        Assert.Equal(1, selection.ExcludedCount);
        Assert.Equal(2, selection.Frames.Count);
        Assert.Same(frames[0], selection.Frames[0]);
        Assert.Same(frames[1], selection.Frames[1]);
    }

    private static EdfCaptureFrame Frame(byte[] pixels, long sequence) =>
        new(160, 120, PixelFormat.Gray8, 160, sequence, DateTimeOffset.UnixEpoch, 10, 1.0, pixels);

    private static byte[] Pattern(int width, int height, int bandRow)
    {
        var pixels = new byte[width * height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            byte value = 48;
            if (y >= bandRow && y < bandRow + 16)
                value = (byte)(180 + (x / 8) % 2 * 40);
            pixels[y * width + x] = value;
        }

        return pixels;
    }

    private static byte[] SoftGradient(int width, int height, bool brighterAtTop)
    {
        var pixels = new byte[width * height];
        for (int y = 0; y < height; y++)
        {
            int level = brighterAtTop ? 40 + y * 140 / height : 180 - y * 140 / height;
            for (int x = 0; x < width; x++)
                pixels[y * width + x] = (byte)level;
        }

        return pixels;
    }

    private static byte[] Shift(byte[] source, int width, int height, int shiftX, int shiftY)
    {
        var shifted = new byte[source.Length];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int fromX = x - shiftX;
            int fromY = y - shiftY;
            shifted[y * width + x] = (uint)fromX < (uint)width && (uint)fromY < (uint)height
                ? source[fromY * width + fromX]
                : source[y * width + x];
        }

        return shifted;
    }
}

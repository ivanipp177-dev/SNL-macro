using MicroLab.Core;

namespace MicroLab.Imaging;

/// <summary>
/// Кадры, оставленные для слияния. Исходный буфер не копируется и не изменяется.
/// </summary>
public sealed class EdfFrameSelection
{
    public EdfFrameSelection(IReadOnlyList<EdfCaptureFrame> frames, int capturedCount, int excludedCount)
    {
        Frames = frames;
        CapturedCount = capturedCount;
        ExcludedCount = excludedCount;
    }

    public IReadOnlyList<EdfCaptureFrame> Frames { get; }
    public int CapturedCount { get; }
    public int ExcludedCount { get; }

    public string Summary => ExcludedCount == 0
        ? $"Отбор кадров: все {CapturedCount} различны, совпадающих нет."
        : $"Отбор кадров: снято {CapturedCount}, в слияние {Frames.Count}, исключено совпадающих {ExcludedCount}. Исходный стек не изменён.";
}

/// <summary>
/// Перед сборкой убирает кадры, совпадающие с уже отобранным, с учётом небольшого сдвига руки.
/// Абсолютная резкость не используется: на вертикальной поверхности кадр может не иметь резкой
/// области, но отличаться распределением размытия. Такой кадр сохраняется.
/// </summary>
public static class EdfFrameSelector
{
    private const int DownsampleFactor = 8;
    private const int SearchRadius = 2;
    private const double GlobalDifferenceLimit = 4.0;
    private const double LocalDifferenceLimit = 8.0;
    private const int TileColumns = 8;
    private const int TileRows = 6;

    public static EdfFrameSelection Select(IReadOnlyList<EdfCaptureFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count == 0)
            return new EdfFrameSelection([], 0, 0);

        EdfCaptureFrame first = frames[0];
        for (int index = 1; index < frames.Count; index++)
        {
            if (frames[index].Width != first.Width || frames[index].Height != first.Height ||
                frames[index].Format != first.Format)
                throw new InvalidOperationException("В стеке смешаны кадры с разными размерами или форматами пикселей.");
        }

        if (frames.Count == 1)
            return new EdfFrameSelection(frames.ToArray(), 1, 0);

        var reduced = new byte[frames.Count][];
        int width = 0;
        int height = 0;
        for (int index = 0; index < frames.Count; index++)
        {
            reduced[index] = Reduce(frames[index], out width, out height);
        }

        var kept = new List<int> { 0 };
        for (int index = 1; index < frames.Count; index++)
        {
            bool coincides = false;
            foreach (int keptIndex in kept)
            {
                if (Coincides(reduced[keptIndex], reduced[index], width, height))
                {
                    coincides = true;
                    break;
                }
            }

            if (!coincides)
                kept.Add(index);
        }

        var selected = new EdfCaptureFrame[kept.Count];
        for (int index = 0; index < kept.Count; index++)
            selected[index] = frames[kept[index]];
        return new EdfFrameSelection(selected, frames.Count, frames.Count - selected.Length);
    }

    private static bool Coincides(byte[] left, byte[] right, int width, int height)
    {
        // Quick check for byte-identical frames
        if (left.AsSpan().SequenceEqual(right.AsSpan()))
            return true;

        int bestX = 0;
        int bestY = 0;
        double bestMean = double.MaxValue;
        for (int dy = -SearchRadius; dy <= SearchRadius; dy++)
        for (int dx = -SearchRadius; dx <= SearchRadius; dx++)
        {
            double mean = MeanDifference(left, right, width, height, dx, dy, step: 1);
            if (mean < bestMean)
            {
                bestMean = mean;
                bestX = dx;
                bestY = dy;
            }
        }

        if (bestMean > GlobalDifferenceLimit)
            return false;
        return MaxTileDifference(left, right, width, height, bestX, bestY) <= LocalDifferenceLimit;
    }

    private static double MaxTileDifference(byte[] left, byte[] right, int width, int height, int shiftX, int shiftY)
    {
        int columns = Math.Min(TileColumns, width);
        int rows = Math.Min(TileRows, height);
        double worst = 0;
        for (int tileY = 0; tileY < rows; tileY++)
        for (int tileX = 0; tileX < columns; tileX++)
        {
            int x0 = tileX * width / columns;
            int x1 = (tileX + 1) * width / columns;
            int y0 = tileY * height / rows;
            int y1 = (tileY + 1) * height / rows;
            long difference = 0;
            long count = 0;
            for (int y = y0; y < y1; y++)
            {
                int otherY = y + shiftY;
                if ((uint)otherY >= (uint)height)
                    continue;
                for (int x = x0; x < x1; x++)
                {
                    int otherX = x + shiftX;
                    if ((uint)otherX >= (uint)width)
                        continue;
                    difference += Math.Abs(left[y * width + x] - right[otherY * width + otherX]);
                    count++;
                }
            }

            if (count == 0)
                continue;
            worst = Math.Max(worst, difference / (double)count);
        }

        return worst;
    }

    private static double MeanDifference(byte[] left, byte[] right, int width, int height,
        int shiftX, int shiftY, int step)
    {
        long difference = 0;
        long count = 0;
        for (int y = 0; y < height; y += step)
        {
            int otherY = y + shiftY;
            if ((uint)otherY >= (uint)height)
                continue;
            for (int x = 0; x < width; x += step)
            {
                int otherX = x + shiftX;
                if ((uint)otherX >= (uint)width)
                    continue;
                difference += Math.Abs(left[y * width + x] - right[otherY * width + otherX]);
                count++;
            }
        }

        return count == 0 ? double.MaxValue : difference / (double)count;
    }

    private static byte[] Reduce(EdfCaptureFrame frame, out int width, out int height)
    {
        int bytesPerPixel = frame.Format.BytesPerPixel();
        if (frame.Stride < frame.Width * bytesPerPixel ||
            frame.Pixels.Length < checked(frame.Stride * frame.Height))
            throw new InvalidOperationException($"Повреждён буфер кадра #{frame.Sequence}.");

        width = Math.Max(1, frame.Width / DownsampleFactor);
        height = Math.Max(1, frame.Height / DownsampleFactor);
        var gray = new byte[checked(width * height)];
        byte[] source = frame.Pixels;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int sum = 0;
            int count = 0;
            int sourceX = x * frame.Width / width;
            int sourceY = y * frame.Height / height;
            int sourceX1 = Math.Min(frame.Width, (x + 1) * frame.Width / width);
            int sourceY1 = Math.Min(frame.Height, (y + 1) * frame.Height / height);
            for (int pixelY = sourceY; pixelY < sourceY1; pixelY++)
            for (int pixelX = sourceX; pixelX < sourceX1; pixelX++)
            {
                int offset = pixelY * frame.Stride + pixelX * bytesPerPixel;
                sum += frame.Format switch
                {
                    PixelFormat.Gray8 => source[offset],
                    PixelFormat.Bgr24 or PixelFormat.Bgr32 =>
                        (source[offset + 2] * 77 + source[offset + 1] * 150 + source[offset] * 29) >> 8,
                    _ => throw new InvalidOperationException($"Формат пикселей {frame.Format} не поддерживается отбором EDF."),
                };
                count++;
            }

            gray[y * width + x] = (byte)(sum / Math.Max(1, count));
        }

        return gray;
    }
}

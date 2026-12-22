using MicroLab.Core;

namespace MicroLab.Imaging;

/// <summary>Новый результат EDF; он отделён от исходного временного стека.</summary>
public sealed record EdfProcessingStageTiming(string Stage, double DurationMilliseconds);

public sealed record EdfFrameDisplacement(int FrameIndex, double X, double Y);

public sealed record EdfStackedImage(
    int Width,
    int Height,
    PixelFormat Format,
    int Stride,
    byte[] Pixels,
    int FrameCount,
    int FramesUsed,
    int ReferenceFrameIndex)
{
    public string MethodName { get; init; } = "MicroLab EDF";
    public IReadOnlyList<EdfFrameDisplacement> Displacements { get; init; } = [];
    public IReadOnlyList<EdfProcessingStageTiming> StageTimings { get; init; } = [];
}

/// <summary>
/// Базовый EDF-фьюжн: применяет измеренные трансляционные сдвиги и выбирает для небольших
/// блоков источник с наибольшей локальной резкостью. Для сглаживания границ допускает
/// соседний по резкости кадр в пределах заданного допуска; смешивания пикселей нет.
/// </summary>
public static class EdfFocusStacker
{
    private const int DownsampleFactor = 4;
    private const int FocusWindowRadius = 2;
    // A nearby focus plane may fill a fragmented label only when its local sharpness
    // is at least this fraction of the best candidate. Pixels are never blended.
    private const float FocusScoreTolerance = 0.12f;

    public static EdfStackedImage Stack(IReadOnlyList<EdfCaptureFrame> frames,
        EdfPreprocessingReport alignment)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(alignment);
        if (frames.Count == 0 || frames.Count != alignment.Frames.Count)
            throw new InvalidOperationException("Число исходных кадров не совпадает с результатом анализа сдвигов.");

        EdfCaptureFrame first = frames[0];
        int bytesPerPixel = first.Format.BytesPerPixel();
        if (frames.Any(frame => frame.Width != first.Width || frame.Height != first.Height || frame.Format != first.Format))
            throw new InvalidOperationException("EDF-стекинг требует одинаковых размеров и формата всех кадров.");
        for (int i = 0; i < frames.Count; i++)
            if (frames[i].Sequence != alignment.Frames[i].Sequence)
                throw new InvalidOperationException("Стек изменился после оценки сдвигов. Выполните предварительный анализ заново.");

        int mapWidth = first.Width / DownsampleFactor;
        int mapHeight = first.Height / DownsampleFactor;
        if (mapWidth < 16 || mapHeight < 16)
            throw new InvalidOperationException("Кадры слишком малы для EDF-стекинга.");

        int mapLength = checked(mapWidth * mapHeight);
        var bestScores = new float[mapLength];
        Array.Fill(bestScores, float.NegativeInfinity);
        var runnerUpScores = new float[mapLength];
        Array.Fill(runnerUpScores, float.NegativeInfinity);
        var selectedFrames = new short[mapLength];
        Array.Fill(selectedFrames, (short)-1);
        var runnerUpFrames = new short[mapLength];
        Array.Fill(runnerUpFrames, (short)-1);

        for (int frameIndex = 0; frameIndex < frames.Count; frameIndex++)
        {
            EdfCaptureFrame frame = frames[frameIndex];
            EdfFramePreprocessingResult alignmentRow = alignment.Frames[frameIndex];
            if (frameIndex != alignment.ReferenceFrameIndex &&
                (alignmentRow.SearchLimitReached || alignmentRow.AlignmentCorrelation < 0.10))
                continue;
            byte[] gray = ToReducedGray(frame, bytesPerPixel, mapWidth, mapHeight);
            long[] integral = BuildLaplacianIntegral(gray, mapWidth, mapHeight);
            int shiftX = alignmentRow.AlignmentShiftX / DownsampleFactor;
            int shiftY = alignmentRow.AlignmentShiftY / DownsampleFactor;

            for (int y = 0; y < mapHeight; y++)
            for (int x = 0; x < mapWidth; x++)
            {
                int sourceX = x - shiftX;
                int sourceY = y - shiftY;
                if (sourceX < FocusWindowRadius + 1 || sourceY < FocusWindowRadius + 1 ||
                    sourceX >= mapWidth - FocusWindowRadius - 1 || sourceY >= mapHeight - FocusWindowRadius - 1)
                    continue;

                float score = LocalLaplacianScore(integral, mapWidth, mapHeight, sourceX, sourceY);
                int index = y * mapWidth + x;
                if (score > bestScores[index])
                {
                    runnerUpScores[index] = bestScores[index];
                    runnerUpFrames[index] = selectedFrames[index];
                    bestScores[index] = score;
                    selectedFrames[index] = checked((short)frameIndex);
                }
                else if (score > runnerUpScores[index])
                {
                    runnerUpScores[index] = score;
                    runnerUpFrames[index] = checked((short)frameIndex);
                }
            }
        }

        SmoothLabels(selectedFrames, bestScores, runnerUpScores, runnerUpFrames, mapWidth, mapHeight);
        int framesUsed = selectedFrames.Where(index => index >= 0).Distinct().Count();
        int outputStride = checked(first.Width * bytesPerPixel);
        var output = new byte[checked(outputStride * first.Height)];
        EdfFramePreprocessingResult reference = alignment.Frames[alignment.ReferenceFrameIndex];

        for (int y = 0; y < first.Height; y++)
        for (int x = 0; x < first.Width; x++)
        {
            int selectedIndex = selectedFrames[(y / DownsampleFactor) * mapWidth + x / DownsampleFactor];
            if (selectedIndex < 0) selectedIndex = alignment.ReferenceFrameIndex;
            EdfCaptureFrame source = frames[selectedIndex];
            EdfFramePreprocessingResult row = alignment.Frames[selectedIndex];
            int sourceX = x - row.AlignmentShiftX;
            int sourceY = y - row.AlignmentShiftY;
            if (sourceX < 0 || sourceY < 0 || sourceX >= source.Width || sourceY >= source.Height)
            {
                source = frames[alignment.ReferenceFrameIndex];
                row = reference;
                sourceX = x - row.AlignmentShiftX;
                sourceY = y - row.AlignmentShiftY;
            }

            int sourceOffset = sourceY * source.Stride + sourceX * bytesPerPixel;
            int targetOffset = y * outputStride + x * bytesPerPixel;
            Buffer.BlockCopy(source.Pixels, sourceOffset, output, targetOffset, bytesPerPixel);
        }

        return new EdfStackedImage(first.Width, first.Height, first.Format, outputStride,
            output, frames.Count, framesUsed, alignment.ReferenceFrameIndex);
    }

    private static byte[] ToReducedGray(EdfCaptureFrame frame, int bytesPerPixel, int width, int height)
    {
        if (frame.Stride < frame.Width * bytesPerPixel ||
            frame.Pixels.Length < checked(frame.Stride * frame.Height))
            throw new InvalidOperationException($"Повреждён буфер кадра #{frame.Sequence}.");

        var gray = new byte[checked(width * height)];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int sum = 0;
            int sourceX = x * DownsampleFactor;
            int sourceY = y * DownsampleFactor;
            for (int dy = 0; dy < DownsampleFactor; dy++)
            for (int dx = 0; dx < DownsampleFactor; dx++)
            {
                int offset = (sourceY + dy) * frame.Stride + (sourceX + dx) * bytesPerPixel;
                int value = frame.Format switch
                {
                    PixelFormat.Gray8 => frame.Pixels[offset],
                    PixelFormat.Bgr24 or PixelFormat.Bgr32 =>
                        (frame.Pixels[offset + 2] * 77 + frame.Pixels[offset + 1] * 150 + frame.Pixels[offset] * 29) >> 8,
                    _ => throw new InvalidOperationException($"Формат пикселей {frame.Format} не поддерживается."),
                };
                sum += value;
            }
            gray[y * width + x] = (byte)(sum / (DownsampleFactor * DownsampleFactor));
        }
        return gray;
    }

    private static long[] BuildLaplacianIntegral(byte[] gray, int width, int height)
    {
        int integralStride = width + 1;
        var integral = new long[checked(integralStride * (height + 1))];
        for (int y = 1; y < height - 1; y++)
        {
            long rowSum = 0;
            for (int x = 1; x < width - 1; x++)
            {
                int index = y * width + x;
                int laplacian = Math.Abs(4 * gray[index] - gray[index - 1] - gray[index + 1] -
                    gray[index - width] - gray[index + width]);
                rowSum += laplacian;
                integral[y * integralStride + x + 1] =
                    integral[(y - 1) * integralStride + x + 1] + rowSum;
            }
        }
        return integral;
    }

    private static float LocalLaplacianScore(long[] integral, int width, int height, int x, int y)
    {
        int radius = FocusWindowRadius;
        int stride = width + 1;
        int left = x - radius;
        int right = x + radius + 1;
        int top = y - radius;
        int bottom = y + radius + 1;
        long sum = integral[bottom * stride + right] - integral[top * stride + right] -
            integral[bottom * stride + left] + integral[top * stride + left];
        return sum / (float)((radius * 2 + 1) * (radius * 2 + 1));
    }

    private static void SmoothLabels(short[] labels, float[] bestScores, float[] runnerUpScores,
        short[] runnerUpFrames, int width, int height)
    {
        var smoothed = new short[labels.Length];
        Span<short> values = stackalloc short[9];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int count = 0;
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int nx = x + dx, ny = y + dy;
                if ((uint)nx >= (uint)width || (uint)ny >= (uint)height) continue;
                short value = labels[ny * width + nx];
                if (value >= 0) values[count++] = value;
            }
            short best = labels[y * width + x];
            int bestCount = 0;
            for (int i = 0; i < count; i++)
            {
                int frequency = 0;
                for (int j = 0; j < count; j++)
                    if (values[i] == values[j]) frequency++;
                if (frequency > bestCount)
                {
                    best = values[i];
                    bestCount = frequency;
                }
            }
            int pixelIndex = y * width + x;
            short current = labels[pixelIndex];
            bool isCurrentBest = best == current;
            bool isAcceptableRunnerUp = best == runnerUpFrames[pixelIndex] &&
                runnerUpFrames[pixelIndex] >= 0 &&
                runnerUpScores[pixelIndex] >= bestScores[pixelIndex] * (1.0f - FocusScoreTolerance);
            smoothed[pixelIndex] = isCurrentBest || isAcceptableRunnerUp ? best : current;
        }
        Array.Copy(smoothed, labels, smoothed.Length);
    }
}

using MicroLab.Core;

namespace MicroLab.Imaging;

/// <summary>Аналитика одного исходного EDF-кадра. Сдвиг задаёт коррекцию для совмещения с эталоном.</summary>
public sealed record EdfFramePreprocessingResult(
    int FrameIndex,
    long Sequence,
    DateTimeOffset Timestamp,
    double SharpnessScore,
    int AlignmentShiftX,
    int AlignmentShiftY,
    double AlignmentCorrelation,
    double SimilarityToReference,
    bool IsReference,
    bool IsNearDuplicate,
    bool SearchLimitReached)
{
    public int FrameNumber => FrameIndex + 1;
    public string TimeLabel => Timestamp.ToString("HH:mm:ss.fff");
    public string SharpnessLabel => SharpnessScore.ToString("0.00");
    public string ShiftLabel => $"{AlignmentShiftX:+#;-#;0}, {AlignmentShiftY:+#;-#;0} px";
    public string CorrelationLabel => AlignmentCorrelation.ToString("0.000");
    public string SimilarityLabel => $"{SimilarityToReference:P1}";
    public string Note => IsReference ? "Эталон (самый резкий)" :
        SearchLimitReached ? "Сдвиг на границе поиска; оценка неполная" :
        IsNearDuplicate ? "Почти совпадает с эталоном" : string.Empty;
}

public enum EdfAlignmentAlgorithm
{
    DirectReference = 1,
    NeighborFallback = 2,
    MonotonicNeighbor = 3,
}

/// <summary>Результат предварительного анализа; исходные EDF-кадры не изменяются.</summary>
public sealed record EdfPreprocessingReport(
    int Width,
    int Height,
    int ReferenceFrameIndex,
    EdfAlignmentAlgorithm Algorithm,
    IReadOnlyList<EdfFramePreprocessingResult> Frames)
{
    public int NearDuplicateCount => Frames.Count(frame => frame.IsNearDuplicate);
    public int UncertainAlignmentCount => Frames.Count(frame => frame.SearchLimitReached);
    public string AlgorithmName => Algorithm switch
    {
        EdfAlignmentAlgorithm.DirectReference => "прямое совмещение с эталоном",
        EdfAlignmentAlgorithm.NeighborFallback => "опора на соседние кадры при слабом совпадении",
        EdfAlignmentAlgorithm.MonotonicNeighbor => "соседние кадры + монотонная траектория",
        _ => "неизвестный алгоритм",
    };
    public string Summary =>
        $"Кадров: {Frames.Count}; разрешение: {Width}×{Height}; алгоритм: {AlgorithmName}; эталонный кадр № {ReferenceFrameIndex + 1}; " +
        $"кандидатов на дубликаты: {NearDuplicateCount}; сдвиг у границы поиска: {UncertainAlignmentCount}. " +
        "Сдвиги оценены относительно эталона. Исходные кадры сохранены без изменений.";
}

/// <summary>
/// Неразрушающая подготовка EDF-стека: считает меру резкости, оценивает трансляционный сдвиг
/// относительно самого резкого кадра и отмечает почти дублирующие кадры-кандидаты.
/// </summary>
public static class EdfStackPreprocessor
{
    private const int DownsampleFactor = 4;
    private const int MaximumSearchRadius = 18;
    private const int GridColumns = 48;
    private const int GridRows = 36;
    private const double NearDuplicateSimilarity = 0.985;
    private const double NearDuplicateSharpnessDifference = 0.05;

    private sealed record ReducedFrame(int Width, int Height, byte[] Gray, ushort[] Edge, double Sharpness);

    public static EdfPreprocessingReport Analyze(IReadOnlyList<EdfCaptureFrame> frames,
        EdfAlignmentAlgorithm algorithm = EdfAlignmentAlgorithm.DirectReference)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count == 0)
            throw new InvalidOperationException("EDF-буфер пуст: сначала соберите кадры кнопкой EDF.");
        if (!Enum.IsDefined(algorithm)) throw new ArgumentOutOfRangeException(nameof(algorithm));

        EdfCaptureFrame first = frames[0];
        if (frames.Any(frame => frame.Width != first.Width || frame.Height != first.Height || frame.Format != first.Format))
            throw new InvalidOperationException("В стеке смешаны кадры с разными размерами или форматами пикселей.");

        ReducedFrame[] reduced = frames.Select(ToReducedFrame).ToArray();
        int referenceIndex = Enumerable.Range(0, reduced.Length)
            .OrderByDescending(index => reduced[index].Sharpness)
            .First();
        ReducedFrame reference = reduced[referenceIndex];
        int count = frames.Count;
        var shiftsX = new int[count];
        var shiftsY = new int[count];
        var correlations = Enumerable.Repeat(1.0, count).ToArray();
        var boundary = new bool[count];

        for (int index = 0; index < count; index++)
        {
            if (index == referenceIndex) continue;
            (shiftsX[index], shiftsY[index], correlations[index], boundary[index]) =
                EstimateTranslation(reference, reduced[index]);
        }

        if (algorithm is EdfAlignmentAlgorithm.NeighborFallback or EdfAlignmentAlgorithm.MonotonicNeighbor)
            ApplyNeighborFallback(reduced, referenceIndex, shiftsX, shiftsY, correlations, boundary);

        if (algorithm == EdfAlignmentAlgorithm.MonotonicNeighbor)
        {
            for (int index = 0; index < count; index++)
            {
                if (index == referenceIndex) continue;
                var refined = RefineTranslationFullResolution(
                    frames[referenceIndex], frames[index], shiftsX[index], shiftsY[index]);
                shiftsX[index] = refined.ShiftX;
                shiftsY[index] = refined.ShiftY;
                if (refined.Correlation > 0.10)
                    correlations[index] = Math.Min(correlations[index], refined.Correlation);
            }
            shiftsX = FitMonotonicTrajectory(shiftsX, correlations, referenceIndex);
            shiftsY = FitMonotonicTrajectory(shiftsY, correlations, referenceIndex);
        }

        var results = new EdfFramePreprocessingResult[count];
        for (int index = 0; index < count; index++)
        {
            bool isReference = index == referenceIndex;
            if (isReference) shiftsX[index] = shiftsY[index] = 0;
            double similarity = isReference
                ? 1.0
                : Similarity(reference, reduced[index], -shiftsX[index] / DownsampleFactor,
                    -shiftsY[index] / DownsampleFactor);
            double sharpnessDifference = Math.Abs(reduced[index].Sharpness - reference.Sharpness) /
                Math.Max(1.0, reference.Sharpness);
            bool nearDuplicate = !isReference && !boundary[index] && correlations[index] >= 0.90 &&
                similarity >= NearDuplicateSimilarity && sharpnessDifference <= NearDuplicateSharpnessDifference;

            results[index] = new EdfFramePreprocessingResult(index, frames[index].Sequence,
                frames[index].Timestamp, reduced[index].Sharpness, shiftsX[index], shiftsY[index],
                correlations[index], similarity, isReference, nearDuplicate, boundary[index]);
        }

        return new EdfPreprocessingReport(first.Width, first.Height, referenceIndex, algorithm, results);
    }

    private static void ApplyNeighborFallback(ReducedFrame[] frames, int referenceIndex,
        int[] shiftsX, int[] shiftsY, double[] correlations, bool[] boundary)
    {
        int count = frames.Length;
        var chainX = new int[count];
        var chainY = new int[count];
        var pairConfidence = new double[count];
        var pairAtBoundary = new bool[count];
        for (int index = 1; index < count; index++)
        {
            (int dx, int dy, double confidence, bool atBoundary) = EstimateTranslation(frames[index - 1], frames[index]);
            chainX[index] = chainX[index - 1] + dx;
            chainY[index] = chainY[index - 1] + dy;
            pairConfidence[index] = confidence;
            pairAtBoundary[index] = atBoundary;
        }

        int anchorX = chainX[referenceIndex];
        int anchorY = chainY[referenceIndex];
        for (int index = 0; index < count; index++)
        {
            if (index == referenceIndex || correlations[index] >= 0.70) continue;
            int start = Math.Min(index, referenceIndex) + 1;
            int end = Math.Max(index, referenceIndex);
            double pathConfidence = 1.0;
            bool pathAtBoundary = false;
            for (int edge = start; edge <= end; edge++)
            {
                pathConfidence = Math.Min(pathConfidence, pairConfidence[edge]);
                pathAtBoundary |= pairAtBoundary[edge];
            }
            if (!pathAtBoundary && pathConfidence >= Math.Max(0.35, correlations[index] + 0.05))
            {
                shiftsX[index] = chainX[index] - anchorX;
                shiftsY[index] = chainY[index] - anchorY;
                correlations[index] = pathConfidence;
                boundary[index] = false;
            }
        }
    }

    private static (int ShiftX, int ShiftY, double Correlation) RefineTranslationFullResolution(
        EdfCaptureFrame reference, EdfCaptureFrame moving, int coarseShiftX, int coarseShiftY)
    {
        const int radius = 3;
        int marginX = Math.Abs(coarseShiftX) + radius + 2;
        int marginY = Math.Abs(coarseShiftY) + radius + 2;
        int minX = marginX, maxX = reference.Width - marginX;
        int minY = marginY, maxY = reference.Height - marginY;
        if (maxX <= minX || maxY <= minY) return (coarseShiftX, coarseShiftY, 0);
        int stepX = Math.Max(8, (maxX - minX) / 48);
        int stepY = Math.Max(8, (maxY - minY) / 36);
        var points = new List<(int X, int Y)>(48 * 36);
        for (int y = minY; y < maxY; y += stepY)
        for (int x = minX; x < maxX; x += stepX)
            points.Add((x, y));
        if (points.Count < 64) return (coarseShiftX, coarseShiftY, 0);

        int bpp = reference.Format.BytesPerPixel();
        double best = double.NegativeInfinity;
        int bestX = coarseShiftX, bestY = coarseShiftY;
        foreach (int ry in Enumerable.Range(-radius, radius * 2 + 1))
        foreach (int rx in Enumerable.Range(-radius, radius * 2 + 1))
        {
            double sumA = 0, sumB = 0, sumAA = 0, sumBB = 0, sumAB = 0;
            foreach ((int x, int y) in points)
            {
                int sx = x - coarseShiftX - rx;
                int sy = y - coarseShiftY - ry;
                double a = GradientMagnitude(reference, bpp, x, y);
                double b = GradientMagnitude(moving, bpp, sx, sy);
                sumA += a; sumB += b; sumAA += a * a; sumBB += b * b; sumAB += a * b;
            }
            double n = points.Count;
            double denominator = Math.Sqrt(Math.Max(0, sumAA - sumA * sumA / n) *
                Math.Max(0, sumBB - sumB * sumB / n));
            double score = denominator <= 1e-9 ? 0 : (sumAB - sumA * sumB / n) / denominator;
            if (score > best + 1e-10 || (Math.Abs(score - best) <= 1e-10 &&
                Math.Abs(rx) + Math.Abs(ry) < Math.Abs(bestX - coarseShiftX) + Math.Abs(bestY - coarseShiftY)))
            {
                best = score; bestX = coarseShiftX + rx; bestY = coarseShiftY + ry;
            }
        }
        return best < 0.10 ? (coarseShiftX, coarseShiftY, Math.Max(0, best))
            : (bestX, bestY, Math.Clamp(best, -1, 1));
    }

    private static int GradientMagnitude(EdfCaptureFrame frame, int bytesPerPixel, int x, int y)
    {
        int gx = Luma(frame, bytesPerPixel, x + 1, y) - Luma(frame, bytesPerPixel, x - 1, y);
        int gy = Luma(frame, bytesPerPixel, x, y + 1) - Luma(frame, bytesPerPixel, x, y - 1);
        return Math.Abs(gx) + Math.Abs(gy);
    }

    private static int Luma(EdfCaptureFrame frame, int bytesPerPixel, int x, int y)
    {
        int offset = y * frame.Stride + x * bytesPerPixel;
        return frame.Format switch
        {
            PixelFormat.Gray8 => frame.Pixels[offset],
            PixelFormat.Bgr24 or PixelFormat.Bgr32 =>
                (frame.Pixels[offset + 2] * 77 + frame.Pixels[offset + 1] * 150 + frame.Pixels[offset] * 29) >> 8,
            _ => 0,
        };
    }

    private static int[] FitMonotonicTrajectory(int[] measurements, double[] confidence, int referenceIndex)
    {
        int count = measurements.Length;
        if (count <= 2) return measurements.ToArray();
        double meanIndex = (count - 1) / 2.0;
        double trend = 0;
        for (int i = 0; i < count; i++) trend += (i - meanIndex) * measurements[i] * Math.Max(0.05, confidence[i]);
        double direction = trend < 0 ? -1.0 : 1.0;

        var starts = new List<int>(count);
        var ends = new List<int>(count);
        var weights = new List<double>(count);
        var means = new List<double>(count);
        for (int i = 0; i < count; i++)
        {
            double weight = Math.Max(0.05, confidence[i]);
            starts.Add(i); ends.Add(i); weights.Add(weight); means.Add(direction * measurements[i]);
            while (means.Count >= 2 && means[^2] > means[^1])
            {
                int last = means.Count - 1;
                double mergedWeight = weights[last - 1] + weights[last];
                double mergedMean = (means[last - 1] * weights[last - 1] + means[last] * weights[last]) / mergedWeight;
                ends[last - 1] = ends[last];
                weights[last - 1] = mergedWeight;
                means[last - 1] = mergedMean;
                starts.RemoveAt(last); ends.RemoveAt(last); weights.RemoveAt(last); means.RemoveAt(last);
            }
        }

        var fitted = new double[count];
        for (int block = 0; block < means.Count; block++)
            for (int i = starts[block]; i <= ends[block]; i++) fitted[i] = direction * means[block];
        double anchor = fitted[referenceIndex];
        var result = new int[count];
        for (int i = 0; i < count; i++)
            result[i] = (int)Math.Round(fitted[i] - anchor, MidpointRounding.AwayFromZero);
        result[referenceIndex] = 0;
        return result;
    }

    private static ReducedFrame ToReducedFrame(EdfCaptureFrame frame)
    {
        int bytesPerPixel = frame.Format.BytesPerPixel();
        if (frame.Stride < frame.Width * bytesPerPixel ||
            frame.Pixels.Length < checked(frame.Stride * frame.Height))
            throw new InvalidOperationException($"Повреждён буфер кадра #{frame.Sequence}.");

        int width = frame.Width / DownsampleFactor;
        int height = frame.Height / DownsampleFactor;
        if (width < 16 || height < 16)
            throw new InvalidOperationException("Кадры слишком малы для анализа EDF.");

        var gray = new byte[checked(width * height)];
        byte[] source = frame.Pixels;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int sum = 0;
            int count = 0;
            int sourceX = x * DownsampleFactor;
            int sourceY = y * DownsampleFactor;
            for (int dy = 0; dy < DownsampleFactor; dy++)
            for (int dx = 0; dx < DownsampleFactor; dx++)
            {
                int offset = (sourceY + dy) * frame.Stride + (sourceX + dx) * bytesPerPixel;
                int value = frame.Format switch
                {
                    PixelFormat.Gray8 => source[offset],
                    PixelFormat.Bgr24 or PixelFormat.Bgr32 =>
                        (source[offset + 2] * 77 + source[offset + 1] * 150 + source[offset] * 29) >> 8,
                    _ => throw new InvalidOperationException($"Формат пикселей {frame.Format} не поддерживается EDF-анализом."),
                };
                sum += value;
                count++;
            }
            gray[y * width + x] = (byte)(sum / count);
        }

        var edge = new ushort[gray.Length];
        long sharpnessSum = 0;
        int measured = 0;
        for (int y = 1; y < height - 1; y++)
        for (int x = 1; x < width - 1; x++)
        {
            int index = y * width + x;
            int center = gray[index];
            int gx = gray[index + 1] - gray[index - 1];
            int gy = gray[index + width] - gray[index - width];
            edge[index] = (ushort)(Math.Abs(gx) + Math.Abs(gy));
            int laplacian = Math.Abs(4 * center - gray[index - 1] - gray[index + 1] -
                gray[index - width] - gray[index + width]);
            sharpnessSum += laplacian;
            measured++;
        }

        return new ReducedFrame(width, height, gray, edge,
            measured == 0 ? 0 : sharpnessSum / (double)measured);
    }

    private static (int ShiftX, int ShiftY, double Correlation, bool SearchLimitReached) EstimateTranslation(
        ReducedFrame reference, ReducedFrame moving)
    {
        int radius = Math.Min(MaximumSearchRadius, (Math.Min(reference.Width, reference.Height) - 8) / 4);
        if (radius < 1) return (0, 0, 0, false);

        int minX = radius + 2;
        int maxX = reference.Width - radius - 2;
        int minY = radius + 2;
        int maxY = reference.Height - radius - 2;
        int stepX = Math.Max(1, (maxX - minX) / GridColumns);
        int stepY = Math.Max(1, (maxY - minY) / GridRows);
        var sampleIndices = new List<int>(GridColumns * GridRows);
        for (int y = minY; y < maxY; y += stepY)
        for (int x = minX; x < maxX; x += stepX)
            sampleIndices.Add(y * reference.Width + x);
        if (sampleIndices.Count < 32) return (0, 0, 0, false);

        int bestDx = 0, bestDy = 0;
        int bestDistance = int.MaxValue;
        double bestCorrelation = double.NegativeInfinity;
        foreach (int dy in Enumerable.Range(-radius, radius * 2 + 1))
        foreach (int dx in Enumerable.Range(-radius, radius * 2 + 1))
        {
            double sumA = 0, sumB = 0, sumAA = 0, sumBB = 0, sumAB = 0;
            foreach (int index in sampleIndices)
            {
                int x = index % reference.Width;
                int y = index / reference.Width;
                double a = reference.Edge[index];
                double b = moving.Edge[(y + dy) * moving.Width + x + dx];
                sumA += a;
                sumB += b;
                sumAA += a * a;
                sumBB += b * b;
                sumAB += a * b;
            }

            double count = sampleIndices.Count;
            double varianceA = sumAA - sumA * sumA / count;
            double varianceB = sumBB - sumB * sumB / count;
            double denominator = Math.Sqrt(Math.Max(0, varianceA) * Math.Max(0, varianceB));
            double score = denominator <= 1e-9 ? 0 : (sumAB - sumA * sumB / count) / denominator;
            int distance = dx * dx + dy * dy;
            if (score > bestCorrelation + 1e-10 ||
                (Math.Abs(score - bestCorrelation) <= 1e-10 && distance < bestDistance))
            {
                bestCorrelation = score;
                bestDistance = distance;
                bestDx = dx;
                bestDy = dy;
            }
        }

        if (!double.IsFinite(bestCorrelation) || bestCorrelation < 0.10)
            return (0, 0, Math.Max(0, double.IsFinite(bestCorrelation) ? bestCorrelation : 0), false);

        // The found offset describes where the moving frame's content appears;
        // return the inverse correction to apply to that frame.
        return (-bestDx * DownsampleFactor, -bestDy * DownsampleFactor,
            Math.Clamp(bestCorrelation, -1, 1), Math.Abs(bestDx) == radius || Math.Abs(bestDy) == radius);
    }

    private static double Similarity(ReducedFrame reference, ReducedFrame moving,
        int sourceOffsetX, int sourceOffsetY)
    {
        int margin = Math.Max(Math.Abs(sourceOffsetX), Math.Abs(sourceOffsetY)) + 2;
        int minX = Math.Max(1, margin);
        int maxX = Math.Min(reference.Width - 1, reference.Width - margin);
        int minY = Math.Max(1, margin);
        int maxY = Math.Min(reference.Height - 1, reference.Height - margin);
        if (maxX <= minX || maxY <= minY) return 0;

        long difference = 0;
        long count = 0;
        int step = Math.Max(1, Math.Min(reference.Width, reference.Height) / 160);
        for (int y = minY; y < maxY; y += step)
        for (int x = minX; x < maxX; x += step)
        {
            int movingX = x + sourceOffsetX;
            int movingY = y + sourceOffsetY;
            if ((uint)movingX >= (uint)moving.Width || (uint)movingY >= (uint)moving.Height) continue;
            difference += Math.Abs(reference.Gray[y * reference.Width + x] -
                moving.Gray[movingY * moving.Width + movingX]);
            count++;
        }
        return count == 0 ? 0 : 1.0 - difference / (255.0 * count);
    }
}

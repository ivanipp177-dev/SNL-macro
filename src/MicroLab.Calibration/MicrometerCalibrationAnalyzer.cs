using MicroLab.Core;

namespace MicroLab.Calibration;

/// <summary>Измерение, полученное по шкале с минимальным шагом 10 мкм.</summary>
public sealed record MicrometerCalibrationResult(
    int DetectedMarks,
    int MinimumIntervals,
    double DistanceBetweenExtremeMarksPixels,
    double MicrometersPerPixel,
    double ScaleAngleDegrees,
    double MarkPitchPixels,
    IReadOnlyList<CalibrationMark> Marks);

/// <summary>
/// Находит длинные параллельные риски микрометра, оценивает их наклон и измеряет
/// расстояние между крайними обнаруженными рисками в проекции на ось шкалы.
/// </summary>
public static class MicrometerCalibrationAnalyzer
{
    private sealed record Mark(double X, double Y, double Angle, double Length, double Thickness, double Aspect, int PixelCount);

    public static MicrometerCalibrationResult Analyze(byte[] grayscalePixels, int width, int height,
        double micrometersPerDivision = 10)
    {
        ArgumentNullException.ThrowIfNull(grayscalePixels);
        if (!double.IsFinite(micrometersPerDivision) || micrometersPerDivision <= 0)
            throw new ArgumentOutOfRangeException(nameof(micrometersPerDivision));
        if (width < 64 || height < 64)
            throw new InvalidOperationException("Изображение слишком мало для надёжного распознавания шкалы.");
        if (grayscalePixels.Length != checked(width * height))
            throw new ArgumentException("Ожидается упакованный массив Gray8: ровно один байт на пиксель.", nameof(grayscalePixels));

        // Search on progressively blurred proxies only. Twelve cumulative levels extend the
        // search for high-resolution or deliberately defocused images where fine surface
        // texture persists longer; stop at the first credible tick family. Never use the
        // unblurred frame as fallback.
        // The image dimensions stay unchanged for pixel measurements.
        // Both supported ruler types use dark marks on a light field. Clip the bright
        // background and low-contrast polishing texture to white before blur/segmentation,
        // retaining only sufficiently dark ink-like structure.
        byte[] pixels = ClipBrightPixelsToWhite(grayscalePixels);
        List<Mark> marks = [];
        List<Mark> aligned = [];
        double theta = 0;
        double orientationCoherence = 0;
        bool foundScaleOrientation = false;
        for (int blurPass = 0; blurPass < 12; blurPass++)
        {
            int blurRadiusScale = Math.Max(1, Math.Min(width, height) / 256 + blurPass / 3);
            pixels = BlurGrayForScaleSearch(pixels, width, height, blurRadiusScale);
            marks = FindElongatedComponents(pixels, width, height, FindOtsuThreshold(pixels));
            if (marks.Count < 6) continue;
            theta = FindDominantOrientation(marks, height, out orientationCoherence);
            if (orientationCoherence < 0.72) continue;
            aligned = marks.Where(mark => AngleDifference(mark.Angle, theta) <= DegreesToRadians(12)).ToList();
            if (aligned.Count >= 6)
            {
                foundScaleOrientation = true;
                break;
            }
        }
        if (!foundScaleOrientation)
            throw new InvalidOperationException("Не удалось найти достаточно параллельных рисок линейки даже после нескольких уровней размытия. Увеличьте масштаб шкалы и проверьте, что её поперечные деления различимы.");

        // Штрихи могут иметь разную длину: сравнение только центров отбрасывает длинные
        // основные риски, потому что их центры смещены относительно коротких. Ищем общую
        // поперечную область, покрываемую самими отрезками штрихов.
        double markAxisX = Math.Cos(theta);
        double markAxisY = Math.Sin(theta);
        var tickSegments = aligned.Select(mark =>
        {
            double center = mark.X * markAxisX + mark.Y * markAxisY;
            double halfLength = Math.Max(1, mark.Length * 0.48);
            return (Mark: mark, Start: center - halfLength, End: center + halfLength, Center: center);
        }).ToArray();
        double[] probes = tickSegments.SelectMany(segment => new[] { segment.Start, segment.End, segment.Center })
            .Distinct().ToArray();
        double sharedAxisPosition = probes
            .Select(probe => (Position: probe, Count: tickSegments.Count(segment =>
                segment.Start <= probe && segment.End >= probe)))
            .OrderByDescending(item => item.Count)
            .ThenBy(item => Math.Abs(item.Position - Median(tickSegments.Select(s => s.Center).ToArray())))
            .First().Position;
        aligned = tickSegments
            .Where(segment => segment.Start <= sharedAxisPosition && segment.End >= sharedAxisPosition)
            .Select(segment => segment.Mark)
            .ToList();
        if (aligned.Count < 6)
            throw new InvalidOperationException("Не удалось выделить отдельную линейную шкалу на изображении.");
        double centerMedian = sharedAxisPosition;

        // Crosswise grinding scratches are often elongated enough to pass the shape test,
        // but remain much thinner than ruler ticks. Scale the minimum width with resolution
        // so the same optical feature is treated consistently across camera modes.
        double minimumTickThickness = Math.Max(1.5, Math.Min(width, height) / 256.0);
        aligned = aligned.Where(mark => mark.Thickness >= minimumTickThickness).ToList();
        if (aligned.Count < 6)
            throw new InvalidOperationException("После отсева тонкой текстуры осталось меньше шести отметок. Увеличьте контраст или выберите более резкий кадр шкалы.");

        // Направление шкалы перпендикулярно штрихам. Проекция на эту ось
        // автоматически учитывает наклон шкалы относительно строк/столбцов кадра.
        double scaleAxisX = -Math.Sin(theta);
        double scaleAxisY = Math.Cos(theta);
        var coarsePositions = aligned
            .Select(mark => mark.X * scaleAxisX + mark.Y * scaleAxisY)
            .OrderBy(value => value)
            .ToList();
        coarsePositions = MergeNearPositions(coarsePositions, Math.Max(1.25, Math.Min(width, height) * 0.0015));
        if (coarsePositions.Count < 6)
            throw new InvalidOperationException("Найдено слишком мало отдельных делений шкалы.");

        double[] coarseGaps = coarsePositions.Zip(coarsePositions.Skip(1), (left, right) => right - left)
            .Where(gap => gap > 0).OrderBy(gap => gap).ToArray();
        double coarsePitch = Quantile(coarseGaps, 0.25);
        if (!double.IsFinite(coarsePitch) || coarsePitch <= 0)
            throw new InvalidOperationException("Не удалось предварительно оценить шаг шкалы.");

        // Blur is used only to find tick candidates/orientation. Refine each tick center
        // on the original grayscale image by averaging contrast along the tick and locating
        // its strongest cross-tick profile peak.
        var positions = aligned
            .Select(mark => RefineScaleAxisPosition(grayscalePixels, width, height, mark,
                scaleAxisX, scaleAxisY, coarsePitch))
            .OrderBy(value => value)
            .ToList();
        positions = MergeNearPositions(positions, Math.Max(1.25, Math.Min(width, height) * 0.0015));
        if (positions.Count < 6)
            throw new InvalidOperationException("Недостаточно отдельных делений после уточнения положения на исходном изображении.");

        // Estimate the physical tick pitch from the typical distance between detected marks.
        // Do NOT derive it by dividing gaps into arbitrary integer multiples: fine image
        // texture can otherwise become a fictitious sub-division (e.g. 31 intervals from 7 ticks).
        double[] rawGaps = positions.Zip(positions.Skip(1), (left, right) => right - left)
            .Where(gap => gap > 0).ToArray();
        double pitch = Median(rawGaps);
        if (!double.IsFinite(pitch) || pitch < 1.5)
            throw new InvalidOperationException("Деления слишком близки друг к другу для точного измерения в этом разрешении.");

        // A single extra detected mark splits one normal interval into two short gaps.
        // Remove that mark only when both halves together match the robust typical pitch.
        for (int i = 1; i < positions.Count - 1;)
        {
            double leftGap = positions[i] - positions[i - 1];
            double rightGap = positions[i + 1] - positions[i];
            double joinedGap = leftGap + rightGap;
            if (leftGap < pitch * 0.72 && rightGap < pitch * 0.72 &&
                Math.Abs(joinedGap - pitch) <= pitch * 0.28)
                positions.RemoveAt(i);
            else
                i++;
        }

        double[] gaps = positions.Zip(positions.Skip(1), (left, right) => right - left)
            .Where(gap => gap > 0).ToArray();
        pitch = Median(gaps);
        double distance = positions[^1] - positions[0];
        int intervalCount = 0;
        foreach (double gap in gaps)
        {
            double ratio = gap / pitch;
            int multiple = (int)Math.Round(ratio, MidpointRounding.AwayFromZero);
            // The only inferred missing tick permitted is one double gap. Anything larger
            // is likely a false pitch from texture, not a defensible ruler measurement.
            if (multiple is < 1 or > 2 || Math.Abs(ratio - multiple) > 0.28)
                throw new InvalidOperationException("Деления шкалы распознаны неравномерно. Допускается одиночный двойной интервал из-за пропущенной отметки; проверьте резкость и посторонние линии.");
            intervalCount += multiple;
        }
        if (intervalCount < 5 || distance <= 0)
            throw new InvalidOperationException("Недостаточная длина видимой шкалы: нужны как минимум пять минимальных интервалов.");

        double angleDegrees = NormalizeAngle((theta * 180 / Math.PI) + 90);
        double micrometersPerPixel = micrometersPerDivision * intervalCount / distance;
        double crossAxis = Math.Cos(theta);
        double scaleAxisCross = Math.Sin(theta);
        var markCenters = positions.Select(position => new CalibrationMark(
            position * scaleAxisX + centerMedian * crossAxis,
            position * scaleAxisY + centerMedian * scaleAxisCross)).ToArray();
        return new MicrometerCalibrationResult(
            positions.Count,
            intervalCount,
            distance,
            micrometersPerPixel,
            angleDegrees,
            pitch,
            markCenters);
    }

    private static List<Mark> FindElongatedComponents(byte[] pixels, int width, int height, byte threshold)
    {
        int length = checked(width * height);
        var visited = new bool[length];
        var queue = new int[length];
        var marks = new List<Mark>();
        double minLength = Math.Min(width, height) * 0.05;

        for (int start = 0; start < length; start++)
        {
            if (visited[start] || pixels[start] > threshold) continue;
            int head = 0, tail = 0;
            queue[tail++] = start;
            visited[start] = true;
            long count = 0;
            double sumX = 0, sumY = 0, sumXX = 0, sumYY = 0, sumXY = 0;

            while (head < tail)
            {
                int index = queue[head++];
                int x = index % width;
                int y = index / width;
                count++;
                sumX += x;
                sumY += y;
                sumXX += (double)x * x;
                sumYY += (double)y * y;
                sumXY += (double)x * y;

                int y0 = Math.Max(0, y - 1), y1 = Math.Min(height - 1, y + 1);
                int x0 = Math.Max(0, x - 1), x1 = Math.Min(width - 1, x + 1);
                for (int ny = y0; ny <= y1; ny++)
                {
                    int row = ny * width;
                    for (int nx = x0; nx <= x1; nx++)
                    {
                        int neighbor = row + nx;
                        if (!visited[neighbor] && pixels[neighbor] <= threshold)
                        {
                            visited[neighbor] = true;
                            queue[tail++] = neighbor;
                        }
                    }
                }
            }

            if (count < 20) continue;
            double meanX = sumX / count, meanY = sumY / count;
            double xx = Math.Max(0, sumXX / count - meanX * meanX);
            double yy = Math.Max(0, sumYY / count - meanY * meanY);
            double xy = sumXY / count - meanX * meanY;
            double discriminant = Math.Sqrt(Math.Max(0, (xx - yy) * (xx - yy) + 4 * xy * xy));
            double major = Math.Max(0, (xx + yy + discriminant) / 2);
            double minor = Math.Max(0, (xx + yy - discriminant) / 2);
            double componentLength = Math.Sqrt(12 * major);
            double componentThickness = Math.Sqrt(12 * minor);
            double aspect = componentLength / Math.Max(1, componentThickness);
            if (componentLength < minLength || aspect < 3.5) continue;

            double angle = 0.5 * Math.Atan2(2 * xy, xx - yy);
            marks.Add(new Mark(meanX, meanY, angle, componentLength, componentThickness, aspect, (int)count));
        }
        return marks;
    }

    private static double FindDominantOrientation(IReadOnlyList<Mark> marks, int height, out double coherence)
    {
        // A global circular mean can fall between two real line families (for example,
        // horizontal surface grooves and vertical ruler ticks). First choose the modal
        // orientation bin, then average only its local inliers.
        const int binCount = 36; // 5 degrees per bin over the unoriented [0, 180°) range.
        var histogram = new double[binCount];
        double maxLength = Math.Min(height * 0.5, marks.Max(mark => mark.Length));
        foreach (Mark mark in marks)
        {
            double angle = mark.Angle % Math.PI;
            if (angle < 0) angle += Math.PI;
            int bin = Math.Clamp((int)(angle / Math.PI * binCount), 0, binCount - 1);
            histogram[bin] += 1;
        }

        int peakBin = 0;
        double peakScore = double.NegativeInfinity;
        for (int bin = 0; bin < binCount; bin++)
        {
            double score = 0;
            for (int delta = -2; delta <= 2; delta++)
                score += histogram[(bin + delta + binCount) % binCount];
            if (score > peakScore)
            {
                peakScore = score;
                peakBin = bin;
            }
        }

        double seedAngle = (peakBin + 0.5) * Math.PI / binCount;
        double sumCos = 0, sumSin = 0, totalWeight = 0;
        foreach (Mark mark in marks)
        {
            if (AngleDifference(mark.Angle, seedAngle) > DegreesToRadians(12)) continue;
            double length = Math.Min(mark.Length, maxLength);
            double weight = Math.Sqrt(Math.Max(1, length));
            sumCos += weight * Math.Cos(2 * mark.Angle);
            sumSin += weight * Math.Sin(2 * mark.Angle);
            totalWeight += weight;
        }
        coherence = totalWeight <= 0 ? 0 : Math.Sqrt(sumCos * sumCos + sumSin * sumSin) / totalWeight;
        return totalWeight <= 0 ? seedAngle : 0.5 * Math.Atan2(sumSin, sumCos);
    }

    private static List<double> MergeNearPositions(List<double> sorted, double tolerance)
    {
        if (sorted.Count == 0) return sorted;
        var merged = new List<double> { sorted[0] };
        int groupCount = 1;
        for (int i = 1; i < sorted.Count; i++)
        {
            if (sorted[i] - merged[^1] <= tolerance)
            {
                merged[^1] = (merged[^1] * groupCount + sorted[i]) / (groupCount + 1);
                groupCount++;
            }
            else
            {
                merged.Add(sorted[i]);
                groupCount = 1;
            }
        }
        return merged;
    }

    private static double RefineScaleAxisPosition(byte[] original, int width, int height, Mark mark,
        double scaleAxisX, double scaleAxisY, double coarsePitch)
    {
        const int scanCount = 7;
        double markAxisX = Math.Cos(mark.Angle);
        double markAxisY = Math.Sin(mark.Angle);
        double coarsePosition = mark.X * scaleAxisX + mark.Y * scaleAxisY;
        // Scale the refinement window with the detected stroke thickness. A fixed 16 px
        // cap is too narrow for broad engravings at 4K: if the blurred-mask centroid is
        // biased beyond that window, the original-image V-profile cannot recenter it.
        int radius = (int)Math.Clamp(Math.Round(Math.Max(coarsePitch * 0.15, mark.Thickness)),
            3, Math.Max(3, Math.Round(coarsePitch * 0.35)));
        int halfSegment = (int)Math.Clamp(Math.Round(mark.Length * 0.20), 4, 40);
        int bandHalfWidth = Math.Clamp(halfSegment / (scanCount * 2), 1, 3);
        var profile = new double[radius * 2 + 1];
        var scanCenters = new List<double>(scanCount);

        // Measure the same tick in several short bands along its axis. Edge chips or
        // reflections affect only some bands; taking the median rejects those outliers.
        for (int scan = 0; scan < scanCount; scan++)
        {
            double alongCenter = -halfSegment + (2.0 * halfSegment * (scan + 0.5) / scanCount);
            for (int offset = -radius; offset <= radius; offset++)
            {
                double darkness = 0;
                int samples = 0;
                for (int alongDelta = -bandHalfWidth; alongDelta <= bandHalfWidth; alongDelta++)
                {
                    double along = alongCenter + alongDelta;
                    double x = mark.X + scaleAxisX * offset + markAxisX * along;
                    double y = mark.Y + scaleAxisY * offset + markAxisY * along;
                    if (x < 0 || x > width - 1 || y < 0 || y > height - 1) continue;
                    darkness += 255 - SampleGrayBilinear(original, width, height, x, y);
                    samples++;
                }
                profile[offset + radius] = samples > 0 ? darkness / samples : 0;
            }

            int peak = 0;
            for (int i = 1; i < profile.Length; i++)
                if (profile[i] > profile[peak]) peak = i;
            double baseline = (profile[0] + profile[^1]) * 0.5;
            if (profile[peak] - baseline < 2.0) continue;

        // Center the whole engraved stroke between its half-contrast edges, rather
        // than using only the darkest core. This avoids shrinking the reference span
        // by roughly one stroke width when the extreme ticks have a V-shaped profile.
            double halfContrast = baseline + (profile[peak] - baseline) * 0.5;
            int left = peak;
            while (left > 0 && profile[left] > halfContrast) left--;
            int right = peak;
            while (right < profile.Length - 1 && profile[right] > halfContrast) right++;
            if (left == 0 || right == profile.Length - 1 || right <= left) continue;

            double leftCrossing = left + (halfContrast - profile[left]) /
                Math.Max(1e-6, profile[left + 1] - profile[left]);
            double rightCrossing = right - 1 + (halfContrast - profile[right - 1]) /
                Math.Min(-1e-6, profile[right] - profile[right - 1]);
            double centerOffset = (leftCrossing + rightCrossing) / 2 - radius;
            scanCenters.Add(coarsePosition + Math.Clamp(centerOffset, -radius, radius));
        }

        if (scanCenters.Count < 3) return coarsePosition;
        scanCenters.Sort();
        return Median(scanCenters);
    }

    private static double SampleGrayBilinear(byte[] pixels, int width, int height, double x, double y)
    {
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        int x1 = Math.Min(x0 + 1, width - 1), y1 = Math.Min(y0 + 1, height - 1);
        double wx = x - x0, wy = y - y0;
        double top = pixels[y0 * width + x0] * (1 - wx) + pixels[y0 * width + x1] * wx;
        double bottom = pixels[y1 * width + x0] * (1 - wx) + pixels[y1 * width + x1] * wx;
        return top * (1 - wy) + bottom * wy;
    }

    private static byte[] ClipBrightPixelsToWhite(byte[] source)
    {
        var histogram = new long[256];
        foreach (byte value in source) histogram[value]++;
        long target = (long)Math.Ceiling(source.LongLength * 0.85);
        long cumulative = 0;
        int backgroundLevel = 255;
        for (int value = 0; value < histogram.Length; value++)
        {
            cumulative += histogram[value];
            if (cumulative < target) continue;
            backgroundLevel = value;
            break;
        }

        // Use a fraction of the bright-field level rather than an absolute byte value;
        // this remains useful when exposure changes while preserving the dark scale marks.
        byte cutoff = (byte)Math.Clamp(Math.Round(backgroundLevel * 0.70), 80, 200);
        var clipped = new byte[source.Length];
        for (int i = 0; i < source.Length; i++)
            clipped[i] = source[i] > cutoff ? (byte)255 : source[i];
        return clipped;
    }

    private static byte[] BlurGrayForScaleSearch(byte[] source, int width, int height, int radiusScale)
    {
        // Dilated 5-tap binomial kernel [1,4,6,4,1]/16, applied separably. The sample
        // spacing grows with source resolution so equivalent optical texture receives
        // comparable blur when the camera outputs more pixels for the same field of view.
        ReadOnlySpan<int> kernel = [1, 4, 6, 4, 1];
        var horizontal = new byte[source.Length];
        var blurred = new byte[source.Length];
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int sum = 0;
                for (int k = -2; k <= 2; k++)
                    sum += kernel[k + 2] * source[row + Math.Clamp(x + k * radiusScale, 0, width - 1)];
                horizontal[row + x] = (byte)((sum + 8) / 16);
            }
        }
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int sum = 0;
            for (int k = -2; k <= 2; k++)
                sum += kernel[k + 2] * horizontal[Math.Clamp(y + k * radiusScale, 0, height - 1) * width + x];
            blurred[y * width + x] = (byte)((sum + 8) / 16);
        }
        return blurred;
    }

    private static byte FindOtsuThreshold(byte[] pixels)
    {
        var histogram = new long[256];
        foreach (byte value in pixels) histogram[value]++;
        long total = pixels.LongLength;
        double totalSum = 0;
        for (int i = 0; i < histogram.Length; i++) totalSum += i * (double)histogram[i];
        long backgroundCount = 0;
        double backgroundSum = 0, maxVariance = -1;
        int best = 160;
        for (int i = 0; i < histogram.Length; i++)
        {
            backgroundCount += histogram[i];
            if (backgroundCount == 0) continue;
            long foregroundCount = total - backgroundCount;
            if (foregroundCount == 0) break;
            backgroundSum += i * (double)histogram[i];
            double backgroundMean = backgroundSum / backgroundCount;
            double foregroundMean = (totalSum - backgroundSum) / foregroundCount;
            double difference = backgroundMean - foregroundMean;
            double variance = (double)backgroundCount * foregroundCount * difference * difference;
            if (variance > maxVariance)
            {
                maxVariance = variance;
                best = i;
            }
        }
        return (byte)Math.Clamp(best, 32, 245);
    }

    private static double Quantile(double[] sorted, double fraction) =>
        sorted[Math.Clamp((int)Math.Floor((sorted.Length - 1) * fraction), 0, sorted.Length - 1)];

    private static double Median(double[] values)
    {
        if (values.Length == 0) return 0;
        var sorted = (double[])values.Clone();
        Array.Sort(sorted);
        return MedianSorted(sorted);
    }

    private static double Median(IReadOnlyList<double> sorted)
    {
        if (sorted.Count == 0) return 0;
        int middle = sorted.Count / 2;
        return sorted.Count % 2 == 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
    }

    private static double MedianSorted(double[] sorted)
    {
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 0 ? (sorted[middle - 1] + sorted[middle]) / 2 : sorted[middle];
    }

    private static double AngleDifference(double left, double right)
    {
        double difference = Math.Abs(left - right) % Math.PI;
        return Math.Min(difference, Math.PI - difference);
    }

    private static double DegreesToRadians(double degrees) => degrees * Math.PI / 180;

    private static double NormalizeAngle(double degrees)
    {
        while (degrees > 90) degrees -= 180;
        while (degrees < -90) degrees += 180;
        return degrees;
    }
}

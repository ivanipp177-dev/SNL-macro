using System.Runtime.InteropServices;
using OpenCvSharp;

namespace ShineStacker.Sharp;

/// <summary>
/// Laplacian pyramid with Shine Stacker parameters: Burt kernel 0.4, min_size 32,
/// halo_min_level 1, halo_smoothing 8. The finest level is chosen by energy,
/// coarser levels by the support map. Pixels are not blended or enhanced.
/// </summary>
internal static class PyramidFuser
{
    private const float GeneratingKernel = 0.4f;
    private const int MinimumSize = 32;
    private const int HaloMinimumLevel = 1;
    private const double HaloSmoothing = 8.0;

    public static Mat Fuse(IReadOnlyList<Mat> frames, Action<int, int> report, CancellationToken cancellationToken)
    {
        if (frames.Count == 0)
            throw new InvalidOperationException("There are no frames for pyramid fusion.");

        using Mat kernel = CreateKernel();
        int requestedLevels = (int)Math.Log2(Math.Min(frames[0].Rows, frames[0].Cols) / (double)MinimumSize);
        if (requestedLevels < 1)
            requestedLevels = 1;

        List<Mat>? fused = null;
        List<Mat>? best = null;
        try
        {
            for (int index = 0; index < frames.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                List<Mat> laplacian = BuildLaplacianFinestFirst(frames[index], kernel, requestedLevels);
                try
                {
                    if (fused is null)
                    {
                        fused = laplacian.Select(static level => level.Clone()).ToList();
                        best = CreateScores(laplacian, kernel);
                    }
                    else
                    {
                        Update(fused, best!, laplacian, kernel);
                    }
                }
                finally
                {
                    DisposeAll(laplacian);
                }

                report(index + 1, frames.Count);
            }

            using Mat collapsed = Collapse(fused!, kernel);
            return ToBgr24(collapsed);
        }
        finally
        {
            if (fused is not null)
                DisposeAll(fused);
            if (best is not null)
                DisposeAll(best);
        }
    }

    private static List<Mat> BuildLaplacianFinestFirst(Mat bgr8, Mat kernel, int requestedLevels)
    {
        var gaussian = new List<Mat>();
        using (var first = new Mat())
        {
            bgr8.ConvertTo(first, MatType.CV_32FC3);
            gaussian.Add(first.Clone());
        }

        for (int level = 0; level < requestedLevels; level++)
        {
            Mat reduced = Reduce(gaussian[^1], kernel);
            if (Math.Min(reduced.Rows, reduced.Cols) < 4)
            {
                reduced.Dispose();
                break;
            }

            gaussian.Add(reduced);
        }

        var coarseFirst = new List<Mat> { gaussian[^1].Clone() };
        for (int level = gaussian.Count - 1; level >= 1; level--)
        {
            using Mat expanded = Expand(gaussian[level], kernel);
            coarseFirst.Add(SubtractCropped(gaussian[level - 1], expanded));
        }

        DisposeAll(gaussian);
        coarseFirst.Reverse();
        return coarseFirst;
    }

    private static List<Mat> CreateScores(List<Mat> laplacian, Mat kernel)
    {
        var scores = new List<Mat>(laplacian.Count);
        using Mat support = FocusSupport(laplacian, kernel);
        for (int level = 0; level < laplacian.Count; level++)
        {
            using Mat score = Score(laplacian, kernel, support, level);
            scores.Add(score.Clone());
        }

        return scores;
    }

    private static void Update(List<Mat> fused, List<Mat> best, List<Mat> laplacian, Mat kernel)
    {
        int levels = Math.Min(fused.Count, laplacian.Count);
        using Mat support = FocusSupport(laplacian, kernel);
        for (int level = 0; level < levels; level++)
        {
            using Mat score = Score(laplacian, kernel, support, level);
            CopyWhereBetter(fused[level], best[level], laplacian[level], score);
        }
    }

    private static Mat Score(List<Mat> laplacian, Mat kernel, Mat finestSupport, int level)
    {
        if (!HaloGuided(level, laplacian.Count))
            return Energy(laplacian[level], kernel);

        Mat support = finestSupport;
        Mat? owned = null;
        for (int index = 1; index <= level; index++)
        {
            using Mat reduced = Reduce(support, kernel);
            Mat cropped = CropTo(reduced, laplacian[index].Rows, laplacian[index].Cols);
            owned?.Dispose();
            owned = cropped;
            support = cropped;
        }

        if (level > 0 && HaloSmoothing > 0)
        {
            var smoothed = new Mat();
            Cv2.GaussianBlur(support, smoothed, new Size(0, 0), HaloSmoothing, 0, BorderTypes.Reflect101);
            owned?.Dispose();
            return smoothed;
        }

        Mat result = support.Clone();
        owned?.Dispose();
        return result;
    }

    private static Mat FocusSupport(List<Mat> laplacian, Mat kernel)
    {
        using Mat energy = Energy(laplacian[0], kernel);
        using var nonNegative = new Mat();
        Cv2.Max(energy, 0, nonNegative);
        var support = new Mat();
        Cv2.Sqrt(nonNegative, support);
        return support;
    }

    private static Mat Energy(Mat band, Mat kernel)
    {
        using var gray = new Mat();
        Cv2.CvtColor(band, gray, ColorConversionCodes.BGR2GRAY);
        using var squared = new Mat();
        Cv2.Multiply(gray, gray, squared);
        return Convolve(squared, kernel);
    }

    private static bool HaloGuided(int level, int levelCount) =>
        HaloMinimumLevel <= level && level < levelCount;

    private static Mat Collapse(List<Mat> finestFirst, Mat kernel)
    {
        Mat current = finestFirst[^1].Clone();
        for (int level = finestFirst.Count - 2; level >= 0; level--)
        {
            using Mat expanded = Expand(current, kernel);
            using Mat cropped = CropTo(expanded, finestFirst[level].Rows, finestFirst[level].Cols);
            var next = new Mat();
            Cv2.Add(cropped, finestFirst[level], next, null, -1);
            current.Dispose();
            current = next;
        }

        return current;
    }

    private static Mat ToBgr24(Mat collapsed)
    {
        using Mat absolute = Cv2.Abs(collapsed);
        int width = absolute.Cols;
        int height = absolute.Rows;
        var pixels = new byte[checked(width * height * 3)];
        WriteRounded(absolute, pixels, width, height);
        var owned = new Mat(height, width, MatType.CV_8UC3);
        // SetArray<byte> accepts only CV_8UC1 and rejects CV_8UC3.
        CopyPacked(owned, pixels, width * 3);
        return owned;
    }

    private static unsafe void WriteRounded(Mat source, byte[] destination, int width, int height)
    {
        byte* sourceBase = (byte*)source.Data;
        int sourceStep = (int)source.Step();
        int offset = 0;
        for (int y = 0; y < height; y++)
        {
            float* row = (float*)(sourceBase + y * sourceStep);
            for (int x = 0; x < width * 3; x++)
            {
            float value = Math.Abs(row[x]);
            if (value > 255)
                    value = 255;
                destination[offset++] = (byte)Math.Round(value, MidpointRounding.AwayFromZero);
            }
        }
    }

    private static void CopyPacked(Mat destination, byte[] pixels, int rowBytes)
    {
        int rows = destination.Rows;
        int step = (int)destination.Step();
        for (int y = 0; y < rows; y++)
            Marshal.Copy(pixels, y * rowBytes, destination.Data + y * step, rowBytes);
    }

    private static Mat CreateKernel()
    {
        float edge = 0.25f - GeneratingKernel / 2f;
        var kernel = new Mat(1, 5, MatType.CV_32FC1);
        kernel.SetArray(new[] { edge, 0.25f, GeneratingKernel, 0.25f, edge });
        return kernel;
    }

    private static Mat Convolve(Mat source, Mat kernel)
    {
        var filtered = new Mat();
        Cv2.SepFilter2D(source, filtered, source.Type(), kernel, kernel, null, 0, BorderTypes.Reflect101);
        return filtered;
    }

    private static Mat Reduce(Mat layer, Mat kernel)
    {
        using Mat filtered = Convolve(layer, kernel);
        return TakeEven(filtered);
    }

    private static Mat Expand(Mat layer, Mat kernel)
    {
        using Mat upsampled = ScatterEven(layer);
        using Mat filtered = Convolve(upsampled, kernel);
        var scaled = new Mat();
        filtered.ConvertTo(scaled, filtered.Type(), 4.0);
        return scaled;
    }

    private static Mat SubtractCropped(Mat original, Mat expanded)
    {
        using Mat cropped = CropTo(expanded, original.Rows, original.Cols);
        var difference = new Mat();
        Cv2.Subtract(original, cropped, difference, null, -1);
        return difference;
    }

    private static unsafe Mat TakeEven(Mat source)
    {
        // Match NumPy [::2]: an odd side keeps the last even index.
        // Integer division drops it, and the expanded level becomes smaller than the original.
        int rows = (source.Rows + 1) / 2;
        int cols = (source.Cols + 1) / 2;
        var destination = new Mat(rows, cols, source.Type());
        int pixelBytes = source.ElemSize();
        byte* sourceBase = (byte*)source.Data;
        byte* destinationBase = (byte*)destination.Data;
        int sourceStep = (int)source.Step();
        int destinationStep = (int)destination.Step();
        for (int y = 0; y < rows; y++)
        {
            byte* sourceRow = sourceBase + (y * 2) * sourceStep;
            byte* destinationRow = destinationBase + y * destinationStep;
            for (int x = 0; x < cols; x++)
                Buffer.MemoryCopy(sourceRow + (x * 2) * pixelBytes, destinationRow + x * pixelBytes, pixelBytes, pixelBytes);
        }

        return destination;
    }

    private static unsafe Mat ScatterEven(Mat source)
    {
        int rows = source.Rows;
        int cols = source.Cols;
        var destination = new Mat(rows * 2, cols * 2, source.Type());
        destination.SetTo(Scalar.All(0));
        int pixelBytes = source.ElemSize();
        byte* sourceBase = (byte*)source.Data;
        byte* destinationBase = (byte*)destination.Data;
        int sourceStep = (int)source.Step();
        int destinationStep = (int)destination.Step();
        for (int y = 0; y < rows; y++)
        {
            byte* sourceRow = sourceBase + y * sourceStep;
            byte* destinationRow = destinationBase + (y * 2) * destinationStep;
            for (int x = 0; x < cols; x++)
                Buffer.MemoryCopy(sourceRow + x * pixelBytes, destinationRow + (x * 2) * pixelBytes, pixelBytes, pixelBytes);
        }

        return destination;
    }

    private static unsafe void CopyWhereBetter(Mat fused, Mat best, Mat candidate, Mat score)
    {
        int rows = Math.Min(Math.Min(fused.Rows, candidate.Rows), Math.Min(best.Rows, score.Rows));
        int cols = Math.Min(Math.Min(fused.Cols, candidate.Cols), Math.Min(best.Cols, score.Cols));
        int channels = fused.Channels();
        byte* fusedBase = (byte*)fused.Data;
        byte* bestBase = (byte*)best.Data;
        byte* candidateBase = (byte*)candidate.Data;
        byte* scoreBase = (byte*)score.Data;
        int fusedStep = (int)fused.Step() / sizeof(float);
        int bestStep = (int)best.Step() / sizeof(float);
        int candidateStep = (int)candidate.Step() / sizeof(float);
        int scoreStep = (int)score.Step() / sizeof(float);
        float* fusedData = (float*)fusedBase;
        float* bestData = (float*)bestBase;
        float* candidateData = (float*)candidateBase;
        float* scoreData = (float*)scoreBase;
        for (int y = 0; y < rows; y++)
        {
            float* fusedRow = fusedData + y * fusedStep;
            float* bestRow = bestData + y * bestStep;
            float* candidateRow = candidateData + y * candidateStep;
            float* scoreRow = scoreData + y * scoreStep;
            for (int x = 0; x < cols; x++)
            {
                if (!(scoreRow[x] > bestRow[x]))
                    continue;
                bestRow[x] = scoreRow[x];
                int start = x * channels;
                for (int channel = 0; channel < channels; channel++)
                    fusedRow[start + channel] = candidateRow[start + channel];
            }
        }
    }

    private static Mat CropTo(Mat source, int rows, int cols)
    {
        if (source.Rows == rows && source.Cols == cols)
            return source.Clone();
        if (source.Rows < rows || source.Cols < cols)
            throw new InvalidOperationException(
                $"Pyramid level {source.Rows}×{source.Cols} is smaller than the expected {rows}×{cols}.");
        using Mat view = source.SubMat(0, rows, 0, cols);
        return view.Clone();
    }

    private static void DisposeAll(IEnumerable<Mat> mats)
    {
        foreach (Mat mat in mats)
            mat.Dispose();
    }
}

using OpenCvSharp;
using OpenCvSharp.Features2D;

namespace ShineStacker.Sharp;

/// <summary>
/// Rigid alignment following Shine Stacker: ORB + Hamming, then SIFT + Lowe 0.75 on failure,
/// estimateAffinePartial2D, INTER_CUBIC, and BORDER_REPLICATE_BLUR.
/// The chain runs from the middle frame outward. Each frame aligns to the last successfully aligned neighbor.
/// </summary>
internal static class RigidAligner
{
    private const double ResolutionTargetMegapixels = 1.5;
    private const int Kilo = 1024;
    private const int MinGoodMatches = 20;
    private const double Ratio = 0.75;
    private const double RansacReprojThreshold = 3.0;
    private const ulong MaxIters = 2000;
    private const double Confidence = 0.999;
    private const ulong RefineIters = 100;
    private const double BorderBlurSigma = 50;
    private const double MaxRotationDegrees = 20;
    private const double MinScale = 0.5;
    private const double MaxScale = 1.5;
    private const double MaxShearDegrees = 10;
    private const double MaxTranslationRatio = 0.2;

    public static int ReferenceIndex(int frameCount) => frameCount / 2;

    /// <summary>Returns aligned frames in the original order. Failed frames are omitted (null).</summary>
    public static Mat?[] AlignAll(IReadOnlyList<Mat> frames, Action<int, int> report, CancellationToken cancellationToken,
        out IReadOnlyList<ShineFrameDisplacement> displacements)
    {
        int count = frames.Count;
        int reference = ReferenceIndex(count);
        var aligned = new Mat?[count];
        var frameDisplacements = new ShineFrameDisplacement?[count];
        frameDisplacements[reference] = new ShineFrameDisplacement(reference, 0, 0);
        try
        {
            aligned[reference] = frames[reference].Clone();
            report(1, count);

        int last = reference;
        for (int index = reference + 1; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            aligned[index] = TryAlign(aligned[last]!, frames[index], out Point2f? displacement);
            if (aligned[index] is not null)
            {
                frameDisplacements[index] = new ShineFrameDisplacement(index, displacement!.Value.X, displacement.Value.Y);
                last = index;
            }
            report(index - reference + 1, count);
        }

        last = reference;
        for (int index = reference - 1; index >= 0; index--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            aligned[index] = TryAlign(aligned[last]!, frames[index], out Point2f? displacement);
            if (aligned[index] is not null)
            {
                frameDisplacements[index] = new ShineFrameDisplacement(index, displacement!.Value.X, displacement.Value.Y);
                last = index;
            }
            report(count - index, count);
        }

            displacements = frameDisplacements.Where(item => item is not null).Select(item => item!).ToArray();
            return aligned;
        }
        catch
        {
            foreach (Mat? frame in aligned)
                frame?.Dispose();
            throw;
        }
    }

    private static Mat? TryAlign(Mat reference, Mat moving, out Point2f? displacement)
    {
        displacement = null;
        Mat? matrix = Estimate(reference, moving, useSift: false);
        matrix ??= Estimate(reference, moving, useSift: true);
        try
        {
            if (matrix is null || !IsAcceptable(matrix, reference.Width, reference.Height))
                return null;
            double centerX = (moving.Width - 1) * 0.5;
            double centerY = (moving.Height - 1) * 0.5;
            double mappedX = matrix.At<double>(0, 0) * centerX + matrix.At<double>(0, 1) * centerY + matrix.At<double>(0, 2);
            double mappedY = matrix.At<double>(1, 0) * centerX + matrix.At<double>(1, 1) * centerY + matrix.At<double>(1, 2);
            displacement = new Point2f((float)(mappedX - centerX), (float)(mappedY - centerY));
            return WarpReplicateBlur(moving, matrix, reference.Width, reference.Height);
        }
        finally
        {
            matrix?.Dispose();
        }
    }

    private static Mat? Estimate(Mat reference, Mat moving, bool useSift)
    {
        int subsample = SubsampleFactor(moving.Rows, moving.Cols);
        Mat? matrix = EstimateAt(reference, moving, subsample, useSift);
        if (matrix is null && subsample > 1)
            matrix = EstimateAt(reference, moving, 1, useSift);
        return matrix;
    }

    private static Mat? EstimateAt(Mat reference, Mat moving, int subsample, bool useSift)
    {
        using Mat referenceView = Subsample(reference, subsample);
        using Mat movingView = Subsample(moving, subsample);
        using var queryDescriptors = new Mat();
        using var trainDescriptors = new Mat();
        KeyPoint[] queryPoints;
        KeyPoint[] trainPoints;
        using Feature2D detector = CreateDetector(useSift);
        detector.DetectAndCompute(movingView, null, out queryPoints, queryDescriptors);
        detector.DetectAndCompute(referenceView, null, out trainPoints, trainDescriptors);
        if (queryDescriptors.Empty() || trainDescriptors.Empty())
            return null;

        DMatch[] matches = useSift
            ? RatioMatches(queryDescriptors, trainDescriptors)
            : HammingMatches(queryDescriptors, trainDescriptors);
        if (matches.Length < MinGoodMatches)
            return null;

        var source = new Point2f[matches.Length];
        var destination = new Point2f[matches.Length];
        for (int i = 0; i < matches.Length; i++)
        {
            source[i] = queryPoints[matches[i].QueryIdx].Pt;
            destination[i] = trainPoints[matches[i].TrainIdx].Pt;
        }

        using Mat sourceMat = Points(source);
        using Mat destinationMat = Points(destination);
        using var inliers = new Mat();
        using Mat? affine = Cv2.EstimateAffinePartial2D(
            sourceMat, destinationMat, inliers, RobustEstimationAlgorithms.RANSAC,
            RansacReprojThreshold, MaxIters, Confidence, RefineIters);
        if (affine is null || affine.Empty() || affine.Rows < 2 || affine.Cols < 3)
            return null;

        using var full = new Mat();
        affine.ConvertTo(full, MatType.CV_64FC1);
        if (subsample > 1)
        {
            full.Set<double>(0, 2, full.At<double>(0, 2) * subsample);
            full.Set<double>(1, 2, full.At<double>(1, 2) * subsample);
        }

        return full.Clone();
    }

    private static Feature2D CreateDetector(bool useSift)
    {
        if (useSift)
            return SIFT.Create(0, 3, 0.04, 10, 1.6);
        return ORB.Create(500, 1.2f, 8, 31, 0, 2, ORBScoreType.Harris, 31, 20);
    }

    private static DMatch[] HammingMatches(Mat query, Mat train)
    {
        using var matcher = new BFMatcher(NormTypes.Hamming, crossCheck: true);
        DMatch[] matches = matcher.Match(query, train);
        Array.Sort(matches, static (left, right) => left.Distance.CompareTo(right.Distance));
        return matches;
    }

    private static DMatch[] RatioMatches(Mat query, Mat train)
    {
        using var matcher = new BFMatcher(NormTypes.L2);
        DMatch[][] pairs = matcher.KnnMatch(query, train, 2);
        var accepted = new List<DMatch>(pairs.Length);
        foreach (DMatch[] pair in pairs)
        {
            if (pair.Length < 2)
                continue;
            if (pair[0].Distance < Ratio * pair[1].Distance)
                accepted.Add(pair[0]);
        }

        return accepted.ToArray();
    }

    private static Mat WarpReplicateBlur(Mat moving, Mat affine, int width, int height)
    {
        var size = new Size(width, height);
        var warped = new Mat();
        Cv2.WarpAffine(moving, warped, affine, size, InterpolationFlags.Cubic, BorderTypes.Replicate);

        using var ones = new Mat(moving.Rows, moving.Cols, MatType.CV_8UC1);
        ones.SetTo(new Scalar(255));
        using var coverage = new Mat();
        Cv2.WarpAffine(ones, coverage, affine, size, InterpolationFlags.Linear, BorderTypes.Constant, Scalar.All(0));
        using var blurred = new Mat();
        Cv2.GaussianBlur(warped, blurred, new Size(21, 21), BorderBlurSigma, 0, BorderTypes.Reflect101);
        CopyWhereMaskZero(warped, blurred, coverage);
        return warped;
    }

    private static unsafe void CopyWhereMaskZero(Mat target, Mat source, Mat mask)
    {
        int channels = target.Channels();
        int rows = target.Rows;
        int cols = target.Cols;
        byte* targetBase = (byte*)target.Data;
        byte* sourceBase = (byte*)source.Data;
        byte* maskBase = (byte*)mask.Data;
        int targetStep = (int)target.Step();
        int sourceStep = (int)source.Step();
        int maskStep = (int)mask.Step();
        for (int y = 0; y < rows; y++)
        {
            byte* targetRow = targetBase + y * targetStep;
            byte* sourceRow = sourceBase + y * sourceStep;
            byte* maskRow = maskBase + y * maskStep;
            for (int x = 0; x < cols; x++)
            {
                if (maskRow[x] != 0)
                    continue;
                int offset = x * channels;
                for (int channel = 0; channel < channels; channel++)
                    targetRow[offset + channel] = sourceRow[offset + channel];
            }
        }
    }

    private static bool IsAcceptable(Mat affine, int width, int height)
    {
        double a = affine.At<double>(0, 0);
        double b = affine.At<double>(0, 1);
        double tx = affine.At<double>(0, 2);
        double c = affine.At<double>(1, 0);
        double d = affine.At<double>(1, 1);
        double ty = affine.At<double>(1, 2);
        double scaleX = Math.Sqrt(a * a + b * b);
        double scaleY = Math.Sqrt(c * c + d * d);
        double rotation = Math.Atan2(b, a) * 180.0 / Math.PI;
        double shear = Math.Atan2(-c, d) * 180.0 / Math.PI - rotation;
        shear = (shear + 180.0) % 360.0 - 180.0;
        if (double.IsNaN(shear))
            shear = 0;
        return Math.Abs(rotation) <= MaxRotationDegrees
            && scaleX >= MinScale && scaleX <= MaxScale
            && scaleY >= MinScale && scaleY <= MaxScale
            && Math.Abs(shear) <= MaxShearDegrees
            && Math.Abs(tx) <= width * MaxTranslationRatio
            && Math.Abs(ty) <= height * MaxTranslationRatio;
    }

    internal static int SubsampleFactor(int height, int width)
    {
        double megapixels = (height / (double)Kilo) * (width / (double)Kilo);
        return (int)Math.Sqrt(1 + Math.Floor(megapixels / ResolutionTargetMegapixels));
    }

    private static Mat Subsample(Mat image, int factor)
    {
        if (factor <= 1)
            return image.Clone();
        var reduced = new Mat();
        Cv2.Resize(image, reduced, new Size(), 1.0 / factor, 1.0 / factor, InterpolationFlags.Area);
        return reduced;
    }

    private static Mat Points(Point2f[] points)
    {
        var mat = new Mat(points.Length, 1, MatType.CV_32FC2);
        mat.SetArray(points);
        return mat;
    }
}

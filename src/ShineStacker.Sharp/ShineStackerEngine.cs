using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenCvSharp;

namespace ShineStacker.Sharp;

/// <summary>
/// EDF without Python: rigid alignment and Laplacian pyramid fusion with halo reduction.
/// The algorithm is a port of the corresponding Shine Stacker path (LGPL-3.0). The assembly is replaceable.
/// </summary>
public static class ShineStackerEngine
{
    public const string EngineName = "Shine Stacker Sharp: rigid + pyramid halo reduction";

    public static Task<ShineStackerResult> StackAsync(
        IReadOnlyList<ShineFrame> frames,
        IProgress<ShineStackerProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        return Task.Run(() => Stack(frames, progress, cancellationToken), cancellationToken);
    }

    public static ShineStackerResult Stack(
        IReadOnlyList<ShineFrame> frames,
        IProgress<ShineStackerProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count < 2)
            throw new InvalidOperationException("Shine Stacker requires at least two EDF frames.");
        ShineFrame first = frames[0];
        for (int index = 1; index < frames.Count; index++)
        {
            if (frames[index].Width != first.Width || frames[index].Height != first.Height)
                throw new InvalidOperationException("All EDF frames must have the same size.");
        }

        var timings = new List<ShineStageTiming>();
        var started = Stopwatch.StartNew();
        try
        {
            _ = Cv2.GetTickCount();
        }
        catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException)
        {
            throw new InvalidOperationException(
                "The native OpenCvSharp library was not found. Build the application with the OpenCvSharp runtime for this platform so OpenCvSharpExtern is available.",
                ex);
        }

        started.Stop();
        timings.Add(new ShineStageTiming("OpenCV initialization", started.Elapsed.TotalMilliseconds));
        Report(progress, 2, "Preparing frames", "Converting frames to BGR", 0, frames.Count);

        started.Restart();
        var decoded = new Mat[frames.Count];
        try
        {
            for (int index = 0; index < frames.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                decoded[index] = ToBgr(frames[index]);
                Report(progress, Percent(index + 1, frames.Count, 2, 8),
                    "Preparing frames", $"Converting frames: {index + 1}/{frames.Count}",
                    index + 1, frames.Count);
            }

            started.Stop();
            timings.Add(new ShineStageTiming("Converting source frames to BGR", started.Elapsed.TotalMilliseconds));

            started.Restart();
            Mat?[] aligned = RigidAligner.AlignAll(decoded, (completed, total) =>
                Report(progress, Percent(completed, total, 8, 35),
                    "Alignment", $"Alignment: {completed}/{total}", completed, total),
                cancellationToken, out IReadOnlyList<ShineFrameDisplacement> displacements);
            try
            {
                started.Stop();
                timings.Add(new ShineStageTiming("Alignment — rigid ORB/SIFT", started.Elapsed.TotalMilliseconds));

                var used = new List<Mat>();
                foreach (Mat? frame in aligned)
                {
                    if (frame is not null)
                        used.Add(frame);
                }

                if (used.Count == 0)
                    throw new InvalidOperationException("No frame could be aligned.");

                started.Restart();
                using Mat fused = PyramidFuser.Fuse(used, (completed, total) =>
                    Report(progress, Percent(completed, total, 35, 96),
                        "Pyramid fusion", $"Pyramid fusion: {completed}/{total}", completed, total),
                    cancellationToken);
                byte[] pixels = CopyContinuous(fused);
                started.Stop();
                timings.Add(new ShineStageTiming("Pyramid fusion — halo reduction", started.Elapsed.TotalMilliseconds));
                Report(progress, 100, "Done", "Shine Stacker result is ready", 1, 1);

                return new ShineStackerResult
                {
                    Width = first.Width,
                    Height = first.Height,
                    Stride = first.Width * 3,
                    Pixels = pixels,
                    FrameCount = frames.Count,
                    FramesUsed = used.Count,
                    ReferenceFrameIndex = RigidAligner.ReferenceIndex(frames.Count),
                    Displacements = displacements,
                    EngineName = EngineName,
                    StageTimings = timings,
                };
            }
            finally
            {
                foreach (Mat? frame in aligned)
                    frame?.Dispose();
            }
        }
        finally
        {
            foreach (Mat? frame in decoded)
                frame?.Dispose();
        }
    }

    private static Mat ToBgr(ShineFrame frame)
    {
        MatType type = frame.Format switch
        {
            ShinePixelFormat.Gray8 => MatType.CV_8UC1,
            ShinePixelFormat.Bgr24 => MatType.CV_8UC3,
            _ => MatType.CV_8UC4,
        };
        var handle = GCHandle.Alloc(frame.Pixels, GCHandleType.Pinned);
        try
        {
            using var view = Mat.FromPixelData(frame.Height, frame.Width, type, handle.AddrOfPinnedObject(), frame.Stride);
            var bgr = new Mat();
            switch (frame.Format)
            {
                case ShinePixelFormat.Bgr24:
                    view.CopyTo(bgr);
                    break;
                case ShinePixelFormat.Bgr32:
                    Cv2.CvtColor(view, bgr, ColorConversionCodes.BGRA2BGR);
                    break;
                default:
                    Cv2.CvtColor(view, bgr, ColorConversionCodes.GRAY2BGR);
                    break;
            }

            return bgr;
        }
        finally
        {
            handle.Free();
        }
    }

    private static byte[] CopyContinuous(Mat source)
    {
        int width = source.Cols;
        int height = source.Rows;
        var pixels = new byte[checked(width * height * source.ElemSize())];
        int rowBytes = width * source.ElemSize();
        int step = (int)source.Step();
        for (int y = 0; y < height; y++)
            Marshal.Copy(source.Data + y * step, pixels, y * rowBytes, rowBytes);
        return pixels;
    }

    private static int Percent(int completed, int total, int from, int to)
    {
        if (total <= 0)
            return from;
        return from + (int)Math.Round((to - from) * (completed / (double)total));
    }

    private static void Report(IProgress<ShineStackerProgress>? progress, int percent, string phase,
        string message, int completed, int total)
    {
        progress?.Report(new ShineStackerProgress(Math.Clamp(percent, 0, 100), phase, message, completed, total));
    }
}

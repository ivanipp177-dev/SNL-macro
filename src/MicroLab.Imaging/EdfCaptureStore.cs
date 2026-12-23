using System.Text.Json;
using System.Text.Json.Serialization;
using MicroLab.Core;

namespace MicroLab.Imaging;

public sealed record EdfCaptureStackManifest(
    int SchemaVersion,
    DateTimeOffset SavedAt,
    string CameraId,
    string CameraName,
    int Width,
    int Height,
    PixelFormat Format,
    int Stride,
    double ZoomMagnification,
    double FrontLensMagnification,
    IReadOnlyList<EdfCaptureFrameManifest> Frames);

public sealed record EdfCaptureFrameManifest(
    string FileName,
    long Sequence,
    DateTimeOffset Timestamp,
    long ByteCount);

/// <summary>Сохраняет сырой EDF-стек без преобразования пикселей и без изменения буфера в памяти.</summary>
public static class EdfCaptureStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Save(string parentDirectory, string cameraId, string cameraName,
        IReadOnlyList<EdfCaptureFrame> frames)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentDirectory);
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count == 0) throw new InvalidOperationException("Нельзя сохранить пустой EDF-стек.");
        EdfCaptureFrame first = frames[0];
        if (frames.Any(frame => frame.Width != first.Width || frame.Height != first.Height ||
                                frame.Format != first.Format || frame.Stride != first.Stride))
            throw new InvalidOperationException("В буфере EDF есть кадры с разными форматами или размерами.");

        Directory.CreateDirectory(parentDirectory);
        string stackName = "EDF_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", System.Globalization.CultureInfo.InvariantCulture);
        string finalDirectory = Path.Combine(parentDirectory, stackName);
        if (Directory.Exists(finalDirectory))
            finalDirectory += "_" + Guid.NewGuid().ToString("N")[..8];
        string temporaryDirectory = finalDirectory + ".pending";
        Directory.CreateDirectory(temporaryDirectory);

        try
        {
            var frameInfo = new List<EdfCaptureFrameManifest>(frames.Count);
            for (int index = 0; index < frames.Count; index++)
            {
                EdfCaptureFrame frame = frames[index];
                long byteCount = checked((long)frame.Stride * frame.Height);
                if (frame.Pixels.LongLength < byteCount)
                    throw new InvalidOperationException($"Буфер кадра #{frame.Sequence} неполный.");

                string fileName = $"frame_{index + 1:0000}.raw";
                string filePath = Path.Combine(temporaryDirectory, fileName);
                using (var output = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                           bufferSize: 1024 * 1024, FileOptions.SequentialScan))
                {
                    output.Write(frame.Pixels, 0, checked((int)byteCount));
                    output.Flush(flushToDisk: true);
                }
                frameInfo.Add(new EdfCaptureFrameManifest(fileName, frame.Sequence, frame.Timestamp, byteCount));
            }

            double zoom = first.ZoomMagnification;
            double frontLens = first.FrontLensMagnification;
            var manifest = new EdfCaptureStackManifest(1, DateTimeOffset.Now, cameraId, cameraName,
                first.Width, first.Height, first.Format, first.Stride, zoom, frontLens, frameInfo);
            File.WriteAllText(Path.Combine(temporaryDirectory, "stack.json"),
                JsonSerializer.Serialize(manifest, JsonOptions));
            Directory.Move(temporaryDirectory, finalDirectory);
            return finalDirectory;
        }
        catch
        {
            try { Directory.Delete(temporaryDirectory, recursive: true); }
            catch { /* preserve the original save error */ }
            throw;
        }
    }
}

using System.Text.Json;
using MicroLab.Calibration;
using MicroLab.Measurement;

namespace MicroLab.Imaging;

/// <summary>Читает и записывает JSON sidecar рядом с файлом снимка.</summary>
public static class ImageSidecarStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    /// <summary>Используется суффикс .json после исходного расширения, например sample.tif.json.</summary>
    public static string GetSidecarPath(string imagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        return Path.GetFullPath(imagePath) + ".json";
    }

    public static void Save(string imagePath, ImageDocumentMetadata metadata)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        ArgumentNullException.ThrowIfNull(metadata);
        if (metadata.ImageWidth <= 0 || metadata.ImageHeight <= 0)
            throw new ArgumentException("Для записи sidecar требуются размеры исходного изображения.", nameof(metadata));

        var payload = ToPayload(metadata);
        string sidecarPath = GetSidecarPath(imagePath);
        string directory = Path.GetDirectoryName(sidecarPath)!;
        Directory.CreateDirectory(directory);
        string temporaryPath = sidecarPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            string json = JsonSerializer.Serialize(payload, JsonOptions);
            File.WriteAllText(temporaryPath, json);
            File.Move(temporaryPath, sidecarPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    /// <summary>Возвращает null, если sidecar отсутствует или имеет устаревшую схему 1–2.</summary>
    public static ImageDocumentMetadata? Load(string imagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        string sidecarPath = GetSidecarPath(imagePath);
        if (!File.Exists(sidecarPath)) return null;

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(sidecarPath));
        if (!document.RootElement.TryGetProperty("schemaVersion", out JsonElement versionElement) ||
            !versionElement.TryGetInt32(out int version))
            throw new InvalidDataException($"В sidecar отсутствует версия схемы: {sidecarPath}");

        if (version is 1 or 2) return null;
        if (version != ImageDocumentMetadata.CurrentSchemaVersion)
            throw new InvalidDataException(
                $"Версия метаданных {version} не поддерживается (ожидается {ImageDocumentMetadata.CurrentSchemaVersion}).");
        return FromPayload(JsonSerializer.Deserialize<SidecarPayload>(
            document.RootElement.GetRawText(), JsonOptions)
            ?? throw new InvalidDataException($"Файл метаданных пуст или повреждён: {sidecarPath}"));
    }

    private static SidecarPayload ToPayload(ImageDocumentMetadata metadata)
    {
        var payload = new SidecarPayload
        {
            SavedAt = metadata.SavedAt,
            ImageFileName = metadata.ImageFileName,
            SampleDescription = metadata.SampleDescription,
            Conclusion = metadata.Conclusion,
            GraphicsFlattened = metadata.GraphicsFlattened,
            OriginalImageFileName = metadata.OriginalImageFileName,
            ImageWidth = metadata.ImageWidth,
            ImageHeight = metadata.ImageHeight,
            ObjectiveMagnification = metadata.ObjectiveMagnification,
            MicrometersPerPixelX = metadata.MicrometersPerPixelX,
            MicrometersPerPixelY = metadata.MicrometersPerPixelY,
            CalibrationScaleIsAuthoritative = metadata.CalibrationScaleIsAuthoritative,
            ProcessingDescription = metadata.ProcessingDescription,
            CalibrationKey = metadata.CalibrationKey,
            CalibrationReferenceKey = metadata.CalibrationReferenceKey,
            Camera = metadata.Camera,
            Measurements = (metadata.Measurements ?? [])
                .Select(figure => ImageCoordinateMapper.ToPixels(figure, metadata.ImageWidth, metadata.ImageHeight))
                .ToList(),
            ScaleBar = metadata.ScaleBar is { } scaleBar
                ? new PixelScaleBarSnapshot(
                    scaleBar.Visible,
                    scaleBar.X is { } x ? x * metadata.ImageWidth : null,
                    scaleBar.Y is { } y ? y * metadata.ImageHeight : null,
                    scaleBar.LengthMicrometers)
                : null,
        };
        return payload;
    }

    private static ImageDocumentMetadata FromPayload(SidecarPayload payload)
    {
        if (payload.ImageWidth <= 0 || payload.ImageHeight <= 0)
            throw new InvalidDataException("В sidecar версии 3 должны быть указаны положительные размеры изображения.");
        return new ImageDocumentMetadata
        {
            SchemaVersion = ImageDocumentMetadata.CurrentSchemaVersion,
            SavedAt = payload.SavedAt,
            ImageFileName = payload.ImageFileName,
            SampleDescription = payload.SampleDescription,
            Conclusion = payload.Conclusion ?? string.Empty,
            GraphicsFlattened = payload.GraphicsFlattened,
            OriginalImageFileName = payload.OriginalImageFileName,
            ImageWidth = payload.ImageWidth,
            ImageHeight = payload.ImageHeight,
            ObjectiveMagnification = payload.ObjectiveMagnification,
            MicrometersPerPixelX = payload.MicrometersPerPixelX,
            MicrometersPerPixelY = payload.MicrometersPerPixelY,
            CalibrationScaleIsAuthoritative = payload.CalibrationScaleIsAuthoritative,
            ProcessingDescription = payload.ProcessingDescription,
            CalibrationKey = payload.CalibrationKey,
            CalibrationReferenceKey = payload.CalibrationReferenceKey,
            Camera = payload.Camera,
            Measurements = (payload.Measurements ?? [])
                .Select(figure => ImageCoordinateMapper.ToNormalized(figure, payload.ImageWidth, payload.ImageHeight))
                .ToList(),
            ScaleBar = payload.ScaleBar is { } scaleBar
                ? new ScaleBarSnapshot(
                    scaleBar.Visible,
                    scaleBar.PixelX is { } x ? x / payload.ImageWidth : null,
                    scaleBar.PixelY is { } y ? y / payload.ImageHeight : null,
                    scaleBar.LengthMicrometers)
                : null,
        };
    }

    private sealed class SidecarPayload
    {
        public SidecarPayload() { }

        public int SchemaVersion { get; set; } = ImageDocumentMetadata.CurrentSchemaVersion;
        public DateTimeOffset SavedAt { get; set; } = DateTimeOffset.Now;
        public string ImageFileName { get; set; } = string.Empty;
        public string SampleDescription { get; set; } = string.Empty;
        public string? Conclusion { get; set; } = string.Empty;
        public bool GraphicsFlattened { get; set; }
        public string? OriginalImageFileName { get; set; }
        public int ImageWidth { get; set; }
        public int ImageHeight { get; set; }
        public double ObjectiveMagnification { get; set; }
        public double? MicrometersPerPixelX { get; set; }
        public double? MicrometersPerPixelY { get; set; }
        public bool CalibrationScaleIsAuthoritative { get; set; }
        public string? ProcessingDescription { get; set; }
        public CalibrationKey? CalibrationKey { get; set; }
        public CalibrationKey? CalibrationReferenceKey { get; set; }
        public CameraSettingsSnapshot? Camera { get; set; }
        public List<PixelMeasurementFigure> Measurements { get; set; } = [];
        public PixelScaleBarSnapshot? ScaleBar { get; set; }
    }


}

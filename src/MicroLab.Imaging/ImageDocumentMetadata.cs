using MicroLab.Calibration;
using MicroLab.Core;
using MicroLab.Measurement;

namespace MicroLab.Imaging;

/// <summary>Метаданные снимка, хранящиеся отдельно от исходного файла изображения.</summary>
public sealed class ImageDocumentMetadata
{
    public const int CurrentSchemaVersion = 3;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public DateTimeOffset SavedAt { get; set; } = DateTimeOffset.Now;
    public string ImageFileName { get; set; } = string.Empty;
    public string SampleDescription { get; set; } = string.Empty;
    public string Conclusion { get; set; } = string.Empty;
    public bool GraphicsFlattened { get; set; }
    /// <summary>Relative companion image with clean pixels, present when graphics are flattened into the main file.</summary>
    public string? OriginalImageFileName { get; set; }
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public double ObjectiveMagnification { get; set; }
    public double? MicrometersPerPixelX { get; set; }
    public double? MicrometersPerPixelY { get; set; }
    /// <summary>When true, do not infer a different calibration from the output bitmap dimensions.</summary>
    public bool CalibrationScaleIsAuthoritative { get; set; }
    /// <summary>Описание HDR/EDF и параметров обработки, сохраняемое в sidecar.</summary>
    public string? ProcessingDescription { get; set; }
    public CalibrationKey? CalibrationKey { get; set; }
    /// <summary>Explicit user-selected source calibration used to scale this snapshot.</summary>
    public CalibrationKey? CalibrationReferenceKey { get; set; }
    public CameraSettingsSnapshot? Camera { get; set; }
    /// <summary>Runtime geometry uses normalized coordinates; the sidecar writer stores pixel coordinates.</summary>
    public List<IMeasurementFigure> Measurements { get; set; } = [];
    public ScaleBarSnapshot? ScaleBar { get; set; }
}

/// <summary>Параметры съёмки, сохранённые с документом.</summary>
public sealed record CameraSettingsSnapshot(
    string? Provider,
    string? DeviceId,
    string? DeviceName,
    int Width,
    int Height,
    PixelFormat PixelFormat,
    DateTimeOffset CapturedAt,
    bool? AutoExposure,
    double? ExposureMilliseconds,
    double? Gain);

/// <summary>Состояние масштабной линейки в нормализованных координатах кадра.</summary>
public sealed record ScaleBarSnapshot(bool Visible, double? X, double? Y, double LengthMicrometers);

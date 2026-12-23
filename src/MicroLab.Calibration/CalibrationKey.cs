using System.Text.Json.Serialization;

namespace MicroLab.Calibration;

/// <summary>Точный ключ стереокалибровки для камеры, зума, фронтальной линзы и разрешения.</summary>
public sealed record CalibrationKey
{
    public string CameraId { get; init; } = string.Empty;
    public double ObjectiveMagnification { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    /// <summary>Увеличение установленной фронтальной линзы.</summary>
    public double FrontLensMagnification { get; init; } = 1.0;
    public double? CMountMagnification { get; init; }

    [JsonConstructor]
    public CalibrationKey() { }

    public CalibrationKey(string cameraId, double objectiveMagnification, int width, int height,
        double frontLensMagnification = 1.0, double? cMountMagnification = null)
    {
        if (string.IsNullOrWhiteSpace(cameraId))
            throw new ArgumentException("Camera ID must be specified.", nameof(cameraId));
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (!double.IsFinite(objectiveMagnification) || objectiveMagnification <= 0)
            throw new ArgumentOutOfRangeException(nameof(objectiveMagnification));
        if (!double.IsFinite(frontLensMagnification) || frontLensMagnification <= 0)
            throw new ArgumentOutOfRangeException(nameof(frontLensMagnification));
        if (cMountMagnification is { } cMount && (!double.IsFinite(cMount) || cMount < 0.30 || cMount > 2.50))
            throw new ArgumentOutOfRangeException(nameof(cMountMagnification));

        CameraId = cameraId.Trim();
        ObjectiveMagnification = objectiveMagnification;
        Width = width;
        Height = height;
        FrontLensMagnification = frontLensMagnification;
        CMountMagnification = cMountMagnification;
    }
}

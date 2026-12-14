using System.Text.Json.Serialization;

namespace MicroLab.Calibration;

public enum CalibrationMicroscopeMode
{
    Revolver,
    Stereo,
}

/// <summary>Точный ключ калибровки для камеры, оптики, режима и разрешения.</summary>
public sealed record CalibrationKey
{
    public string CameraId { get; init; } = string.Empty;
    public int ObjectiveMagnification { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public CalibrationMicroscopeMode MicroscopeMode { get; init; } = CalibrationMicroscopeMode.Revolver;
    /// <summary>Для револьверной системы всегда 1; для стереосистемы различает фронтальные линзы.</summary>
    public double FrontLensMagnification { get; init; } = 1.0;

    [JsonConstructor]
    public CalibrationKey() { }

    public CalibrationKey(string cameraId, int objectiveMagnification, int width, int height,
        CalibrationMicroscopeMode microscopeMode = CalibrationMicroscopeMode.Revolver,
        double frontLensMagnification = 1.0)
    {
        if (string.IsNullOrWhiteSpace(cameraId))
            throw new ArgumentException("Camera ID must be specified.", nameof(cameraId));
        if (objectiveMagnification <= 0)
            throw new ArgumentOutOfRangeException(nameof(objectiveMagnification));
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (!Enum.IsDefined(microscopeMode)) throw new ArgumentOutOfRangeException(nameof(microscopeMode));
        if (microscopeMode == CalibrationMicroscopeMode.Revolver)
            frontLensMagnification = 1.0;
        if (!double.IsFinite(frontLensMagnification) || frontLensMagnification <= 0)
            throw new ArgumentOutOfRangeException(nameof(frontLensMagnification));

        CameraId = cameraId.Trim();
        ObjectiveMagnification = objectiveMagnification;
        Width = width;
        Height = height;
        MicroscopeMode = microscopeMode;
        FrontLensMagnification = frontLensMagnification;
    }
}

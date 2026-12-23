using System.Text.Json.Serialization;

namespace MicroLab.Calibration;

/// <summary>Масштабы пикселя, измеренные для точной конфигурации оптической системы.</summary>
public sealed record CalibrationRecord
{
    public CalibrationKey Key { get; }
    public double MicrometersPerPixelX { get; }
    public double MicrometersPerPixelY { get; }
    [JsonIgnore]
    public CalibrationScale Scale => new(MicrometersPerPixelX, MicrometersPerPixelY);
    public DateTimeOffset CalibratedAt { get; }
    public CalibrationSource Source { get; }

    public CalibrationRecord(CalibrationKey key, double micrometersPerPixelX,
        double micrometersPerPixelY, DateTimeOffset calibratedAt,
        CalibrationSource source = CalibrationSource.Measured)
    {
        ArgumentNullException.ThrowIfNull(key);
        ValidateScale(micrometersPerPixelX, nameof(micrometersPerPixelX));
        ValidateScale(micrometersPerPixelY, nameof(micrometersPerPixelY));

        Key = key;
        MicrometersPerPixelX = micrometersPerPixelX;
        MicrometersPerPixelY = micrometersPerPixelY;
        CalibratedAt = calibratedAt;
        Source = source;
    }

    private static void ValidateScale(double value, string parameterName)
    {
        if (!double.IsFinite(value) || value <= 0)
            throw new ArgumentOutOfRangeException(parameterName,
                "Pixel scale must be finite and greater than zero.");
    }
}

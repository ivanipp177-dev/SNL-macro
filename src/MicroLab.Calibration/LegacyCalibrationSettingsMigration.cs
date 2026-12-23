namespace MicroLab.Calibration;

/// <summary>Поля прежнего settings.json, до появления CalibrationKey и двух осей масштаба.</summary>
public sealed record LegacyCalibrationEntry(
    double ObjectiveMagnification,
    int Width,
    int Height,
    double MicrometersPerPixel,
    DateTimeOffset CalibratedAt);

public static class LegacyCalibrationSettingsMigration
{
    /// <summary>
    /// Мигрировать старую запись. Если настройки не содержали выбранную камеру, запись сохраняется
    /// под безопасным ID-заполнителем и не будет автоматически применена к неизвестной камере.
    /// </summary>
    public static CalibrationRecord Migrate(LegacyCalibrationEntry legacy, string? cameraId)
    {
        ArgumentNullException.ThrowIfNull(legacy);
        string id = string.IsNullOrWhiteSpace(cameraId) ? "legacy-unassigned-camera" : cameraId;
        var key = new CalibrationKey(id, legacy.ObjectiveMagnification, legacy.Width, legacy.Height);
        return new CalibrationRecord(key, legacy.MicrometersPerPixel, legacy.MicrometersPerPixel,
            legacy.CalibratedAt);
    }
}

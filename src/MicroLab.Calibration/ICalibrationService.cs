namespace MicroLab.Calibration;

/// <summary>Поиск точной калибровки, проверка применимости и доступ к масштабу документа.</summary>
public interface ICalibrationService
{
    /// <summary>Заменить текущий каталог калибровок, например после чтения настроек.</summary>
    void ReplaceRecords(IEnumerable<CalibrationRecord> records);

    CalibrationScale? GetScaleForCurrentMode(OpticalSystemContext opticalSystem,
        CalibrationResolution currentResolution);

    /// <summary>Получить сохранённый с изображением масштаб, если ключ соответствует его размерам.</summary>
    CalibrationScale? GetScaleForImage(CalibrationKey? calibrationKey, CalibrationScale? savedScale,
        CalibrationResolution imageResolution);

    CalibrationValidationResult Validate(OpticalSystemContext opticalSystem,
        CalibrationResolution currentResolution, CalibrationKey? referenceKey = null);

    bool IsCalibrationValid(OpticalSystemContext opticalSystem,
        CalibrationResolution currentResolution);
}

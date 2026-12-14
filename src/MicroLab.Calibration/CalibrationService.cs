namespace MicroLab.Calibration;

/// <summary>Точный поиск с явным fallback crop: сохраняется масштаб физического пикселя.</summary>
public sealed class CalibrationService : ICalibrationService
{
    private IReadOnlyDictionary<CalibrationKey, CalibrationRecord> _recordsByKey =
        new Dictionary<CalibrationKey, CalibrationRecord>();

    public CalibrationService(IEnumerable<CalibrationRecord>? records = null) =>
        ReplaceRecords(records ?? []);

    public void ReplaceRecords(IEnumerable<CalibrationRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var replacement = records
            .Where(record => record is not null)
            .GroupBy(record => record.Key)
            .ToDictionary(group => group.Key,
                group => group.OrderByDescending(record => record.CalibratedAt).First());
        Volatile.Write(ref _recordsByKey, replacement);
    }

    public CalibrationScale? GetScaleForCurrentMode(OpticalSystemContext opticalSystem,
        CalibrationResolution currentResolution)
    {
        CalibrationValidationResult result = Validate(opticalSystem, currentResolution);
        return result.IsValid ? result.Record!.Scale : null;
    }

    public CalibrationScale? GetScaleForImage(CalibrationKey? calibrationKey, CalibrationScale? savedScale,
        CalibrationResolution imageResolution)
    {
        if (calibrationKey is null || savedScale is null) return null;
        return calibrationKey.Width == imageResolution.Width && calibrationKey.Height == imageResolution.Height
            ? savedScale
            : null;
    }

    public CalibrationValidationResult Validate(OpticalSystemContext opticalSystem,
        CalibrationResolution currentResolution)
    {
        ArgumentNullException.ThrowIfNull(opticalSystem);
        if (!opticalSystem.Supports(currentResolution))
            return new CalibrationValidationResult(CalibrationValidityStatus.UnsupportedResolution, null);

        var records = Volatile.Read(ref _recordsByKey);
        CalibrationKey key = opticalSystem.CreateKey(currentResolution);
        if (records.TryGetValue(key, out CalibrationRecord? exact))
            return new CalibrationValidationResult(CalibrationValidityStatus.Valid, exact);

        // Fallback between supported output modes assumes the field of view is unchanged:
        // doubling output pixels halves object-space µm/px. Apply X/Y ratios independently.
        CalibrationRecord? reference = records.Values
            .Where(record => record.Key.CameraId == opticalSystem.CameraId &&
                record.Key.MicroscopeMode == opticalSystem.MicroscopeMode &&
                (opticalSystem.MicroscopeMode == CalibrationMicroscopeMode.Stereo ||
                 record.Key.ObjectiveMagnification == opticalSystem.ObjectiveMagnification))
            .OrderByDescending(record => record.CalibratedAt)
            .FirstOrDefault();
        if (reference is null)
            return new CalibrationValidationResult(CalibrationValidityStatus.MissingCalibration, null);

        if (opticalSystem.MicroscopeMode == CalibrationMicroscopeMode.Stereo)
        {
            // In stereo optics object-space µm/px varies inversely with zoom and
            // nominal front-lens magnification. This lets one measured setup seed
            // the configured zoom/lens combinations without mixing them with revolver records.
            double zoomFactor = (double)reference.Key.ObjectiveMagnification / opticalSystem.ObjectiveMagnification;
            double lensFactor = reference.Key.FrontLensMagnification / opticalSystem.FrontLensMagnification;
            double scaleFactorX = zoomFactor * lensFactor * reference.Key.Width / (double)currentResolution.Width;
            double scaleFactorY = zoomFactor * lensFactor * reference.Key.Height / (double)currentResolution.Height;
            var extrapolated = new CalibrationRecord(key,
                reference.MicrometersPerPixelX * scaleFactorX,
                reference.MicrometersPerPixelY * scaleFactorY,
                reference.CalibratedAt);
            return new CalibrationValidationResult(CalibrationValidityStatus.AssumedResolutionRescaling, extrapolated);
        }

        double revolverScaleFactorX = reference.Key.Width / (double)currentResolution.Width;
        double revolverScaleFactorY = reference.Key.Height / (double)currentResolution.Height;
        var rescaled = new CalibrationRecord(key,
            reference.MicrometersPerPixelX * revolverScaleFactorX,
            reference.MicrometersPerPixelY * revolverScaleFactorY,
            reference.CalibratedAt);
        return new CalibrationValidationResult(CalibrationValidityStatus.AssumedResolutionRescaling, rescaled);
    }

    public bool IsCalibrationValid(OpticalSystemContext opticalSystem,
        CalibrationResolution currentResolution) => Validate(opticalSystem, currentResolution).IsValid;
}

namespace MicroLab.Calibration;

/// <summary>Точный поиск стереокалибровки с явным пересчётом по зуму, линзе и выходному разрешению.</summary>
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
        CalibrationResolution currentResolution, CalibrationKey? referenceKey = null)
    {
        ArgumentNullException.ThrowIfNull(opticalSystem);
        if (!opticalSystem.Supports(currentResolution))
            return new CalibrationValidationResult(CalibrationValidityStatus.UnsupportedResolution, null);

        var records = Volatile.Read(ref _recordsByKey);
        CalibrationKey key = opticalSystem.CreateKey(currentResolution);
        if (records.TryGetValue(key, out CalibrationRecord? exact))
            return new CalibrationValidationResult(exact.Source == CalibrationSource.CalculatedFromReference
                ? CalibrationValidityStatus.CalculatedFromReference
                : CalibrationValidityStatus.Valid, exact);

        CalibrationRecord? reference;
        if (referenceKey is not null)
        {
            reference = records.GetValueOrDefault(referenceKey);
        }
        else
        {
            var sameResolutionReferences = records.Values
                .Where(record => record.Key.CameraId == opticalSystem.CameraId &&
                    record.Key.CMountMagnification == opticalSystem.CMountMagnification &&
                    record.Key.Width == currentResolution.Width && record.Key.Height == currentResolution.Height)
                .OrderBy(record => record.Source == CalibrationSource.Measured ? 0 : 1)
                .ThenByDescending(record => record.CalibratedAt)
                .ToArray();
            reference = sameResolutionReferences.FirstOrDefault();
            if (reference is null)
            {
                CalibrationRecord[] cameraRecords = records.Values
                    .Where(record => record.Key.CameraId == opticalSystem.CameraId &&
                        record.Key.CMountMagnification == opticalSystem.CMountMagnification)
                    .ToArray();
                if (cameraRecords.Any(record => Math.Abs(
                        record.Key.Width / (double)record.Key.Height -
                        currentResolution.Width / (double)currentResolution.Height) > 1e-6))
                    return new CalibrationValidationResult(CalibrationValidityStatus.CroppedFrameRequiresCalibration, null);
                if (cameraRecords.Length > 0)
                    return new CalibrationValidationResult(CalibrationValidityStatus.ReferenceSelectionRequired, null);
            }
        }
        if (reference is null || reference.Key.CameraId != opticalSystem.CameraId)
            return new CalibrationValidationResult(CalibrationValidityStatus.MissingCalibration, null);

        // A changed aspect ratio indicates sensor crop/ROI rather than simple resampling.
        double referenceAspect = reference.Key.Width / (double)reference.Key.Height;
        double currentAspect = currentResolution.Width / (double)currentResolution.Height;
        if (Math.Abs(referenceAspect - currentAspect) > Math.Max(referenceAspect, currentAspect) * 1e-6)
            return new CalibrationValidationResult(CalibrationValidityStatus.CroppedFrameRequiresCalibration, null);

        double cMountFactor;
        if (reference.Key.CMountMagnification is { } refCMount && opticalSystem.CMountMagnification is { } currentCMount)
            cMountFactor = refCMount / currentCMount;
        else if (reference.Key.CMountMagnification is null && opticalSystem.CMountMagnification is null)
            cMountFactor = 1.0;
        else
            return new CalibrationValidationResult(CalibrationValidityStatus.MissingCalibration, null);

        // In stereo optics object-space µm/px varies inversely with zoom, front lens and C-mount.
        double zoomFactor = reference.Key.ObjectiveMagnification / opticalSystem.ObjectiveMagnification;
        double lensFactor = reference.Key.FrontLensMagnification / opticalSystem.FrontLensMagnification;
        double scaleFactorX = zoomFactor * lensFactor * cMountFactor * reference.Key.Width / (double)currentResolution.Width;
        double scaleFactorY = zoomFactor * lensFactor * cMountFactor * reference.Key.Height / (double)currentResolution.Height;
        var extrapolated = new CalibrationRecord(key,
            reference.MicrometersPerPixelX * scaleFactorX,
            reference.MicrometersPerPixelY * scaleFactorY,
            reference.CalibratedAt, CalibrationSource.CalculatedFromReference);
        return new CalibrationValidationResult(CalibrationValidityStatus.CalculatedFromReference, extrapolated);
    }

    public bool IsCalibrationValid(OpticalSystemContext opticalSystem,
        CalibrationResolution currentResolution) => Validate(opticalSystem, currentResolution).IsValid;
}

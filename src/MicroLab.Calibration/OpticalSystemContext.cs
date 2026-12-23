namespace MicroLab.Calibration;

/// <summary>Выбранная стереооптика, камера и разрешения, поддерживаемые камерой.</summary>
public sealed class OpticalSystemContext
{
    public string CameraId { get; }
    public double ObjectiveMagnification { get; }
    public double? CMountMagnification { get; }
    public double FrontLensMagnification { get; }
    public IReadOnlySet<CalibrationResolution> SupportedResolutions { get; }

    public OpticalSystemContext(string cameraId, double objectiveMagnification, double? cMountMagnification,
        IEnumerable<CalibrationResolution> supportedResolutions, double frontLensMagnification = 1.0)
    {
        ArgumentNullException.ThrowIfNull(supportedResolutions);
        var resolutionSet = new HashSet<CalibrationResolution>(supportedResolutions);
        if (resolutionSet.Count == 0)
            throw new ArgumentException("At least one camera-supported resolution is required.", nameof(supportedResolutions));

        _ = new CalibrationKey(cameraId, objectiveMagnification, 1, 1, frontLensMagnification);
        if (cMountMagnification is { } cMount &&
            (!double.IsFinite(cMount) || cMount < 0.30 || cMount > 2.50))
            throw new ArgumentOutOfRangeException(nameof(cMountMagnification));
        CameraId = cameraId.Trim();
        ObjectiveMagnification = objectiveMagnification;
        CMountMagnification = cMountMagnification;
        FrontLensMagnification = frontLensMagnification;
        SupportedResolutions = resolutionSet;
    }

    public bool Supports(CalibrationResolution resolution) => SupportedResolutions.Contains(resolution);

    public CalibrationKey CreateKey(CalibrationResolution resolution) =>
        new(CameraId, ObjectiveMagnification, resolution.Width, resolution.Height, FrontLensMagnification,
            CMountMagnification);
}

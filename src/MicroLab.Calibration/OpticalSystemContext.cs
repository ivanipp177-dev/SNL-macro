namespace MicroLab.Calibration;

/// <summary>Выбранная камера, оптика и разрешения, поддерживаемые камерой.</summary>
public sealed class OpticalSystemContext
{
    public string CameraId { get; }
    public int ObjectiveMagnification { get; }
    public double? CMountMagnification { get; }
    public CalibrationMicroscopeMode MicroscopeMode { get; }
    public double FrontLensMagnification { get; }
    public IReadOnlySet<CalibrationResolution> SupportedResolutions { get; }

    public OpticalSystemContext(string cameraId, int objectiveMagnification, double? cMountMagnification,
        IEnumerable<CalibrationResolution> supportedResolutions)
        : this(cameraId, objectiveMagnification, cMountMagnification, supportedResolutions,
            CalibrationMicroscopeMode.Revolver, 1.0)
    {
    }

    public OpticalSystemContext(string cameraId, int objectiveMagnification, double? cMountMagnification,
        IEnumerable<CalibrationResolution> supportedResolutions, CalibrationMicroscopeMode microscopeMode,
        double frontLensMagnification)
    {
        ArgumentNullException.ThrowIfNull(supportedResolutions);
        var resolutionSet = new HashSet<CalibrationResolution>(supportedResolutions);
        if (resolutionSet.Count == 0)
            throw new ArgumentException("At least one camera-supported resolution is required.", nameof(supportedResolutions));

        _ = new CalibrationKey(cameraId, objectiveMagnification, 1, 1, microscopeMode, frontLensMagnification);
        if (cMountMagnification is { } cMount &&
            (!double.IsFinite(cMount) || cMount < 0.30 || cMount > 2.50))
            throw new ArgumentOutOfRangeException(nameof(cMountMagnification));
        CameraId = cameraId.Trim();
        ObjectiveMagnification = objectiveMagnification;
        CMountMagnification = cMountMagnification;
        MicroscopeMode = microscopeMode;
        FrontLensMagnification = microscopeMode == CalibrationMicroscopeMode.Revolver ? 1.0 : frontLensMagnification;
        SupportedResolutions = resolutionSet;
    }

    public bool Supports(CalibrationResolution resolution) => SupportedResolutions.Contains(resolution);

    public CalibrationKey CreateKey(CalibrationResolution resolution) =>
        new(CameraId, ObjectiveMagnification, resolution.Width, resolution.Height, MicroscopeMode, FrontLensMagnification);
}

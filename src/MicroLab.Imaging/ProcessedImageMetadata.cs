using MicroLab.Calibration;

namespace MicroLab.Imaging;

/// <summary>Metadata for computed images (HDR, EDF) derived from camera frames.</summary>
public static class ProcessedImageMetadata
{
    /// <summary>
    /// Creates metadata for a processed image. The scale is inherited from the source calibration,
    /// so it is never marked as authoritative: the result is not an exact calibrated measurement.
    /// </summary>
    public static ImageDocumentMetadata Create(int width, int height, double objectiveMagnification,
        CalibrationScale? sourceScale, CalibrationKey? calibrationKey, string processingDescription,
        CameraSettingsSnapshot? camera)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processingDescription);
        return new ImageDocumentMetadata
        {
            ImageWidth = width,
            ImageHeight = height,
            ObjectiveMagnification = objectiveMagnification,
            MicrometersPerPixelX = sourceScale?.MicrometersPerPixelX,
            MicrometersPerPixelY = sourceScale?.MicrometersPerPixelY,
            CalibrationScaleIsAuthoritative = false,
            ProcessingDescription = processingDescription,
            CalibrationKey = calibrationKey,
            Camera = camera,
        };
    }
}

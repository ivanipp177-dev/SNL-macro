namespace MicroLab.Core;

/// <summary>Идентификация физической камеры, независимая от USB-порта.</summary>
public interface ICameraIdentity
{
    string Model { get; }

    /// <summary>
    /// Normalized serial number read once when the camera is opened, or <see langword="null"/>
    /// when the SDK cannot provide it. Implementations must not throw.
    /// </summary>
    string? SerialNumber { get; }
}

/// <summary>Safe serial-number reading and calibration camera identity fallback.</summary>
public static class CameraSerialNumber
{
    /// <summary>Trims whitespace and trailing NUL characters; returns null for an empty value.</summary>
    public static string? Normalize(string? value)
    {
        string? trimmed = value?.Trim().TrimEnd('\0').Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    /// <summary>Runs an SDK reader and converts any failure into <see langword="null"/>.</summary>
    public static string? TryRead(Func<string?> reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        try
        {
            return Normalize(reader());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Includes TargetInvocationException from reflection and SDK interop failures.
            return null;
        }
    }

    /// <summary>Serial number when available; otherwise the provider device ID.</summary>
    public static string CalibrationCameraId(ICamera camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        return TryGetSerialNumber(camera) ?? camera.Info.Id;
    }

    /// <summary>Reads <see cref="ICameraIdentity.SerialNumber"/> without letting a faulty implementation throw.</summary>
    public static string? TryGetSerialNumber(ICamera? camera) =>
        camera is ICameraIdentity identity ? TryRead(() => identity.SerialNumber) : null;
}

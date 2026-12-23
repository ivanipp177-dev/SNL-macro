using System.Text.Json;
using MicroLab.Calibration;

namespace MicroLab.Calibration.Tests;

public sealed class CalibrationModelTests
{
    [Fact]
    public void KeyEqualityIncludesCameraZoomCMountFrontLensAndBothResolutionDimensions()
    {
        var key = new CalibrationKey("cam-01", 20, 1920, 1080);

        Assert.Equal(key, new CalibrationKey("cam-01", 20, 1920, 1080));
        Assert.NotEqual(key, new CalibrationKey("cam-02", 20, 1920, 1080));
        Assert.NotEqual(key, new CalibrationKey("cam-01", 40, 1920, 1080));
        Assert.NotEqual(key, new CalibrationKey("cam-01", 20, 1280, 1080));
        Assert.NotEqual(key, new CalibrationKey("cam-01", 20, 1920, 720));
        Assert.NotEqual(key, new CalibrationKey("cam-01", 20, 1920, 1080, 1.0, 0.75));
    }

    [Fact]
    public void KeyAcceptsClassicFractionalZoomAndCameraSerial()
    {
        var key = new CalibrationKey("TP240410161932DE071530AECB454E4", 0.65, 1920, 1080);
        Assert.Equal(0.65, key.ObjectiveMagnification);
        Assert.Equal("TP240410161932DE071530AECB454E4", key.CameraId);
    }

    [Fact]
    public void KeyTrimsDeviceId()
    {
        var key = new CalibrationKey("  camera-42  ", 10, 640, 480);

        Assert.Equal("camera-42", key.CameraId);
    }

    [Theory]
    [InlineData(0.29)]
    [InlineData(2.51)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void OpticalContextValidatesInformationalCMountWithoutUsingItInKey(double magnification)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OpticalSystemContext("camera", 10, magnification, [new CalibrationResolution(640, 480)]));
    }

    [Fact]
    public void KeyRejectsMissingIdentityAndInvalidObjectiveOrResolution()
    {
        Assert.Throws<ArgumentException>(() => new CalibrationKey(" ", 10, 640, 480));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CalibrationKey("camera", 0, 640, 480));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CalibrationKey("camera", 10, 0, 480));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CalibrationKey("camera", 10, 640, 0));
    }

    [Fact]
    public void RecordStoresIndependentPositiveXAndYScales()
    {
        var key = new CalibrationKey("camera", 40, 2048, 1536);
        var calibratedAt = DateTimeOffset.Parse("2026-12-09T12:00:00Z");
        var record = new CalibrationRecord(key, 0.125, 0.126, calibratedAt);

        Assert.Equal(key, record.Key);
        Assert.Equal(0.125, record.MicrometersPerPixelX);
        Assert.Equal(0.126, record.MicrometersPerPixelY);
        Assert.Equal(calibratedAt, record.CalibratedAt);
    }

    [Fact]
    public void CalibrationRecordRoundTripsThroughSystemTextJson()
    {
        var original = new CalibrationRecord(
            new CalibrationKey("camera-42", 20, 1920, 1080), 0.125, 0.125,
            DateTimeOffset.Parse("2026-12-13T10:00:00Z"));

        string json = JsonSerializer.Serialize(original);
        var restored = JsonSerializer.Deserialize<CalibrationRecord>(json);

        Assert.Equal(original, restored);
        Assert.Equal(original.Key, restored?.Key);
    }

    [Fact]
    public void CalibrationRecordPersistsMeasuredOrCalculatedSource()
    {
        var measured = new CalibrationRecord(new CalibrationKey("camera", 0.65, 640, 480),
            0.2, 0.2, DateTimeOffset.UtcNow, CalibrationSource.Measured);
        var calculated = new CalibrationRecord(new CalibrationKey("camera", 1.5, 640, 480),
            0.1, 0.1, DateTimeOffset.UtcNow, CalibrationSource.CalculatedFromReference);
        Assert.Equal(CalibrationSource.Measured, JsonSerializer.Deserialize<CalibrationRecord>(JsonSerializer.Serialize(measured))?.Source);
        Assert.Equal(CalibrationSource.CalculatedFromReference, JsonSerializer.Deserialize<CalibrationRecord>(JsonSerializer.Serialize(calculated))?.Source);
    }

    [Fact]
    public void CalibrationRecordWithoutOptionalLensFieldDefaultsToOneX()
    {
        const string json = """{"Key":{"CameraId":"camera-old","ObjectiveMagnification":10,"Width":640,"Height":480},"MicrometersPerPixelX":0.2,"MicrometersPerPixelY":0.2,"CalibratedAt":"2026-01-01T00:00:00+00:00"}""";

        var restored = JsonSerializer.Deserialize<CalibrationRecord>(json);

        Assert.NotNull(restored);
        Assert.Equal(1.0, restored.Key.FrontLensMagnification);
        Assert.Equal(CalibrationSource.Measured, restored.Source);
    }

    [Fact]
    public void LegacySettingsMigrationCopiesOldUniformScaleToBothAxes()
    {
        var legacy = new LegacyCalibrationEntry(20, 1920, 1080, 0.125, DateTimeOffset.UtcNow);
        var migrated = LegacyCalibrationSettingsMigration.Migrate(legacy, "cam-legacy");

        Assert.Equal("cam-legacy", migrated.Key.CameraId);
        Assert.Equal(20, migrated.Key.ObjectiveMagnification);
        Assert.Equal(1920, migrated.Key.Width);
        Assert.Equal(1080, migrated.Key.Height);
        Assert.Equal(0.125, migrated.MicrometersPerPixelX);
        Assert.Equal(0.125, migrated.MicrometersPerPixelY);
    }

    [Fact]
    public void LegacySettingsWithoutCameraIdAreKeptUnassignedRatherThanAppliedToAnyCamera()
    {
        var migrated = LegacyCalibrationSettingsMigration.Migrate(
            new LegacyCalibrationEntry(10, 640, 480, 0.2, DateTimeOffset.UtcNow), null);
        Assert.Equal("legacy-unassigned-camera", migrated.Key.CameraId);
    }

    [Theory]
    [InlineData(0, 0.1)]
    [InlineData(-0.1, 0.1)]
    [InlineData(double.NaN, 0.1)]
    [InlineData(double.PositiveInfinity, 0.1)]
    [InlineData(0.1, 0)]
    public void RecordRejectsNonPositiveOrNonFiniteScale(double x, double y)
    {
        var key = new CalibrationKey("camera", 10, 640, 480);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new CalibrationRecord(key, x, y, DateTimeOffset.UtcNow));
    }
}

using MicroLab.Calibration;
using MicroLab.Core;
using Microsoft.Extensions.DependencyInjection;

namespace MicroLab.Calibration.Tests;

public sealed class CalibrationServiceTests
{
    private static readonly CalibrationResolution Hd = new(1920, 1080);
    private static readonly CalibrationResolution FullHd = new(3840, 2160);

    private static OpticalSystemContext CreateContext(CalibrationResolution? extraSupported = null,
        string cameraId = "camera-1", int objective = 20, double? adapter = 0.50) =>
        new(cameraId, objective, adapter,
            extraSupported is { } extra ? new[] { Hd, extra } : new[] { Hd });

    private static CalibrationRecord CreateRecord(CalibrationResolution resolution,
        string cameraId = "camera-1", int objective = 20,
        double x = 0.125, double y = 0.125, DateTimeOffset? calibratedAt = null) =>
        new(new CalibrationKey(cameraId, objective, resolution.Width, resolution.Height),
            x, y, calibratedAt ?? DateTimeOffset.UtcNow);

    [Fact]
    public void GetsSeparateScalesForExactCurrentOpticalSystemAndSupportedResolution()
    {
        var record = CreateRecord(Hd, x: 0.125, y: 0.126);
        ICalibrationService service = new CalibrationService([record]);

        CalibrationScale? scale = service.GetScaleForCurrentMode(CreateContext(), Hd);

        Assert.NotNull(scale);
        Assert.Equal(0.125, scale.MicrometersPerPixelX);
        Assert.Equal(0.126, scale.MicrometersPerPixelY);
        Assert.True(service.IsCalibrationValid(CreateContext(), Hd));
        Assert.Equal(CalibrationValidityStatus.Valid, service.Validate(CreateContext(), Hd).Status);
    }

    [Fact]
    public void HigherOutputResolutionRescalesMicrometersPerPixelByPixelDensity()
    {
        var service = new CalibrationService([CreateRecord(Hd, x: 0.2, y: 0.2)]);
        var context = CreateContext(extraSupported: FullHd);

        CalibrationScale? scale = service.GetScaleForCurrentMode(context, FullHd);
        var validation = service.Validate(context, FullHd);

        Assert.NotNull(scale);
        Assert.Equal(0.1, scale.MicrometersPerPixelX, 12);
        Assert.Equal(0.1, scale.MicrometersPerPixelY, 12);
        Assert.Equal(CalibrationValidityStatus.AssumedResolutionRescaling, validation.Status);
        Assert.True(validation.IsValid);
        Assert.False(validation.IsExact);
    }

    [Fact]
    public void RejectsResolutionNotSupportedByCameraEvenIfRecordExists()
    {
        var service = new CalibrationService([CreateRecord(FullHd)]);

        Assert.Null(service.GetScaleForCurrentMode(CreateContext(), FullHd));
        Assert.False(service.IsCalibrationValid(CreateContext(), FullHd));
        Assert.Equal(CalibrationValidityStatus.UnsupportedResolution,
            service.Validate(CreateContext(), FullHd).Status);
    }

    [Theory]
    [InlineData("camera-2", 20)]
    [InlineData("camera-1", 40)]
    public void RejectsCalibrationFromDifferentCameraOrObjective(string cameraId, int objective)
    {
        var service = new CalibrationService([CreateRecord(Hd)]);
        var context = CreateContext(cameraId: cameraId, objective: objective);

        Assert.False(service.IsCalibrationValid(context, Hd));
        Assert.Null(service.GetScaleForCurrentMode(context, Hd));
    }

    [Fact]
    public void CMountIsInformationalAndDoesNotAffectCalibrationKey()
    {
        var service = new CalibrationService([CreateRecord(Hd)]);
        var context = CreateContext(adapter: 0.75);

        Assert.Equal(CalibrationValidityStatus.Valid, service.Validate(context, Hd).Status);
        Assert.NotNull(service.GetScaleForCurrentMode(context, Hd));
    }

    [Fact]
    public void UsesMostRecentlyCalibratedRecordWhenDuplicateKeysExist()
    {
        DateTimeOffset older = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        DateTimeOffset newer = DateTimeOffset.Parse("2026-02-01T00:00:00Z");
        var service = new CalibrationService([
            CreateRecord(Hd, x: 0.1, y: 0.1, calibratedAt: older),
            CreateRecord(Hd, x: 0.2, y: 0.2, calibratedAt: newer),
        ]);

        CalibrationScale? scale = service.GetScaleForCurrentMode(CreateContext(), Hd);

        Assert.NotNull(scale);
        Assert.Equal(0.2, scale.MicrometersPerPixelX);
        Assert.Equal(0.2, scale.MicrometersPerPixelY);
    }

    [Fact]
    public void SavedImageScaleRequiresMatchingCalibrationKeyDimensions()
    {
        ICalibrationService service = new CalibrationService();
        var key = new CalibrationKey("camera-1", 10, 640, 480);
        var scale = new CalibrationScale(0.125, 0.125);

        Assert.Equal(scale, service.GetScaleForImage(key, scale, new CalibrationResolution(640, 480)));
        Assert.Null(service.GetScaleForImage(key, scale, new CalibrationResolution(1280, 720)));
        Assert.Null(service.GetScaleForImage(null, scale, new CalibrationResolution(640, 480)));
    }

    [Fact]
    public void StereoCalibrationIsIsolatedAndExtrapolatedAcrossZoomAndFrontLens()
    {
        var savedKey = new CalibrationKey("camera-1", 2, Hd.Width, Hd.Height,
            CalibrationMicroscopeMode.Stereo, 0.75);
        var service = new CalibrationService([
            new CalibrationRecord(savedKey, 5.0, 5.0, DateTimeOffset.UtcNow),
            CreateRecord(Hd, x: 0.01, y: 0.01),
        ]);
        var zoomFour = new OpticalSystemContext("camera-1", 4, null, [Hd],
            CalibrationMicroscopeMode.Stereo, 0.75);
        var otherFrontLens = new OpticalSystemContext("camera-1", 4, null, [Hd],
            CalibrationMicroscopeMode.Stereo, 1.0);
        var revolver = CreateContext();

        CalibrationScale? extrapolated = service.GetScaleForCurrentMode(zoomFour, Hd);

        Assert.NotNull(extrapolated);
        Assert.Equal(2.5, extrapolated.MicrometersPerPixelX);
        Assert.Equal(2.5, extrapolated.MicrometersPerPixelY);
        Assert.Equal(CalibrationValidityStatus.AssumedResolutionRescaling,
            service.Validate(zoomFour, Hd).Status);
        CalibrationScale? lensExtrapolated = service.GetScaleForCurrentMode(otherFrontLens, Hd);
        Assert.NotNull(lensExtrapolated);
        Assert.Equal(1.875, lensExtrapolated.MicrometersPerPixelX);
        var zoomFour4k = new OpticalSystemContext("camera-1", 4, null, [Hd, FullHd],
            CalibrationMicroscopeMode.Stereo, 1.0);
        Assert.Equal(0.9375, service.GetScaleForCurrentMode(zoomFour4k, FullHd)?.MicrometersPerPixelX);
        Assert.Equal(0.01, service.GetScaleForCurrentMode(revolver, Hd)?.MicrometersPerPixelX);
    }

    [Fact]
    public void StereoAndRevolverCalibrationKeysNeverCollide()
    {
        var revolverKey = new CalibrationKey("camera-1", 2, Hd.Width, Hd.Height);
        var stereoKey = new CalibrationKey("camera-1", 2, Hd.Width, Hd.Height,
            CalibrationMicroscopeMode.Stereo, 1.0);
        var differentLens = new CalibrationKey("camera-1", 2, Hd.Width, Hd.Height,
            CalibrationMicroscopeMode.Stereo, 2.0);

        Assert.NotEqual(revolverKey, stereoKey);
        Assert.NotEqual(stereoKey, differentLens);
    }

    [Fact]
    public void ReplacingRecordsUpdatesServiceImmediately()
    {
        var service = new CalibrationService();
        service.ReplaceRecords([CreateRecord(Hd, x: 0.3, y: 0.3)]);

        Assert.Equal(0.3, service.GetScaleForCurrentMode(CreateContext(), Hd)?.MicrometersPerPixelX);
    }

    [Fact]
    public void CalibrationModuleRegistersServiceInDependencyInjection()
    {
        var services = new ServiceCollection();
        services.AddModule<CalibrationModule>();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<CalibrationService>(provider.GetRequiredService<ICalibrationService>());
    }
}

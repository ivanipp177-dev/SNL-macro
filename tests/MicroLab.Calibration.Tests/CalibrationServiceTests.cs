using MicroLab.Calibration;
using MicroLab.Core;
using Microsoft.Extensions.DependencyInjection;

namespace MicroLab.Calibration.Tests;

public sealed class CalibrationServiceTests
{
    private static readonly CalibrationResolution Hd = new(1920, 1080);
    private static readonly CalibrationResolution FullHd = new(3840, 2160);

    private static OpticalSystemContext CreateContext(CalibrationResolution? extraSupported = null,
        string cameraId = "camera-1", double objective = 20, double? adapter = 0.50, double frontLens = 1.0) =>
        new(cameraId, objective, adapter,
            extraSupported is { } extra ? new[] { Hd, extra } : new[] { Hd }, frontLens);

    private static CalibrationRecord CreateRecord(CalibrationResolution resolution,
        string cameraId = "camera-1", double objective = 20,
        double x = 0.125, double y = 0.125, DateTimeOffset? calibratedAt = null, double? adapter = 0.50) =>
        new(new CalibrationKey(cameraId, objective, resolution.Width, resolution.Height, 1.0, adapter),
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
    public void DifferentResolutionRequiresAnExplicitReferenceInsteadOfAutomaticPixelRatioScaling()
    {
        var reference = CreateRecord(Hd, x: 0.2, y: 0.2);
        var service = new CalibrationService([reference]);
        var context = CreateContext(extraSupported: FullHd);

        CalibrationScale? automaticScale = service.GetScaleForCurrentMode(context, FullHd);
        var automatic = service.Validate(context, FullHd);
        var explicitlyReferenced = service.Validate(context, FullHd, reference.Key);

        Assert.Null(automaticScale);
        Assert.Equal(CalibrationValidityStatus.ReferenceSelectionRequired, automatic.Status);
        Assert.Equal(CalibrationValidityStatus.CalculatedFromReference, explicitlyReferenced.Status);
        Assert.Equal(0.1, explicitlyReferenced.Record!.MicrometersPerPixelX, 12);
        Assert.Equal(0.1, explicitlyReferenced.Record.MicrometersPerPixelY, 12);
        Assert.True(explicitlyReferenced.IsValid);
        Assert.False(explicitlyReferenced.IsExact);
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
    public void RejectsCalibrationFromDifferentCameraOrObjective(string cameraId, double objective)
    {
        var service = new CalibrationService([CreateRecord(Hd)]);
        var context = CreateContext(cameraId: cameraId, objective: objective);

        Assert.False(service.IsCalibrationValid(context, Hd));
        Assert.Null(service.GetScaleForCurrentMode(context, Hd));
    }

    [Fact]
    public void CMountIsPartOfCalibrationKeyAndPreventsCrossAdapterReuse()
    {
        var service = new CalibrationService([CreateRecord(Hd)]);
        var context = CreateContext(adapter: 0.75);

        Assert.Equal(CalibrationValidityStatus.MissingCalibration, service.Validate(context, Hd).Status);
        Assert.Null(service.GetScaleForCurrentMode(context, Hd));
    }

    [Fact]
    public void CalculatesAcrossCMountOnlyWhenThatReferenceIsExplicitlySelected()
    {
        var referenceKey = new CalibrationKey("camera-1", 4, Hd.Width, Hd.Height, 1.0, 0.50);
        var record = new CalibrationRecord(referenceKey, 3.0, 3.0, DateTimeOffset.UtcNow);
        var service = new CalibrationService([record]);
        var target = new OpticalSystemContext("camera-1", 4, 0.75, [Hd]);

        var result = service.Validate(target, Hd, referenceKey);

        Assert.Equal(CalibrationValidityStatus.CalculatedFromReference, result.Status);
        Assert.Equal(2.0, result.Record!.MicrometersPerPixelX);
        Assert.Equal(0.75, result.Record.Key.CMountMagnification);
        Assert.Equal(0.75, target.CMountMagnification);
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
    public void ZoomAndFrontLensExtrapolationRequireAnExplicitReference()
    {
        var savedKey = new CalibrationKey("camera-1", 2, Hd.Width, Hd.Height, 0.75);
        var service = new CalibrationService([
            new CalibrationRecord(savedKey, 5.0, 5.0, DateTimeOffset.UtcNow),
        ]);
        var zoomFour = new OpticalSystemContext("camera-1", 4, null, [Hd], 0.75);
        var otherFrontLens = new OpticalSystemContext("camera-1", 4, null, [Hd], 1.0);

        Assert.Null(service.GetScaleForCurrentMode(zoomFour, Hd));
        Assert.Equal(CalibrationValidityStatus.ReferenceSelectionRequired,
            service.Validate(zoomFour, Hd).Status);
        CalibrationValidationResult extrapolated = service.Validate(zoomFour, Hd, savedKey);
        Assert.Equal(CalibrationValidityStatus.CalculatedFromReference, extrapolated.Status);
        Assert.Equal(2.5, extrapolated.Record!.MicrometersPerPixelX);
        Assert.Equal(2.5, extrapolated.Record.MicrometersPerPixelY);
        Assert.Equal(savedKey, extrapolated.ReferenceKey);
        Assert.Equal(savedKey, extrapolated.Record.ReferenceKey);

        Assert.Null(service.GetScaleForCurrentMode(otherFrontLens, Hd));
        CalibrationValidationResult lensExtrapolated = service.Validate(otherFrontLens, Hd, savedKey);
        Assert.Equal(1.875, lensExtrapolated.Record!.MicrometersPerPixelX);
        var zoomFour4k = new OpticalSystemContext("camera-1", 4, null, [Hd, FullHd], 1.0);
        CalibrationValidationResult resolutionAndLens = service.Validate(zoomFour4k, FullHd, savedKey);
        Assert.Equal(CalibrationValidityStatus.CalculatedFromReference, resolutionAndLens.Status);
        Assert.Equal(0.9375, resolutionAndLens.Record!.MicrometersPerPixelX);
    }

    [Fact]
    public void DiagonalResolutionAndZoomMeasurementsRequireExplicitReferences()
    {
        var lowResolution = new CalibrationResolution(1920, 1080);
        var highResolution = new CalibrationResolution(3840, 2160);
        var highAtOneX = new CalibrationRecord(
            new CalibrationKey("serial-1", 1, highResolution.Width, highResolution.Height, 1.0, 0.50),
            1.0, 1.0, DateTimeOffset.UtcNow);
        var lowAtTwoX = new CalibrationRecord(
            new CalibrationKey("serial-1", 2, lowResolution.Width, lowResolution.Height, 1.0, 0.50),
            4.0, 4.0, DateTimeOffset.UtcNow);
        var service = new CalibrationService([highAtOneX, lowAtTwoX]);
        var highAtTwoXContext = new OpticalSystemContext("serial-1", 2, 0.50, [highResolution]);
        var lowAtOneXContext = new OpticalSystemContext("serial-1", 1, 0.50, [lowResolution]);

        var highWithoutReference = service.Validate(highAtTwoXContext, highResolution);
        var lowWithoutReference = service.Validate(lowAtOneXContext, lowResolution);

        Assert.Equal(CalibrationValidityStatus.ReferenceSelectionRequired, highWithoutReference.Status);
        Assert.Null(highWithoutReference.Record);
        Assert.Equal(CalibrationValidityStatus.ReferenceSelectionRequired, lowWithoutReference.Status);
        Assert.Null(lowWithoutReference.Record);

        var highAtTwoX = service.Validate(highAtTwoXContext, highResolution, highAtOneX.Key);
        var lowAtOneX = service.Validate(lowAtOneXContext, lowResolution, lowAtTwoX.Key);

        Assert.Equal(0.5, highAtTwoX.Record!.MicrometersPerPixelX);
        Assert.Equal(8.0, lowAtOneX.Record!.MicrometersPerPixelX);
        Assert.Equal(highResolution.Width, highAtTwoX.Record.Key.Width);
        Assert.Equal(lowResolution.Width, lowAtOneX.Record.Key.Width);
        Assert.Equal(highAtOneX.Key, highAtTwoX.ReferenceKey);
        Assert.Equal(lowAtTwoX.Key, lowAtOneX.ReferenceKey);
    }

    [Fact]
    public void RejectsAspectRatioChangeAsCropInsteadOfExtrapolating()
    {
        var cropped = new CalibrationResolution(1920, 1000);
        var service = new CalibrationService([CreateRecord(Hd)]);
        var context = CreateContext(extraSupported: cropped);

        var result = service.Validate(context, cropped);

        Assert.Equal(CalibrationValidityStatus.CroppedFrameRequiresCalibration, result.Status);
        Assert.Null(result.Record);
        Assert.Null(service.GetScaleForCurrentMode(context, cropped));
    }

    [Fact]
    public void LetsCallerChooseReferenceCalibration()
    {
        var refAKey = new CalibrationKey("camera-1", 2, Hd.Width, Hd.Height, 1.0, 0.50);
        var refBKey = new CalibrationKey("camera-1", 3, Hd.Width, Hd.Height, 1.0, 0.50);
        var service = new CalibrationService([
            new CalibrationRecord(refAKey, 8, 8, DateTimeOffset.UtcNow),
            new CalibrationRecord(refBKey, 6, 6, DateTimeOffset.UtcNow),
        ]);
        var target = new OpticalSystemContext("camera-1", 4, 0.50, [Hd]);

        var fromA = service.Validate(target, Hd, refAKey);
        var fromB = service.Validate(target, Hd, refBKey);

        Assert.Equal(4.0, fromA.Record!.MicrometersPerPixelX);
        Assert.Equal(4.5, fromB.Record!.MicrometersPerPixelX);
        Assert.Equal(CalibrationSource.CalculatedFromReference, fromA.Record?.Source);
        Assert.Equal(refAKey, fromA.ReferenceKey);
        Assert.Equal(refBKey, fromB.ReferenceKey);
    }

    [Fact]
    public void CalibrationKeysDistinguishFrontLensMagnification()
    {
        var oneX = new CalibrationKey("camera-1", 2, Hd.Width, Hd.Height, 1.0);
        var twoX = new CalibrationKey("camera-1", 2, Hd.Width, Hd.Height, 2.0);

        Assert.NotEqual(oneX, twoX);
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

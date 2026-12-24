using MicroLab.Calibration;
using MicroLab.Core;
using MicroLab.Imaging;
using MicroLab.Measurement;

namespace MicroLab.Imaging.Tests;

public sealed class ImageSidecarStoreTests
{
    [Fact]
    public void ProcessedImageMetadataIsNotAuthoritativeAndKeepsInheritedScaleAfterReload()
    {
        string directory = Path.Combine(Path.GetTempPath(), "MicroLab.Imaging.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string imagePath = Path.Combine(directory, "HDR_Result.png");
        var key = new CalibrationKey("SN-42", 2, 1920, 1080);
        var metadata = ProcessedImageMetadata.Create(1920, 1080, 2, new CalibrationScale(1.5, 1.5), key,
            "HDR highlight merge; X=0.50; K=0.35.",
            new CameraSettingsSnapshot("ToupTek", "usb-1", "Camera", 1920, 1080,
                PixelFormat.Bgr32, DateTimeOffset.Parse("2026-12-24T10:00:00Z"), false, 20, 100));

        try
        {
            Assert.False(metadata.CalibrationScaleIsAuthoritative);
            ImageSidecarStore.Save(imagePath, metadata);
            var restored = ImageSidecarStore.Load(imagePath);

            Assert.NotNull(restored);
            Assert.False(restored.CalibrationScaleIsAuthoritative);
            Assert.Equal(key, restored.CalibrationKey);
            Assert.Equal(1.5, restored.MicrometersPerPixelX);
            Assert.Equal(1.5, restored.MicrometersPerPixelY);
            Assert.Equal("HDR highlight merge; X=0.50; K=0.35.", restored.ProcessingDescription);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SaveAndLoad_RoundTripsImageMetadataAndEveryFigureKind()
    {
        string directory = Path.Combine(Path.GetTempPath(), "MicroLab.Imaging.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string imagePath = Path.Combine(directory, "sample.tif");
        var figures = new List<IMeasurementFigure>
        {
            new LineMeasurement(Guid.NewGuid(), 0.1, 0.2, 0.8, 0.9, 12.3),
            new CircleMeasurement(Guid.NewGuid(), 0.5, 0.5, 0.2, 25),
            new EllipseMeasurement(Guid.NewGuid(), 0.4, 0.6, 0.2, 0.1, 0.3, 20, 10),
            new FreeContourMeasurement(Guid.NewGuid(), [new(0.1, 0.1), new(0.8, 0.1), new(0.5, 0.7)], 123),
            new RectangleMeasurement(Guid.NewGuid(), 0.5, 0.5, 0.2, 0.1, 0.4, 40, 20),
            new PolylineMeasurement(Guid.NewGuid(), [new(0.1, 0.2), new(0.5, 0.8)], 15),
        };
        var metadata = new ImageDocumentMetadata
        {
            ImageFileName = Path.GetFileName(imagePath),
            Conclusion = "Calibration passed; no visible defects.",
            GraphicsFlattened = true,
            OriginalImageFileName = "sample.original.tif",
            ImageWidth = 1000,
            ImageHeight = 500,
            ObjectiveMagnification = 10,
            MicrometersPerPixelX = 0.125,
            MicrometersPerPixelY = 0.125,
            CalibrationScaleIsAuthoritative = true,
            ProcessingDescription = "HDR merge; X=0.5; K=0.35; exposures=5/20 ms.",
            CalibrationKey = new CalibrationKey("device-7", 10, 1000, 500),
            CalibrationReferenceKey = new CalibrationKey("device-7", 5, 1920, 1080, 1.0, 0.50),
            Camera = new CameraSettingsSnapshot("sim", "device-7", "Test camera", 1920, 1080,
                PixelFormat.Bgr32, DateTimeOffset.Parse("2026-12-12T10:11:12Z"), true, 2.5, 110),
            Measurements = figures,
            ScaleBar = new ScaleBarSnapshot(true, 0.72, 0.83, 10),
        };

        try
        {
            ImageSidecarStore.Save(imagePath, metadata);
            var restored = ImageSidecarStore.Load(imagePath);

            Assert.NotNull(restored);
            Assert.Equal(Path.GetFullPath(imagePath) + ".json", ImageSidecarStore.GetSidecarPath(imagePath));
            Assert.Equal("sample.tif", restored.ImageFileName);
            Assert.Equal("Calibration passed; no visible defects.", restored.Conclusion);
            Assert.Equal(1000, restored.ImageWidth);
            Assert.Equal(500, restored.ImageHeight);
            Assert.True(restored.GraphicsFlattened);
            Assert.Equal("sample.original.tif", restored.OriginalImageFileName);
            Assert.Equal(10, restored.ObjectiveMagnification);
            Assert.Equal(0.125, restored.MicrometersPerPixelX);
            Assert.Equal(0.125, restored.MicrometersPerPixelY);
            Assert.True(restored.CalibrationScaleIsAuthoritative);
            Assert.Equal("HDR merge; X=0.5; K=0.35; exposures=5/20 ms.", restored.ProcessingDescription);
            Assert.Equal(new CalibrationKey("device-7", 10, 1000, 500), restored.CalibrationKey);
            Assert.Equal(new CalibrationKey("device-7", 5, 1920, 1080, 1.0, 0.50), restored.CalibrationReferenceKey);
            Assert.Equal(3, restored.SchemaVersion);
            Assert.Equal(6, restored.Measurements.Count);
            Assert.Equal(figures.Select(item => item.GetType()), restored.Measurements.Select(item => item.GetType()));
            var restoredLine = Assert.IsType<LineMeasurement>(restored.Measurements[0]);
            Assert.Equal(0.1, restoredLine.StartX);
            Assert.Equal(0.2, restoredLine.StartY);
            Assert.Equal(0.2, Assert.IsType<CircleMeasurement>(restored.Measurements[1]).RadiusFraction);
            Assert.Equal(0.2, Assert.IsType<EllipseMeasurement>(restored.Measurements[2]).SemiAxis1Fraction);
            Assert.Equal(new MeasurementPoint(0.1, 0.1), Assert.IsType<FreeContourMeasurement>(restored.Measurements[3]).Vertices[0]);
            Assert.Equal(0.2, Assert.IsType<RectangleMeasurement>(restored.Measurements[4]).HalfWidthFraction);
            Assert.Equal(new MeasurementPoint(0.1, 0.2), Assert.IsType<PolylineMeasurement>(restored.Measurements[5]).Vertices[0]);
            using var json = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(ImageSidecarStore.GetSidecarPath(imagePath)));
            Assert.Equal(3, json.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("Calibration passed; no visible defects.", json.RootElement.GetProperty("conclusion").GetString());
            Assert.Equal(0.125, json.RootElement.GetProperty("micrometersPerPixelX").GetDouble());
            Assert.Equal(0.125, json.RootElement.GetProperty("micrometersPerPixelY").GetDouble());
            Assert.Equal("device-7", json.RootElement.GetProperty("calibrationKey").GetProperty("cameraId").GetString());
            var serializedLine = json.RootElement.GetProperty("measurements")[0];
            Assert.Equal(100, serializedLine.GetProperty("startX").GetDouble());
            Assert.Equal(100, serializedLine.GetProperty("startY").GetDouble());
            Assert.Equal("line", serializedLine.GetProperty("kind").GetString());
            var serializedScaleBar = json.RootElement.GetProperty("scaleBar");
            Assert.Equal(720, serializedScaleBar.GetProperty("pixelX").GetDouble());
            Assert.Equal(415, serializedScaleBar.GetProperty("pixelY").GetDouble());
            Assert.Equal("device-7", restored.Camera?.DeviceId);
            Assert.Equal(1920, restored.Camera?.Width);
            Assert.Equal(0.72, restored.ScaleBar?.X);
            Assert.Equal(10, restored.ScaleBar?.LengthMicrometers);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Load_IgnoresLegacySchemas(int schemaVersion)
    {
        string directory = Path.Combine(Path.GetTempPath(), "MicroLab.Imaging.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string imagePath = Path.Combine(directory, "legacy.png");
        File.WriteAllText(ImageSidecarStore.GetSidecarPath(imagePath),
            $"{{\"schemaVersion\":{schemaVersion},\"imageFileName\":\"legacy.png\",\"imageWidth\":800,\"imageHeight\":600}}");

        try
        {
            Assert.Null(ImageSidecarStore.Load(imagePath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Load_ReturnsNullWhenNoSidecarExists()
    {
        string imagePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png");
        Assert.Null(ImageSidecarStore.Load(imagePath));
    }

    [Fact]
    public void FrameBufferLease_ProvidesRequestedSpanAndCanBeDisposedTwice()
    {
        using var lease = FrameBufferPool.Shared.Rent(1024);
        Assert.Equal(1024, lease.Memory.Length);
        lease.Span[0] = 42;
        Assert.Equal(42, lease.Buffer[0]);
        lease.Dispose();
        lease.Dispose();
        Assert.Throws<ObjectDisposedException>(() => _ = lease.Buffer);
    }
}

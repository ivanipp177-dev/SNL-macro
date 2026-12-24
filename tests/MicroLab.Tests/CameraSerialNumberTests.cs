using System.Reflection;
using MicroLab.Core;

namespace MicroLab.Tests;

public sealed class CameraSerialNumberTests
{
    [Theory]
    [InlineData("  TP123456 ", "TP123456")]
    [InlineData("TP123456\0\0", "TP123456")]
    [InlineData("   ", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void NormalizeTrimsAndRejectsEmptyValues(string? raw, string? expected) =>
        Assert.Equal(expected, CameraSerialNumber.Normalize(raw));

    [Fact]
    public void TryReadReturnsNullWhenSdkReaderThrows()
    {
        Assert.Null(CameraSerialNumber.TryRead(() => throw new InvalidOperationException("SDK failure")));
        Assert.Null(CameraSerialNumber.TryRead(() =>
            throw new TargetInvocationException(new InvalidOperationException("SDK failure"))));
        Assert.Equal("SN-1", CameraSerialNumber.TryRead(() => " SN-1 "));
    }

    [Fact]
    public void CalibrationCameraIdUsesSerialNumberWhenAvailable()
    {
        using var camera = new IdentityCamera(" SN-42 ");
        Assert.Equal("SN-42", CameraSerialNumber.CalibrationCameraId(camera));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void CalibrationCameraIdFallsBackToDeviceIdWithoutSerialNumber(string? serial)
    {
        using var camera = new IdentityCamera(serial);
        Assert.Equal("usb-port-1", CameraSerialNumber.CalibrationCameraId(camera));
    }

    [Fact]
    public void CalibrationCameraIdFallsBackToDeviceIdWhenIdentityThrows()
    {
        using var camera = new IdentityCamera(serial: null, throwOnSerial: true);
        Assert.Null(CameraSerialNumber.TryGetSerialNumber(camera));
        Assert.Equal("usb-port-1", CameraSerialNumber.CalibrationCameraId(camera));
    }

    [Fact]
    public void CameraWithoutIdentityUsesDeviceId()
    {
        using var camera = new PlainCamera();
        Assert.Null(CameraSerialNumber.TryGetSerialNumber(camera));
        Assert.Equal(camera.Info.Id, CameraSerialNumber.CalibrationCameraId(camera));
    }

    private sealed class IdentityCamera(string? serial, bool throwOnSerial = false) : PlainCamera, ICameraIdentity
    {
        public string Model => "Test";
        public string? SerialNumber => throwOnSerial ? throw new InvalidOperationException("SDK failure") : serial;
    }

    private class PlainCamera : ICamera
    {
        public CameraInfo Info { get; } = new("test", "usb-port-1", "Test camera", false, []);
        public Resolution? CurrentResolution => null;
        public bool IsRunning => false;
        public double MeasuredFps => 0;
        public long TotalFrames => 0;
        public ICameraImageControls? Controls => null;
        public event EventHandler? FrameArrived { add { } remove { } }
        public event EventHandler<CameraFault>? Faulted { add { } remove { } }
        public event EventHandler? ExposureChanged { add { } remove { } }
        public void Start(Resolution resolution) { }
        public void Stop() { }
        public FrameLease? AcquireLatestFrame() => null;
        public void Dispose() { }
    }
}
